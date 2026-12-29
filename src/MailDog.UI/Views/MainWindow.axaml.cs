using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.VisualTree;
using MailDog.Contracts.Platform;
using MailDog.UI.Services;
using MailDog.UI.ViewModels;

namespace MailDog.UI.Views;

public partial class MainWindow : Window
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeLegacy = 19;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;
    private const int DwmwaSystemBackdropType = 38;

    private readonly MainWindowViewModel _viewModel;
    private readonly Dictionary<TreeViewItem, AccountViewModel> _accountNodes = [];
    private readonly Dictionary<MailSummaryViewModel, ListBoxItem> _mailContainers = [];
    private const int MaxHtmlRetries = 2;
    private const int HtmlNavigationTimeoutSeconds = 12;
    private bool _adapterReady;
    private string? _pendingHtml;
    private int _renderVersion;
    private int _renderAttempt;
    private bool _navigationInFlight;
    private int _activeNavigationVersion;
    private long _activeNavigationStartedAt;
    private CancellationTokenSource? _renderCancellation;
    private bool _allowClose { get; set; }
    private NativeWebView? _webView;
    /// <summary>适配器创建时的窗口缩放档；缩放档变了才重建适配器，避免每次探测都重造。</summary>
    private double _adapterScaling = 1d;
    private double _webViewCompensation = 1;
    private bool _webViewCompensationApplied;
    private bool _repairingWebView;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public MainWindow()
        : this(new MainWindowViewModel(new Services.EngineClient()))
    {
    }

    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();

        _viewModel = viewModel;
        DataContext = viewModel;
        ContactsPane.DataContext = viewModel.Contacts;

        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragOverHandler(this, OnEmlDragOver);
        DragDrop.AddDropHandler(this, OnEmlDrop);

        _ = WebView;
        viewModel.Reader.PropertyChanged += OnReaderPropertyChanged;
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.ShowRequested += OnShowRequested;
        viewModel.ScrollToMessageRequested += OnScrollToMessageRequested;
        FolderTree.ContainerPrepared += OnFolderTreeContainerPrepared;
        FolderTree.ContainerClearing += OnFolderTreeContainerClearing;
        MailList.ContainerPrepared += OnMailListContainerPrepared;
        MailList.ContainerClearing += OnMailListContainerClearing;
        MailList.AddHandler(ScrollViewer.ScrollChangedEvent, OnMailListScrollChanged);
        viewModel.Messages.CollectionChanged += OnMessagesCollectionChanged;
        ActualThemeVariantChanged += OnActualThemeVariantChanged;
        SizeChanged += OnWindowSizeChanged;
        PositionChanged += OnWindowPositionChanged;
        Screens.Changed += OnScreensChanged;
        PropertyChanged += OnWindowStatePropertyChanged;
        PointerMoved += (_, _) => _viewModel.NoteUserActivity();
        PointerPressed += (_, _) => _viewModel.NoteUserActivity();
        Opened += OnOpened;
        KeyDown += OnWindowKeyDown;
        AddHandler(KeyDownEvent, OnWindowPreviewKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        Closed += OnClosed;
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        Opened -= OnOpened;
        ApplyAppearance();
        UpdateColumns(ClientSize.Width);
        await _viewModel.InitializeAsync();
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // Windows 下关闭窗口只隐藏到托盘，保留已加载的界面和 Engine 连接；托盘“退出”才真正结束。
        if (!_allowClose && OperatingSystem.IsWindows() && _viewModel.IsConnected)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnClosing(e);
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e)
    {
        ApplyAppearance();
        _viewModel.RefreshBackgroundPresets();
        _viewModel.NotifyThemeAppearanceChanged();
    }

    private void OnWindowSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        UpdateColumns(e.NewSize.Width);
    }

    private void OnWindowStatePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != WindowStateProperty
            || e.GetOldValue<WindowState>() != WindowState.Minimized
            || WindowState == WindowState.Minimized)
        {
            return;
        }

        Avalonia.Threading.Dispatcher.UIThread.Post(
            () => _ = RepairWebViewAsync(),
            Avalonia.Threading.DispatcherPriority.Background);
    }

    private void OnWindowPositionChanged(object? sender, PixelPointEventArgs e)
    {
        if (!_adapterReady)
        {
            return;
        }

        // 跨显示器拖动后 RenderScaling 会变，WebView2 的栅格化比例不会自己跟，
        // 正文于是和外围界面大小脱节；这里延后一拍再核对一次。
        _ = Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(
            async () =>
            {
                await Task.Delay(400);
                await RepairWebViewAsync();
            });
    }

    /// <summary>系统里改了缩放比例或插拔了显示器，同样会把正文比例落在旧值上。</summary>
    private void OnScreensChanged(object? sender, EventArgs e)
    {
        if (!_adapterReady)
        {
            return;
        }

        _ = Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(
            async () =>
            {
                await Task.Delay(600);
                await RepairWebViewAsync();
            });
    }

    // 窗口还原后的尺寸与最小化前分毫不差，原生 WebView 宿主发现像素尺寸没变就不再下发尺寸，
    // 浏览器停在上一次的缩放比例上，正文整体放大、右侧被裁掉。拖动窗口边缘之所以能恢复，
    // 靠的就是那一次尺寸下发；这里先用 2px 布局抖动把同样的下发补回来。
    private void NudgeWebViewSize()
    {
        if (!_adapterReady || !WebViewHost.IsVisible)
        {
            return;
        }

        var margin = WebView.Margin;
        if (WebViewHost.Bounds.Height <= margin.Top + margin.Bottom + 2)
        {
            return;
        }

        WebView.Margin = new Thickness(margin.Left, margin.Top, margin.Right, margin.Bottom + 2);
        WebView.UpdateLayout();
        WebView.Margin = margin;
        WebView.UpdateLayout();
    }

    /// <summary>
    /// WebView2 的适配器建好后不会跟随 DPI 变化，正文可能比外围界面大一号或小一号。
    /// 判据用页面 CSS 宽度与宿主 DIP 宽度之比：健康时两者相等（1 CSS px 正好 1 DIP）；
    /// 不等说明页面按另一个比例栅格化，用 zoom 把正文拉回同一尺度。
    /// 缩放档本身变了就重建一次适配器，让控制器按新 DPI 重造，能拿到清晰的那一档。
    /// </summary>
    private async Task RepairWebViewAsync(bool nudgeSize = true)
    {
        if (!_adapterReady || _repairingWebView)
        {
            return;
        }

        if (nudgeSize)
        {
            NudgeWebViewSize();
        }

        if (!OperatingSystem.IsWindows() || !WebViewHost.IsVisible)
        {
            return;
        }

        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1d;
        if (WebViewScaleRepair.NeedsRebuild(scaling, _adapterScaling))
        {
            RebuildWebView();
            return;
        }

        var pageWidth = await ReadPageCssWidthAsync();
        if (pageWidth is null)
        {
            return;
        }

        var hostWidth = WebViewHost.Bounds.Width;
        if (WebViewScaleRepair.NeedsCorrection(hostWidth, pageWidth.Value))
        {
            await ApplyWebViewCompensationAsync(
                WebViewScaleRepair.CorrectionFactor(hostWidth, pageWidth.Value));
        }
        else
        {
            await ResetWebViewCompensationAsync();
        }
    }

    private async Task<double?> ReadPageCssWidthAsync()
    {
        string? raw;
        try
        {
            raw = await WebView.InvokeScript("window.innerWidth");
        }
        catch
        {
            return null;
        }

        return WebViewScaleRepair.TryParseNumber(raw, out var width) && width >= 1 ? width : null;
    }

    /// <summary>页面按错了的缩放画出来，就用整页 zoom 拉回同一尺度：比 transform 好，文字重新排版不糊。</summary>
    private async Task ApplyWebViewCompensationAsync(double factor, bool force = false)
    {
        // 300% 缩放的机器上比例能到 3，留够上下限，别把补偿截断成错的。
        factor = WebViewScaleRepair.ClampCompensation(factor);
        if (!force && Math.Abs(factor - _webViewCompensation) < 0.01 && _webViewCompensationApplied)
        {
            return;
        }

        var value = factor.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        var script = $$"""
            (function (z) {
                var d = document.documentElement;
                if (!d) { return; }
                d.style.zoom = '' + z;
            })({{value}});
            """;

        try
        {
            await WebView.InvokeScript(script);
            _webViewCompensation = factor;
            _webViewCompensationApplied = true;
        }
        catch
        {
            // 页面还没加载完时忽略，下一次导航完成后会再补。
        }
    }

    private async Task ResetWebViewCompensationAsync()
    {
        if (!_webViewCompensationApplied)
        {
            return;
        }

        try
        {
            await WebView.InvokeScript(
                "var d=document.documentElement; if(d){d.style.zoom='';}");
            _webViewCompensation = 1;
            _webViewCompensationApplied = false;
        }
        catch
        {
            // 同上，忽略即可。
        }
    }

    private NativeWebView WebView => _webView ??= CreateWebView();

    private NativeWebView CreateWebView()
    {
        var view = new NativeWebView();

        if (OperatingSystem.IsLinux())
        {
            // Ubuntu 22.04 只有 WebKitGTK；优先用它，WPE 2.0 仅作为新发行版的备选。
            view.AdapterPreference = new[]
            {
                Avalonia.Platform.WebViewAdapterType.WebKitGtk,
                Avalonia.Platform.WebViewAdapterType.WpeWebKit
            };
        }

        view.EnvironmentRequested += OnEnvironmentRequested;
        view.AdapterCreated += OnAdapterCreated;
        view.NavigationStarted += OnNavigationStarted;
        view.NavigationCompleted += OnNavigationCompleted;
        WebViewHost.Children.Add(view);
        return view;
    }

    /// <summary>重建期间挡住重入：拆旧控件会触发一串事件，别让它们又跑一遍修复。</summary>
    private void RebuildWebView()
    {
        if (_repairingWebView)
        {
            return;
        }

        _repairingWebView = true;
        try
        {
            RecreateWebView();
        }
        finally
        {
            _repairingWebView = false;
        }
    }

    private void RecreateWebView()
    {
        var old = _webView;
        _webView = null;
        _adapterReady = false;
        _navigationInFlight = false;
        _renderCancellation?.Cancel();
        _renderCancellation = null;
        _renderAttempt = 0;
        _webViewCompensation = 1;
        _webViewCompensationApplied = false;

        if (old is not null)
        {
            old.EnvironmentRequested -= OnEnvironmentRequested;
            old.AdapterCreated -= OnAdapterCreated;
            old.NavigationStarted -= OnNavigationStarted;
            old.NavigationCompleted -= OnNavigationCompleted;
            WebViewHost.Children.Remove(old);
        }

        // 新控件的适配器建好后会在 OnAdapterCreated 里重新导航当前正文。
        _ = WebView;
    }

    private void UpdateColumns(double width)
    {
        // 窄窗口把空间让给阅读区；宽窗口恢复完整文件夹与列表宽度。
        var progress = Math.Clamp((width - 900) / 380d, 0d, 1d);
        MailColumns.ColumnDefinitions[0].Width = new GridLength(208 + (48 * progress));
        MailColumns.ColumnDefinitions[1].Width = new GridLength(340 + (28 * progress));
    }

    private void OnShowRequested()
    {        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible)
            {
                Show();
            }

            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }

            Activate();
            Topmost = true;
            Topmost = false;
            Focus();
            _ = RepairWebViewAsync();
        });
    }

}
