using Avalonia.Media.Imaging;
using MailDog.Contracts.Platform;

namespace MailDog.UI.Services;

/// <summary>读取 Engine 落盘的联系人头像缓存。头像是派生文件，原始数据保存在数据库。</summary>
public static class ContactAvatarStore
{
    public static Bitmap? Load(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return null;
        }

        try
        {
            var path = ProductPaths.ContactAvatarFile(email);
            if (!File.Exists(path))
            {
                return null;
            }

            var bytes = File.ReadAllBytes(path);
            if (bytes.Length == 0)
            {
                return null;
            }

            using var stream = new MemoryStream(bytes, writable: false);
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }
}