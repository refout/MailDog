using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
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
    private void OnEnvironmentRequested(object? sender, WebViewEnvironmentRequestedEventArgs e)
    {
        if (e is WindowsWebView2EnvironmentRequestedEventArgs windows)
        {
            var folder = Path.Combine(ProductPaths.DataDirectory, "WebView2");

            Directory.CreateDirectory(folder);
            windows.UserDataFolder = folder;
            windows.ProfileName = "MailDog";
            windows.Language = "zh-CN";

            // 正文阅读器只渲染本地生成的 HTML，用不上多站点隔离：
            // 限住渲染进程数、V8 老生代堆和磁盘缓存，空闲时 WebView2 的子进程能少一半。
            windows.AdditionalBrowserArguments = string.Join(
                ' ',
                "--renderer-process-limit=2",
                "--process-per-site",
                "--js-flags=--max-old-space-size=128",
                "--disk-cache-size=67108864");
        }
    }

    private void OnAdapterCreated(object? sender, WebViewAdapterEventArgs e)
    {
        _adapterReady = true;
        _adapterScaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1d;
        _navigationInFlight = false;
        _renderAttempt = 0;
        _renderCancellation?.Cancel();
        _renderCancellation = null;
        StartNavigationIfPending();
    }

    private void OnNavigationStarted(object? sender, WebViewNavigationStartingEventArgs e)
    {
        var request = e.Request;
        if (request is null)
        {
            return;
        }

        // NavigateToString 使用 about:blank/data 导航，不需要外部打开；只有真正的链接才拦截。
        if (request.Scheme is "http" or "https" or "mailto")
        {
            e.Cancel = true;
            OpenExternalUri(request);
            return;
        }

        if (!string.IsNullOrEmpty(request.Scheme) && request.Scheme is not ("about" or "data"))
        {
            e.Cancel = true;
        }
    }

    private static void OpenExternalUri(Uri request)
    {
        try
        {
            Process.Start(new ProcessStartInfo(request.AbsoluteUri) { UseShellExecute = true });
        }
        catch
        {
            // 外部打开失败时不影响阅读。
        }
    }

    private void OnNavigationCompleted(object? sender, WebViewNavigationCompletedEventArgs e)
    {
        if (!_navigationInFlight)
        {
            // 已经由新邮件替换或看门狗取消的导航，不再计入当前邮件的渲染结果。
            return;
        }

        var version = _activeNavigationVersion;
        var elapsedMs = (long)Stopwatch.GetElapsedTime(_activeNavigationStartedAt).TotalMilliseconds;
        _navigationInFlight = false;
        _renderCancellation?.Cancel();
        _renderCancellation = null;

        if (version != _renderVersion)
        {
            ReaderRenderLog.Write("superseded", version, _renderAttempt, _pendingHtml?.Length ?? 0, elapsedMs);
            StartNavigationIfPending();
            return;
        }

        if (e.IsSuccess)
        {
            ReaderRenderLog.Write("success", version, _renderAttempt, _pendingHtml?.Length ?? 0, elapsedMs);
            if (_viewModel.Reader.Error?.StartsWith("HTML 渲染失败", StringComparison.Ordinal) == true)
            {
                _viewModel.Reader.Error = null;
            }

            // 正文每次渲染完都核对一次缩放：适配器建早了会把栅格化比例留在旧 DPI 上。
            _ = Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(
                async () =>
                {
                    await Task.Delay(300);
                    await RepairWebViewAsync(nudgeSize: false);
                });
            return;
        }

        ReaderRenderLog.Write(
            "failed",
            version,
            _renderAttempt,
            _pendingHtml?.Length ?? 0,
            elapsedMs,
            $"NavigationCompleted request={e.Request?.Scheme}");
        HandleCurrentRenderFailure();
    }

    private void StartNavigationIfPending()
    {
        if (!_adapterReady || _navigationInFlight || string.IsNullOrEmpty(_pendingHtml))
        {
            return;
        }

        StartNavigation();
    }

    private void StartNavigation()
    {
        if (!_adapterReady || _navigationInFlight || string.IsNullOrEmpty(_pendingHtml))
        {
            return;
        }

        _renderAttempt++;
        _navigationInFlight = true;
        _activeNavigationVersion = _renderVersion;
        _activeNavigationAttempt = _renderAttempt;
        _activeNavigationStartedAt = Stopwatch.GetTimestamp();

        var html = _pendingHtml;
        var version = _renderVersion;
        var attempt = _renderAttempt;
        var cancellation = new CancellationTokenSource();
        _renderCancellation = cancellation;

        ReaderRenderLog.Write("navigate", version, attempt, html.Length);
        WebView.NavigateToString(html);
        _ = WatchHtmlNavigationAsync(version, attempt, html.Length, cancellation.Token);
    }

    private async Task WatchHtmlNavigationAsync(int version, int attempt, int htmlLength, CancellationToken cancellationToken)
    {
        var visibleElapsed = TimeSpan.Zero;
        var lastCheck = Stopwatch.GetTimestamp();

        try
        {
            while (visibleElapsed < TimeSpan.FromSeconds(HtmlNavigationTimeoutSeconds))
            {
                await Task.Delay(250, cancellationToken);
                if (version != _renderVersion || attempt != _renderAttempt || !_navigationInFlight)
                {
                    return;
                }

                var now = Stopwatch.GetTimestamp();
                var delta = Stopwatch.GetElapsedTime(lastCheck, now);
                lastCheck = now;

                // 窗口最小化或阅读区被覆盖时不计时，避免后台正常等待被当成渲染失败。
                if (WindowState != WindowState.Minimized && IsVisible && WebViewHost.IsVisible)
                {
                    visibleElapsed += delta;
                }
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (version != _renderVersion || attempt != _renderAttempt || !_navigationInFlight)
        {
            return;
        }

        ReaderRenderLog.Write("timeout", version, attempt, htmlLength, (long)TimeSpan.FromSeconds(HtmlNavigationTimeoutSeconds).TotalMilliseconds);
        _renderCancellation?.Cancel();
        _renderCancellation = null;
        // 同样不能立刻清零：Stop 的取消回执会走 OnNavigationCompleted 触发重试，
        // 若收不到回执再由看门狗重建适配器。
        WebView.Stop();
        _ = RebuildIfStopStalledAsync(version, attempt, allowSameVersion: true);
    }

    private void HandleCurrentRenderFailure()
    {
        if (!_viewModel.Reader.UseHtml || _renderAttempt == 0)
        {
            return;
        }

        if (_renderAttempt <= MaxHtmlRetries)
        {
            var version = _renderVersion;
            var expectedAttempt = _renderAttempt;
            var delay = TimeSpan.FromMilliseconds(400 * expectedAttempt);
            var cancellation = new CancellationTokenSource();
            _renderCancellation = cancellation;
            _ = RetryNavigationAsync(version, expectedAttempt, delay, cancellation.Token);
            return;
        }

        ReaderRenderLog.Write("fallback", _renderVersion, _renderAttempt, _pendingHtml?.Length ?? 0);
        _viewModel.Reader.UseHtml = false;
        _viewModel.Reader.Error = "HTML 渲染失败，已重试 2 次并切换为纯文本。";
    }

    private async Task RetryNavigationAsync(
        int version,
        int expectedAttempt,
        TimeSpan delay,
        CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (version != _renderVersion
            || expectedAttempt != _renderAttempt
            || _navigationInFlight
            || !_viewModel.Reader.UseHtml)
        {
            return;
        }

        ReaderRenderLog.Write("retry", version, expectedAttempt + 1, _pendingHtml?.Length ?? 0);
        StartNavigation();
    }

    private void OnOpenReaderHtmlInBrowserClick(object? sender, RoutedEventArgs e)
    {
        var html = _viewModel.Reader.HtmlDocument;
        if (string.IsNullOrWhiteSpace(html))
        {
            return;
        }

        try
        {
            var directory = Path.Combine(Path.GetTempPath(), "MailDog", "render");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"mail-{DateTime.Now:yyyyMMdd-HHmmss}-{_renderVersion}.html");
            File.WriteAllText(path, html, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            _viewModel.HasError = true;
            _viewModel.StatusMessage = $"用浏览器打开失败：{exception.Message}";
        }
    }

    private async void OnAttachmentRowDragPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: AttachmentViewModel attachment } control)
        {
            return;
        }

        if (e.Source is Visual source
            && (source.FindAncestorOfType<Button>(includeSelf: true) is not null
                || source.FindAncestorOfType<CheckBox>(includeSelf: true) is not null))
        {
            return;
        }

        if (e.Pointer.Type == PointerType.Mouse
            && !e.GetCurrentPoint(control).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var selected = _viewModel.Reader.Attachments
            .Where(item => item.IsSelected)
            .ToArray();
        IReadOnlyList<AttachmentViewModel> attachments =
            attachment.IsSelected && selected.Length > 0
                ? selected
                : new[] { attachment };

        e.Handled = true;
        await StartAttachmentDragAsync(e, attachments);
    }

    private async Task StartAttachmentDragAsync(
        PointerPressedEventArgs trigger,
        IReadOnlyList<AttachmentViewModel> attachments)
    {
        try
        {
            var paths = await _viewModel.PrepareAttachmentDragFilesAsync(attachments);
            if (paths.Count == 0)
            {
                return;
            }

            var dataTransfer = new DataTransfer();
            foreach (var path in paths)
            {
                var file = await StorageProvider.TryGetFileFromPathAsync(path);
                if (file is not null)
                {
                    dataTransfer.Add(DataTransferItem.CreateFile(file));
                }
            }

            if (dataTransfer.Items.Count == 0)
            {
                return;
            }

            await DragDrop.DoDragDropAsync(trigger, dataTransfer, DragDropEffects.Copy);
        }
        catch (Exception exception)
        {
            _viewModel.HasError = true;
            _viewModel.StatusMessage = $"拖出附件失败：{exception.Message}";
        }
    }

    /// <summary>阅读区变窄时把次要操作收进“更多操作”，保证复制和更多按钮不被挤出右边界。</summary>
    private void OnReaderPaneSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var compact = e.NewSize.Width < 430;
        ReplyAllButton.IsVisible = !compact;
        ForwardButton.IsVisible = !compact;
        ArchiveButton.IsVisible = !compact;
        MoveButton.IsVisible = !compact;
        SnoozeButton.IsVisible = !compact;
        ThemeButton.IsVisible = !compact;
    }

    private void OnReaderPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReaderViewModel.HtmlDocument))
        {
            _pendingHtml = _viewModel.Reader.HtmlDocument;
            BeginRenderRequest();
        }
    }

    private void BeginRenderRequest()
    {
        _renderVersion++;
        _renderAttempt = 0;
        _renderCancellation?.Cancel();
        _renderCancellation = null;

        if (!_adapterReady || string.IsNullOrEmpty(_pendingHtml))
        {
            if (_navigationInFlight)
            {
                // 不能在这里把 _navigationInFlight 清零：Stop() 触发的取消回执是异步到达的，
                // 提前清零会让旧导航的 canceled 完成事件被算到下一封邮件头上。
                ReaderRenderLog.Write("stop-empty", _activeNavigationVersion, _renderAttempt, 0);
                WebView.Stop();
                var stoppedVersion = _activeNavigationVersion;
                var stoppedAttempt = _activeNavigationAttempt;
                _ = RebuildIfStopStalledAsync(stoppedVersion, stoppedAttempt);
            }

            return;
        }

        if (_navigationInFlight)
        {
            // 串行导航：先停掉上一封邮件，等 NavigationCompleted 收尾后再加载最新正文，
            // 避免两次 NavigateToString 互相取消并被误判为渲染失败。
            ReaderRenderLog.Write("stop-previous", _renderVersion, _renderAttempt, _pendingHtml.Length);
            WebView.Stop();
            var stoppedVersion = _activeNavigationVersion;
            var stoppedAttempt = _activeNavigationAttempt;
            _ = RebuildIfStopStalledAsync(stoppedVersion, stoppedAttempt);
            return;
        }

        StartNavigation();
    }

    /// <summary>Stop 后正常应很快收到旧导航的完成回执；若 2 秒仍没有，直接重建适配器解除挂起。</summary>
    private async Task RebuildIfStopStalledAsync(int stoppedVersion, int stoppedAttempt, bool allowSameVersion = false)
    {
        await Task.Delay(2000);
        if (_navigationInFlight
            && _activeNavigationVersion == stoppedVersion
            && _activeNavigationAttempt == stoppedAttempt
            && (allowSameVersion || stoppedVersion != _renderVersion))
        {
            ReaderRenderLog.Write("stop-stalled", stoppedVersion, _renderAttempt, _pendingHtml?.Length ?? 0);
            RebuildWebView();
        }
    }

    /// <summary>搜索结果列表重建后，列表容器会丢掉选中项；在 UI 刷新后补选第一条。</summary>
    private void OnMessagesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_viewModel.SearchText))
        {
            return;
        }

        Avalonia.Threading.Dispatcher.UIThread.Post(
            () =>
            {
                if (!string.IsNullOrWhiteSpace(_viewModel.SearchText)
                    && MailList.SelectedIndex < 0
                    && MailList.ItemCount > 0)
                {
                    MailList.SelectedIndex = 0;
                }
            },
            Avalonia.Threading.DispatcherPriority.Background);
    }

    private void OnMailListScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (e.Source is not ScrollViewer viewer
            || viewer.Viewport.Height <= 0
            || viewer.Extent.Height <= 0)
        {
            return;
        }

        const double threshold = 240;
        var remaining = viewer.Extent.Height - (viewer.Offset.Y + viewer.Viewport.Height);
        if (remaining > threshold)
        {
            return;
        }

        if (_viewModel.IsLoadingMore || !_viewModel.HasMore)
        {
            return;
        }

        _viewModel.LoadMoreCommand.Execute(null);
    }

    /// <summary>Esc 必须走隧道阶段，否则写作页里的 TextBox 会先吃掉按键。</summary>
    private void OnWindowPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        _viewModel.NoteUserActivity();
        if (_viewModel.IsAppLocked)
        {
            return;
        }

        if (e.Key != Key.Escape)
        {
            return;
        }

        if (_viewModel.IsComposeOpen)
        {
            _viewModel.CloseComposeCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (_viewModel.IsOverlayOpen)
        {
            _viewModel.BackFromOverlayCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        _viewModel.NoteUserActivity();
        if (_viewModel.IsAppLocked)
        {
            return;
        }

        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var editable = e.Source is TextBox;

        if (control
            && !shift
            && e.Key == Key.N
            && !_viewModel.IsOverlayOpen
            && !_viewModel.IsComposeOpen)
        {
            _viewModel.NewMailCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (control
            && e.Key == Key.R
            && !_viewModel.IsOverlayOpen
            && !_viewModel.IsComposeOpen)
        {
            if (shift)
            {
                _viewModel.ReplyAllCommand.Execute(null);
            }
            else
            {
                _viewModel.ReplyCommand.Execute(null);
            }

            e.Handled = true;
            return;
        }

        if (control
            && shift
            && e.Key == Key.F
            && !_viewModel.IsOverlayOpen
            && !_viewModel.IsComposeOpen)
        {
            _viewModel.ForwardCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Delete
            && !editable
            && !_viewModel.IsOverlayOpen
            && !_viewModel.IsComposeOpen
            && _viewModel.SelectedMessage is not null)
        {
            _viewModel.DeleteSelectedCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F5 && !_viewModel.IsOverlayOpen && !_viewModel.IsComposeOpen)
        {
            _viewModel.RefreshCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (control
            && e.Key == Key.A
            && !_viewModel.IsOverlayOpen
            && !editable)
        {
            _viewModel.SelectAllMessagesCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && _viewModel.IsOverlayOpen)
        {
            _viewModel.BackFromOverlayCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.F && !_viewModel.IsOverlayOpen)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.OemComma)
        {
            _viewModel.OpenSettingsCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnEmlDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = FindEmlPath(e.DataTransfer) is not null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnEmlDrop(object? sender, DragEventArgs e)
    {
        if (FindEmlPath(e.DataTransfer) is { } path)
        {
            e.DragEffects = DragDropEffects.Copy;
            e.Handled = true;
            await _viewModel.OpenEmlFileAsync(path);
        }
    }

    private static string? FindEmlPath(IDataTransfer data)
    {
        if (data.TryGetFiles() is not { } files)
        {
            return null;
        }

        foreach (var file in files)
        {
            var path = file.TryGetLocalPath();

            if (path is not null && path.EndsWith(".eml", StringComparison.OrdinalIgnoreCase))
            {
                return path;
            }
        }

        return null;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        Closed -= OnClosed;
        KeyDown -= OnWindowKeyDown;
        RemoveHandler(KeyDownEvent, OnWindowPreviewKeyDown);
        DragDrop.RemoveDragOverHandler(this, OnEmlDragOver);
        DragDrop.RemoveDropHandler(this, OnEmlDrop);
        MailList.RemoveHandler(ScrollViewer.ScrollChangedEvent, OnMailListScrollChanged);
        _viewModel.Messages.CollectionChanged -= OnMessagesCollectionChanged;
        FolderTree.ContainerPrepared -= OnFolderTreeContainerPrepared;
        FolderTree.ContainerClearing -= OnFolderTreeContainerClearing;
        MailList.ContainerPrepared -= OnMailListContainerPrepared;
        MailList.ContainerClearing -= OnMailListContainerClearing;
        ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        SizeChanged -= OnWindowSizeChanged;
        PositionChanged -= OnWindowPositionChanged;
        Screens.Changed -= OnScreensChanged;
        PropertyChanged -= OnWindowStatePropertyChanged;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.ShowRequested -= OnShowRequested;

        _renderCancellation?.Cancel();
        _renderCancellation = null;
        if (_webView is { } view)
        {
            view.EnvironmentRequested -= OnEnvironmentRequested;
            view.AdapterCreated -= OnAdapterCreated;
            view.NavigationStarted -= OnNavigationStarted;
            view.NavigationCompleted -= OnNavigationCompleted;
            WebViewHost.Children.Remove(view);
            _webView = null;
            _adapterReady = false;
        }
        _viewModel.Reader.PropertyChanged -= OnReaderPropertyChanged;
        _viewModel.Dispose();
    }
}
