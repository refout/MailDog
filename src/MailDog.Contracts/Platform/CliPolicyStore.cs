using System.Text;
using System.Text.Json;
using MailDog.Contracts.Dto;
using MailDog.Contracts.Serialization;

namespace MailDog.Contracts.Platform;

/// <summary>
/// 旧版 cli-policy.json 读写工具。权限现已由 Engine 保存在数据库并在每个请求上校验，
/// 这里只用于升级时把旧文件导入数据库以及旧测试；CLI 不再读取此文件决定访问权限。
/// </summary>
public static class CliPolicyStore
{
    public const string FileName = "cli-policy.json";

    public static string Path
        => System.IO.Path.Combine(ProductPaths.DataDirectory, FileName);

    public static CliPolicyDto Load(string? path = null)
    {
        var target = path ?? Path;

        try
        {
            if (!File.Exists(target))
            {
                return new CliPolicyDto();
            }

            var json = File.ReadAllText(target, Encoding.UTF8);
            var policy = JsonSerializer.Deserialize(json, IpcJsonContext.Default.CliPolicyDto);
            return policy ?? CorruptPolicy();
        }
        catch
        {
            return CorruptPolicy();
        }
    }

    private static CliPolicyDto CorruptPolicy()
        => new()
        {
            ReadOnly = true,
            AllowedCommands = [],
            AllowedAccounts = [],
            LoadFailed = true
        };

    public static void Save(CliPolicyDto policy, string? path = null)
    {
        var target = path ?? Path;
        var directory = System.IO.Path.GetDirectoryName(target);

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(policy, IpcJsonContext.Default.CliPolicyDto);
        var temporary = target + ".tmp";
        File.WriteAllText(temporary, json, new UTF8Encoding(false));
        File.Move(temporary, target, true);
    }
}
