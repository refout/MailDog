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

    private string[] _allowedAccounts = [];

    /// <summary>允许命令行访问的邮箱地址；默认空名单，即默认全部拒绝，需在界面里逐个勾选。</summary>
    public string[] AllowedAccounts
    {
        get => _allowedAccounts;
        set => _allowedAccounts = value ?? [];
    }

    /// <summary>策略文件存在但无法解析时由 <see cref="Platform.CliPolicyStore"/> 标记；仅旧版文件迁移使用。</summary>
    [JsonIgnore]
    public bool LoadFailed { get; set; }

    public bool IsAccountAllowed(string? email)
    {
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
