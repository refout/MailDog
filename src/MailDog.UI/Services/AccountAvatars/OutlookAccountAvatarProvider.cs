using MailDog.Contracts.Dto;

namespace MailDog.UI.Services.AccountAvatars;

/// <summary>
/// Outlook / Microsoft 365：账户头像是 Graph 的 <c>GET /me/photo/$value</c>，要 User.Read 权限。
/// 令牌只存在 Engine 里，所以这里不拼地址，标记成需要 Engine 代取；
/// 没授权或没设头像时 Engine 返回空，界面继续用首字母。
/// </summary>
public sealed class OutlookAccountAvatarProvider : IEngineAccountAvatarProvider
{
    public bool CanHandle(in AccountAvatarRequest request) => request.Provider == MailProvider.Outlook;

    public IReadOnlyList<string> Resolve(in AccountAvatarRequest request) => [];
}
