using Avalonia.Threading;
using MailDog.UI.Views;

namespace MailDog.UI.Services;

/// <summary>Windows 单实例激活：第二个 UI 进程通过事件让已有窗口立即显示。</summary>
internal static class UiActivation
{
    private static MainWindow? _window;
    private static bool _pendingShow;

    public static void Start(EventWaitHandle activationEvent)
    {
        ThreadPool.RegisterWaitForSingleObject(
            activationEvent,
            (_, _) => RequestShow(),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);
    }

    public static void Attach(MainWindow window)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _window = window;

            if (_pendingShow)
            {
                _pendingShow = false;
                window.ShowAndActivate();
            }
        });
    }

    public static void RequestShow()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_window is null)
            {
                _pendingShow = true;
                return;
            }

            _window.ShowAndActivate();
        });
    }
}
