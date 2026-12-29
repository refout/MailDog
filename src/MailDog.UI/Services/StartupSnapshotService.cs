using System.Text.Json;
using System.Text.Json.Serialization;
using MailDog.Contracts.Dto;
using MailDog.Contracts.Platform;

namespace MailDog.UI.Services;

/// <summary>UI 自己的首屏快照，只保存首屏展示所需的最小数据，Engine 连接后会被权威数据覆盖。</summary>
public sealed class StartupSnapshot
{
    public int Version { get; init; } = 1;

    public bool AppLockEnabled { get; init; }

    public string Theme { get; init; } = "system";

    public string Density { get; init; } = "compact";

    public string Material { get; init; } = "mica";

    public string? BackgroundColor { get; init; }

    public int BackgroundOpacity { get; init; } = 85;

    public StartupAccountSnapshot[] Accounts { get; init; } = [];

    public MailSummaryDto[] Messages { get; init; } = [];

    public long? SelectedMessageId { get; init; }

    public long? SelectedFolderId { get; init; }

    public string FolderTitle { get; init; } = "所有收件箱";

    public string? SelectedBodyPlain { get; init; }
}

public sealed class StartupAccountSnapshot
{
    public AccountDto Account { get; init; } = new();

    public FolderDto[] Folders { get; init; } = [];

    public bool IsDefault { get; init; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(StartupSnapshot))]
internal partial class StartupSnapshotJsonContext : JsonSerializerContext
{
}

public static class StartupSnapshotService
{
    private const int CurrentVersion = 1;

    private static string SnapshotPath
        => Path.Combine(ProductPaths.DataDirectory, "ui-cache", "startup.json");

    public static StartupSnapshot? Load()
    {
        try
        {
            if (!File.Exists(SnapshotPath))
            {
                return null;
            }

            var bytes = File.ReadAllBytes(SnapshotPath);
            if (bytes.Length == 0)
            {
                return null;
            }

            var snapshot = JsonSerializer.Deserialize(bytes, StartupSnapshotJsonContext.Default.StartupSnapshot);
            return snapshot is { Version: CurrentVersion } ? snapshot : null;
        }
        catch
        {
            return null;
        }
    }

    public static void Save(StartupSnapshot snapshot)
    {
        try
        {
            var directory = Path.GetDirectoryName(SnapshotPath);
            if (string.IsNullOrEmpty(directory))
            {
                return;
            }

            Directory.CreateDirectory(directory);
            var temporary = SnapshotPath + ".tmp";
            var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, StartupSnapshotJsonContext.Default.StartupSnapshot);
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, SnapshotPath, overwrite: true);
        }
        catch
        {
            // 首屏快照只是加速缓存，写失败不影响正常使用。
        }
    }

    public static void Delete()
    {
        try
        {
            if (File.Exists(SnapshotPath))
            {
                File.Delete(SnapshotPath);
            }
        }
        catch
        {
            // 清理失败不影响应用锁与正常运行。
        }
    }
}