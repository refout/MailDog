using System.Text.Json;
using MailDog.Contracts.Dto;
using MailDog.Contracts.Platform;
using MailDog.Contracts.Serialization;

namespace MailDog.Mail.Storage;

public sealed partial class SqliteStore
{
    public const string CliPolicySettingKey = "cliPolicy";

    /// <summary>读取命令行 Agent 权限；从未配置或内容损坏时返回默认全拒绝（邮箱）或全部拒绝（损坏）。</summary>
    public CliPolicyDto GetCliPolicy()
    {
        var json = GetSetting(CliPolicySettingKey);

        if (string.IsNullOrWhiteSpace(json))
        {
            return new CliPolicyDto();
        }

        try
        {
            var policy = JsonSerializer.Deserialize(json, IpcJsonContext.Default.CliPolicyDto);
            if (policy is null)
            {
                return DenyAllCliPolicy();
            }

            policy.AllowedCommands ??= CliPolicyDto.WriteCommands.ToArray();
            return policy;
        }
        catch (JsonException)
        {
            return DenyAllCliPolicy();
        }
    }

    public void SaveCliPolicy(CliPolicyDto policy)
    {
        var json = JsonSerializer.Serialize(policy, IpcJsonContext.Default.CliPolicyDto);
        SetSetting(CliPolicySettingKey, json);
    }

    /// <summary>升级时把旧版 cli-policy.json 导入数据库；旧文件之后不再作为权限依据。</summary>
    public void MigrateLegacyCliPolicy(string legacyPath)
    {
        if (!string.IsNullOrWhiteSpace(GetSetting(CliPolicySettingKey)) || !File.Exists(legacyPath))
        {
            return;
        }

        var legacy = CliPolicyStore.Load(legacyPath);

        if (legacy.LoadFailed)
        {
            return;
        }

        SaveCliPolicy(legacy);
    }

    private static CliPolicyDto DenyAllCliPolicy()
        => new()
        {
            ReadOnly = true,
            AllowedCommands = [],
            AllowedAccounts = []
        };
}
