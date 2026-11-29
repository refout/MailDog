using MailDog.Mail.Storage;

namespace MailDog.Mail.Auth;

public interface IOutlookAuthService
{
    /// <summary>启动浏览器登录流程并立即返回；结果通过 AuthState 事件推送。</summary>
    Task StartAsync(string? loginHint, CancellationToken cancellationToken);

    void Cancel();

    /// <summary>
    /// 取账户在 Microsoft 的个人头像原图。没有 Graph 授权、账户没设头像或请求失败都返回 null，
    /// 调用方据此回退首字母，不应把它当成账户异常。
    /// </summary>
    Task<byte[]?> GetProfilePhotoAsync(AccountRecord account, CancellationToken cancellationToken);
}
