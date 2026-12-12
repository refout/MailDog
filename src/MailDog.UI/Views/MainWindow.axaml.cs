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
    private bool _adapterReady;
    private bool _internalNavigation;
    private bool _ignoreNextNavigationFailure;
    private int _htmlRetryCount;
    private int _htmlNavigationGeneration;
    private string? _pendingHtml;
    private NativeWebView? _webView;
    private double? _webViewBrokenScaling;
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
    /// 尺寸抖动只能补尺寸下发，补不回 WebView2 的栅格化比例：适配器初始化时关掉了监视器缩放检测，
    /// 之后 DPI 变化没人通知它，正文就会比外围界面大一号或小一号。这里读页面里的
    /// <c>devicePixelRatio</c> 和窗口缩放比对：对不上先整体重建 WebView，让控制器按当前 DPI 重造；
    /// 重建后还是对不上，就按比例补偿一次页面，避免在小数缩放档上反复闪。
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
        var dpr = await ReadDevicePixelRatioAsync();
        if (dpr is null)
        {
            return;
        }

        if (Math.Abs(dpr.Value - scaling) < 0.05)
        {
            _webViewBrokenScaling = null;
            await ResetWebViewCompensationAsync();
            return;
        }

        if (_webViewBrokenScaling is not { } broken || Math.Abs(broken - scaling) > 0.001)
        {
            _webViewBrokenScaling = scaling;
            _repairingWebView = true;
            try
            {
                RecreateWebView();
            }
            finally
            {
                _repairingWebView = false;
            }

            return;
        }

        await ApplyWebViewCompensationAsync(scaling / dpr.Value);
    }

    private async Task<double?> ReadDevicePixelRatioAsync()
    {
        string? raw;
        try
        {
            raw = await WebView.InvokeScript("window.devicePixelRatio");
        }
        catch
        {
            return null;
        }

        return double.TryParse((raw ?? string.Empty).Trim().Trim('"'),
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,
            out var dpr)
            && dpr > 0
            ? dpr
            : null;
    }

    /// <summary>页面按错了的缩放画出来，就用 transform 把正文缩回去，宽度同步反算，保证换行位置不变。</summary>
    private async Task ApplyWebViewCompensationAsync(double factor, bool force = false)
    {
        // 300% 缩放的机器上比例能到 3，留够上下限，别把补偿截断成错的。
        factor = Math.Clamp(factor, 0.25, 4d);
        if (!force && Math.Abs(factor - _webViewCompensation) < 0.01 && _webViewCompensationApplied)
        {
            return;
        }

        var value = factor.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        var script = $$"""
            (function (z) {
                var b = document.body;
                if (!b) { return; }
                b.style.transformOrigin = '0 0';
                b.style.transform = 'scale(' + z + ')';
                b.style.width = (100 / z) + '%';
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
                "var b=document.body; if(b){b.style.transform='';b.style.width='';}");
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

    private void RecreateWebView()
    {
        var old = _webView;
        _webView = null;
        _adapterReady = false;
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
        });
    }

}
