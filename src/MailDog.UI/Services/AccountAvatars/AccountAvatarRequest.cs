using MailDog.Contracts.Dto;

namespace MailDog.UI.Services.AccountAvatars;

/// <summary>
/// 一次头像解析的输入。地址只在这里拆一次，各服务商实现不用重复解析，
/// 也拿不到除邮箱地址以外的东西（不需要令牌、不碰凭据）。
/// </summary>
public readonly record struct AccountAvatarRequest(
    MailProvider Provider,
    string Email,
    string Account,
    string Domain)
{
    /// <summary>拆不出合法域名时返回 false，调用方直接回退首字母。</summary>
    public static bool TryCreate(MailProvider provider, string email, out AccountAvatarRequest request)
    {
        request = default;

        if (string.IsNullOrWhiteSpace(email))
        {
            return false;
        }

        var at = email.LastIndexOf('@');
        if (at <= 0 || at >= email.Length - 1)
        {
            return false;
        }

        var account = email[..at].Trim();
        var domain = email[(at + 1)..].Trim().ToLowerInvariant();
        if (!IsSafeHost(domain))
        {
            return false;
        }

        request = new AccountAvatarRequest(provider, email, account, domain);
        return true;
    }

    private static bool IsSafeHost(string host)
    {
        if (host.Length is 0 or > 253)
        {
            return false;
        }

        foreach (var ch in host)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '.'))
            {
                return false;
            }
        }

        return host.Contains('.') && !host.StartsWith('.') && !host.EndsWith('.');
    }
}
