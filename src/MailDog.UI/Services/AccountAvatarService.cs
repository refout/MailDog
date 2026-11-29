using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using Avalonia.Media.Imaging;
using MailDog.Contracts.Dto;
using MailDog.Contracts.Platform;
using MailDog.UI.Services.AccountAvatars;
using SkiaSharp;

namespace MailDog.UI.Services;

/// <summary>
/// 账户头像解析：按服务商清单取第一个能负责的实现，拿到图就缓存，拿不到返回 null，
/// 由界面退回“首字母色块”。
/// 地址型来源在 UI 里直接下载；需要令牌的（Outlook）通过回调向 Engine 要字节，UI 不碰凭据。
/// </summary>
public static class AccountAvatarService
{
    private const int MaxBytes = 512 * 1024;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static readonly TimeSpan CacheLifetime = TimeSpan.FromDays(7);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(6);
    private static readonly SemaphoreSlim Gate = new(3, 3);
    private static readonly HttpClient Http = CreateHttpClient();

    // 和托盘通知头像（Engine 的 AvatarIconFactory）共用 avatars 根目录，账户头像单独放一层，互不干扰。
    private static readonly string CacheRoot = Path.Combine(ProductPaths.DataDirectory, "avatars", "accounts");

    /// <summary>
    /// 按服务商顺序排列的头像来源。新增服务商只加一个 <see cref="IAccountAvatarProvider"/> 实现，
    /// 越靠前优先级越高。
    /// </summary>
    private static readonly IAccountAvatarProvider[] Providers =
    [
        new QqAccountAvatarProvider(),
        new OutlookAccountAvatarProvider(),
        new SiteIconAvatarProvider()
    ];

    /// <summary>
    /// 按账户 ID 取头像。返回 null 表示“没有可用头像”，调用方保留首字母即可，不需要区分失败原因。
    /// </summary>
    /// <param name="engineSource">需要授权的服务商（Outlook）由它向 Engine 要图片字节；为 null 时该路径直接回退首字母。</param>
    public static async Task<Bitmap?> LoadAsync(
        string accountId,
        MailProvider provider,
        string email,
        Func<string, Task<byte[]?>>? engineSource = null)
    {
        if (string.IsNullOrWhiteSpace(accountId) || string.IsNullOrWhiteSpace(email))
        {
            return null;
        }

        if (!AccountAvatarRequest.TryCreate(provider, email, out var request))
        {
            return null;
        }

        var source = SelectProvider(request);
        if (source is null)
        {
            return null;
        }

        var stem = ToSafeFileName(accountId);
        var imagePath = Path.Combine(CacheRoot, stem + ".img");
        var missPath = Path.Combine(CacheRoot, stem + ".none");

        if (TryReadFresh(imagePath, CacheLifetime, out var cached))
        {
            var cachedBitmap = Decode(cached);
            if (cachedBitmap is not null)
            {
                return cachedBitmap;
            }

            TryDelete(imagePath);
        }

        if (source is IEngineAccountAvatarProvider)
        {
            return await LoadFromEngineAsync(accountId, engineSource, imagePath).ConfigureAwait(false);
        }

        if (IsFresh(missPath, CacheLifetime))
        {
            return null;
        }

        return await LoadFromUrlsAsync(source.Resolve(request), imagePath, missPath).ConfigureAwait(false);
    }

    /// <summary>
    /// 按服务商清单解析地址型头像来源。返回空表示这个账户没有可拼出的账号方头像。
    /// 需要 Engine 授权的服务商这里也是空——它的字节走回调，不走 URL。
    /// </summary>
    internal static IReadOnlyList<string> ResolveCandidates(MailProvider provider, string email)
    {
        if (!AccountAvatarRequest.TryCreate(provider, email, out var request))
        {
            return [];
        }

        return SelectProvider(request)?.Resolve(request) ?? [];
    }

    private static IAccountAvatarProvider? SelectProvider(in AccountAvatarRequest request)
    {
        foreach (var source in Providers)
        {
            if (source.CanHandle(request))
            {
                return source;
            }
        }

        return null;
    }

    /// <summary>
    /// 需要授权的头像不写失败标记：用户重新登录授权后，下次进来必须能立刻拿到图，
    /// 而不是被一个 7 天的“没有头像”标记挡住。Engine 侧自己做退避。
    /// </summary>
    private static async Task<Bitmap?> LoadFromEngineAsync(
        string accountId,
        Func<string, Task<byte[]?>>? engineSource,
        string imagePath)
    {
        if (engineSource is null)
        {
            return null;
        }

        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            byte[]? photo;
            try
            {
                photo = await engineSource(accountId).ConfigureAwait(false);
            }
            catch
            {
                return null;
            }

            var normalized = photo is null ? null : Normalize(photo);
            var bitmap = normalized is null ? null : Decode(normalized);
            if (bitmap is null || normalized is null)
            {
                return null;
            }

            WriteCache(imagePath, normalized);
            return bitmap;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<Bitmap?> LoadFromUrlsAsync(
        IReadOnlyList<string> candidates,
        string imagePath,
        string missPath)
    {
        if (candidates.Count == 0)
        {
            return null;
        }

        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var url in candidates)
            {
                var bytes = await DownloadAsync(url).ConfigureAwait(false);
                if (bytes is null)
                {
                    continue;
                }

                var bitmap = Decode(bytes);
                if (bitmap is null)
                {
                    continue;
                }

                WriteCache(imagePath, bytes);
                TryDelete(missPath);
                return bitmap;
            }

            WriteCache(missPath, []);
            return null;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<byte[]?> DownloadAsync(string url)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/*"));
            using var response = await Http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            if (response.Content.Headers.ContentLength is > MaxBytes)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer).ConfigureAwait(false);
            if (buffer.Length is 0 or > MaxBytes)
            {
                return null;
            }

            return Normalize(buffer.ToArray());
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 统一成 PNG 再交给 Avalonia。站点图标大量是 ICO/BMP 帧，交给 Skia 解码后重新编码最稳妥，
    /// 缓存下来的也都是可直接渲染的 PNG。
    /// </summary>
    private static byte[]? Normalize(byte[] bytes)
    {
        if (bytes.AsSpan().StartsWith(PngSignature))
        {
            return bytes;
        }

        try
        {
            using var decoded = SKBitmap.Decode(bytes);
            if (decoded is null)
            {
                return null;
            }

            using var image = SKImage.FromBitmap(decoded);
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            return data?.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static Bitmap? Decode(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 3,
            AutomaticDecompression = DecompressionMethods.All
        };

        var client = new HttpClient(handler) { Timeout = RequestTimeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MailDog/1.0");
        return client;
    }

    private static string ToSafeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            builder.Append(Array.IndexOf(invalid, ch) >= 0 ? '_' : ch);
        }

        return builder.ToString();
    }

    private static bool TryReadFresh(string path, TimeSpan lifetime, out byte[] bytes)
    {
        bytes = [];
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0 || DateTime.UtcNow - info.LastWriteTimeUtc > lifetime)
            {
                return false;
            }

            bytes = File.ReadAllBytes(path);
            return bytes.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsFresh(string path, TimeSpan lifetime)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && DateTime.UtcNow - info.LastWriteTimeUtc <= lifetime;
        }
        catch
        {
            return false;
        }
    }

    private static void WriteCache(string path, byte[] bytes)
    {
        try
        {
            Directory.CreateDirectory(CacheRoot);
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            // 缓存写不进去不影响本次显示。
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // 忽略：缓存文件被占用时留到下次覆盖。
        }
    }
}
