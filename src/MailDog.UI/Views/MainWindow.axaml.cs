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
    private const int DwmwaColorDefault = unchecked((int)0xFFFFFFFF);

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
    private bool _webViewBoundsSyncRunning;
    private bool _webViewBoundsSyncRequested;
    private bool _allowClose;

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

        if (OperatingSystem.IsLinux())
        {
            // Ubuntu 22.04 只有 WebKitGTK；优先用它，WPE 2.0 仅作为新发行版的备选。
            WebView.AdapterPreference = new[]
            {
                Avalonia.Platform.WebViewAdapterType.WebKitGtk,
                Avalonia.Platform.WebViewAdapterType.WpeWebKit
            };
        }

        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragOverHandler(this, OnEmlDragOver);
        DragDrop.AddDropHandler(this, OnEmlDrop);

        WebView.EnvironmentRequested += OnEnvironmentRequested;
        WebView.AdapterCreated += OnAdapterCreated;
        WebView.NavigationStarted += OnNavigationStarted;
        WebView.NavigationCompleted += OnNavigationCompleted;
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
        ScalingChanged += OnScalingChanged;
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
        RequestWebViewBoundsSync();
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

    private void OnScalingChanged(object? sender, EventArgs e)
    {
        RequestWebViewBoundsSync();
    }

    private void OnWindowStatePropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != WindowStateProperty || WindowState == WindowState.Minimized)
        {
            return;
        }

        RequestWebViewBoundsSync();
    }

    /// <summary>
    /// 原生 WebView 挂在一个独立窗口上，最小化还原、从托盘显示、覆盖页关闭或系统缩放变化后，
    /// 即使逻辑尺寸没变也可能保留旧的浏览器缩放比例。这里在多个可见性变化点统一补一次真实尺寸下发，
    /// 并且分两帧完成 1px 的轻微布局抖动，避免布局合并后原生窗口没收到边界更新。
    /// </summary>
    private void RequestWebViewBoundsSync()
    {
        _webViewBoundsSyncRequested = true;
        if (_webViewBoundsSyncRunning)
        {
            return;
        }

        _webViewBoundsSyncRunning = true;
        _ = RunWebViewBoundsSyncAsync();
    }

    private async Task RunWebViewBoundsSyncAsync()
    {
        try
        {
            while (_webViewBoundsSyncRequested)
            {
                _webViewBoundsSyncRequested = false;

                for (var frame = 0; frame < 3; frame++)
                {
                    await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(
                        () => { },
                        Avalonia.Threading.DispatcherPriority.Background);

                    if (_adapterReady && WebView.IsVisible && WebView.Bounds.Width > 2 && WebView.Bounds.Height > 2)
                    {
                        break;
                    }
                }

                if (!_adapterReady || !WebView.IsVisible || WebView.Bounds.Width <= 2 || WebView.Bounds.Height <= 2)
                {
                    continue;
                }

                var margin = WebView.Margin;
                WebView.Margin = new Thickness(margin.Left, margin.Top, margin.Right, margin.Bottom + 1);
                WebView.UpdateLayout();

                await Task.Delay(32);

                WebView.Margin = margin;
                WebView.UpdateLayout();

                await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(
                    () => { },
                    Avalonia.Threading.DispatcherPriority.Background);
            }
        }
        catch
        {
            // 窗口关闭或原生控件已销毁时忽略尺寸同步异常。
        }
        finally
        {
            _webViewBoundsSyncRunning = false;
            if (_webViewBoundsSyncRequested)
            {
                RequestWebViewBoundsSync();
            }
        }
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
            RequestWebViewBoundsSync();
        });
    }

}
