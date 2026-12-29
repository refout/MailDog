using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;

namespace MailDog.UI.Views;

public partial class MainWindow
{
    private async void OnCopySubjectClick(object? sender, RoutedEventArgs e)
        => await CopyReaderTextAsync(_viewModel.Reader.Subject, "主题");

    private async void OnCopySenderNameClick(object? sender, RoutedEventArgs e)
        => await CopyReaderTextAsync(_viewModel.Reader.SenderName, "发件人名称");

    private async void OnCopySenderAddressClick(object? sender, RoutedEventArgs e)
        => await CopyReaderTextAsync(_viewModel.Reader.SenderAddress, "发件人邮箱");

    private async void OnCopyBodyClick(object? sender, RoutedEventArgs e)
        => await CopyReaderTextAsync(_viewModel.Reader.CopyText, "正文");

    private async Task CopyReaderTextAsync(string? text, string label)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            _viewModel.StatusMessage = $"没有可复制的{label}。";
            return;
        }

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            _viewModel.StatusMessage = "当前环境不支持剪贴板。";
            return;
        }

        try
        {
            await clipboard.SetTextAsync(text);
            _viewModel.StatusMessage = $"已复制{label}。";
        }
        catch (Exception exception)
        {
            _viewModel.StatusMessage = $"复制失败：{exception.Message}";
        }
    }
}