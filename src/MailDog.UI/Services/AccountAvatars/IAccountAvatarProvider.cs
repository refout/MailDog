using MailDog.Contracts.Dto;

namespace MailDog.UI.Services.AccountAvatars;

/// <summary>
/// 某个邮箱服务商的账户头像来源。新增服务商只要写一个实现、挂进
/// <see cref="AccountAvatarService"/> 的清单，抓取、缓存、降级流程都不用改。
/// </summary>
public interface IAccountAvatarProvider
{
    /// <summary>这个账户是否由本实现负责。按清单顺序取第一个命中的实现。</summary>
    bool CanHandle(in AccountAvatarRequest request);

    /// <summary>
    /// 头像候选地址，按优先级排列。返回空表示“这个账户确实没有可取的账号头像”，
    /// 调用方会回退到首字母色块。
    /// </summary>
    IReadOnlyList<string> Resolve(in AccountAvatarRequest request);
}

/// <summary>
/// 需要 Engine 带着授权去取的头像：UI 侧拼不出地址，也不该碰令牌，
/// 只能向后台进程要图片字节。
/// </summary>
public interface IEngineAccountAvatarProvider : IAccountAvatarProvider
{
}
