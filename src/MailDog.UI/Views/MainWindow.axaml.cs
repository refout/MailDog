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
    private int _activeNavigationAttempt;
    private long _activeNavigationStartedAt;
    private CancellationTokenSource? _renderCancellation;
private NativeWebView? _webView;
    /// <summary>适配器创建时的窗口缩放档；缩放档变了才重建适配器，避免每次探测都重造。</summary>
    private double _adapterScaling = 1d;
    private bool _repairingWebView;
    private bool _nudgeInFlight;
    private int _lastScaleRebuildVersion = -1;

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
        Activated += (_, _) => _viewModel.RefreshCliCallsIfVisible();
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
    // 靠的就是那一次尺寸下发；这里跨两帧做一次 2px 布局抖动，让原生控件真正收到尺寸变化。
    private async Task NudgeWebViewSizeAsync()
    {
        if (_nudgeInFlight || !_adapterReady || !WebViewHost.IsVisible)
        {
            return;
        }

        var view = _webView;
        if (view is null)
        {
            return;
        }

        var margin = view.Margin;
        if (WebViewHost.Bounds.Width <= margin.Left + margin.Right + 4
            || WebViewHost.Bounds.Height <= margin.Top + margin.Bottom + 4)
        {
            return;
        }

        _nudgeInFlight = true;
        try
        {
            view.Margin = new Thickness(margin.Left, margin.Top, margin.Right + 2, margin.Bottom + 2);
            view.UpdateLayout();
            // 必须等一帧让原生适配器收到第一次尺寸，再恢复，否则两次布局会被合并。
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(
                () => { }, Avalonia.Threading.DispatcherPriority.Background);
            await Task.Delay(40);
            view.Margin = margin;
            view.UpdateLayout();
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(
                () => { }, Avalonia.Threading.DispatcherPriority.Background);
        }
        finally
        {
            _nudgeInFlight = false;
        }
    }

    /// <summary>
    /// WebView2 适配器不跟随 DPI 变化时，页面会按错误的物理像素比例渲染，正文被放大或缩小。
    /// 这里不再用 CSS zoom 硬拉：zoom 会在页面重新布局时被反复叠加，反而把正文放得更大。
    /// 正确做法是先跨帧抖动尺寸让原生控制器重新下发边界；仍不匹配或 DPI 档变化时重建适配器。
    /// </summary>
    private async Task RepairWebViewAsync(bool nudgeSize = true)
    {
        if (!_adapterReady || _repairingWebView)
        {
            return;
        }

        if (nudgeSize)
        {
            await NudgeWebViewSizeAsync();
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
        if (!WebViewScaleRepair.NeedsCorrection(hostWidth, pageWidth.Value))
        {
            _lastScaleRebuildVersion = -1;
            return;
        }

        await NudgeWebViewSizeAsync();
        await Task.Delay(120);
        pageWidth = await ReadPageCssWidthAsync();
        if (pageWidth is not null
            && WebViewScaleRepair.NeedsCorrection(hostWidth, pageWidth.Value)
            && _lastScaleRebuildVersion != _renderVersion)
        {
            // 同一封邮件只重建一次，避免页面布局本身较窄时进入重建循环。
            _lastScaleRebuildVersion = _renderVersion;
            RebuildWebView();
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
        _lastScaleRebuildVersion = -1;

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

    private void OnShowRequested() => ShowAndActivate();

    public void ShowAndActivate()
    {
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(ShowAndActivate);
            return;
        }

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
    }

}
