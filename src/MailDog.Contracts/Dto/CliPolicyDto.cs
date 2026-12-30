using System.Text.Json.Serialization;

namespace MailDog.Contracts.Dto;/// <summary>CLI 的 Agent 权限边界。文件由 UI 维护，CLI 在每次启动时读取。</summary>
public sealed class CliPolicyDto
{
    public static readonly string[] WriteCommands =
    [
        "draft", "send", "mark", "move", "cancel", "snooze", "approve"
    ];

    public bool ReadOnly { get; set; }

    public bool RedactBody { get; set; } = true;

    public int AuditRetentionDays { get; set; } = 30;

    public string[] AllowedCommands { get; set; } = WriteCommands.ToArray();

    /// <summary>允许命令行访问的邮箱地址；null 表示不限制，所有邮箱都可访问。</summary>
    public string[]? AllowedAccounts { get; set; }

    /// <summary>是否按邮箱名单限制访问；空名单表示全部邮箱都不允许。</summary>
    [JsonIgnore]
    public bool RestrictsAccounts => AllowedAccounts is not null;

    public bool IsAccountAllowed(string? email)
    {
        if (AllowedAccounts is null)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(email))
        {
            return false;
        }

        var target = email.Trim();
        return AllowedAccounts.Any(item =>
            string.Equals(item?.Trim(), target, StringComparison.OrdinalIgnoreCase));
    }

    public bool IsAllowed(string? command)
    {
        if (string.IsNullOrWhiteSpace(command) || !WriteCommands.Contains(command, StringComparer.OrdinalIgnoreCase))
        {
            return true;
        }

        if (ReadOnly)
        {
            return false;
        }

        return AllowedCommands?.Any(item => string.Equals(item, command, StringComparison.OrdinalIgnoreCase)) == true;
    }
}
