using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MailDog.UI.Services;
using MailDog.UI.ViewModels;

namespace MailDog.UI.Views;

public partial class ContactsDetailView : UserControl
{
    public ContactsDetailView()
    {
        InitializeComponent();
    }

    private ContactsViewModel? Vm => DataContext as ContactsViewModel;

    private async void OnPickAvatarClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        try
        {
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "选择联系人头像",
                AllowMultiple = false,
                FileTypeFilter = [FilePickerFileTypes.ImageAll]
            });
            var file = files.FirstOrDefault();
            if (file is null)
            {
                return;
            }

            await using var stream = await file.OpenReadAsync();
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk)) > 0)
            {
                if (buffer.Length + read > ContactAvatarProcessor.MaxInputBytes)
                {
                    throw new InvalidOperationException("图片不能超过 2 MB。");
                }

                buffer.Write(chunk, 0, read);
            }

            vm.SetAvatarBytes(ContactAvatarProcessor.Process(buffer.ToArray()));
        }
        catch (Exception exception)
        {
            vm.StatusMessage = $"头像处理失败：{exception.Message}";
        }
    }

    private void OnClearAvatarClick(object? sender, RoutedEventArgs e)
    {
        Vm?.ClearAvatar();
    }
}