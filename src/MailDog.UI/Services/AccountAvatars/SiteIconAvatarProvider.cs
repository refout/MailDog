using MailDog.Contracts.Dto;

namespace MailDog.UI.Services.AccountAvatars;

/// <summary>
/// 自有域名的自定义 IMAP 账户：用站点图标当组织标识。
/// 先试 180×180 的 apple-touch-icon.png，再退回 favicon.ico（ICO 会在服务层转成 PNG）。
/// 公共邮箱服务商直接跳过：同一服务商下的多个账户会显示同一张 logo，比首字母更难区分。
/// </summary>
public sealed class SiteIconAvatarProvider : IAccountAvatarProvider
{
    private static readonly HashSet<string> SharedProviderDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "outlook.com", "hotmail.com", "live.com", "msn.com", "outlook.jp", "outlook.com.cn",
        "qq.com", "foxmail.com", "vip.qq.com", "163.com", "126.com", "yeah.net", "188.com",
        "gmail.com", "googlemail.com",
        "icloud.com", "me.com", "mac.com",
        "sina.com", "sina.cn", "sohu.com", "aliyun.com", "139.com", "189.cn", "21cn.com"
    };

    public bool CanHandle(in AccountAvatarRequest request)
        => request.Provider == MailProvider.Custom
            && !SharedProviderDomains.Contains(request.Domain);

    public IReadOnlyList<string> Resolve(in AccountAvatarRequest request)
        =>
        [
            $"https://{request.Domain}/apple-touch-icon.png",
            $"https://{request.Domain}/favicon.ico"
        ];
}
