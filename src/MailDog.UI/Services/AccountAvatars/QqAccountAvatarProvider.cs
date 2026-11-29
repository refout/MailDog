using MailDog.Contracts.Dto;

namespace MailDog.UI.Services.AccountAvatars;

/// <summary>
/// QQ 数字邮箱：QQ 号就是账号本身，qlogo 返回的就是账号头像，不需要授权。
/// 别名（myalias@qq.com）和 Foxmail 地址换不出头像，硬拼号段会拿到别人的图，所以不处理。
/// </summary>
public sealed class QqAccountAvatarProvider : IAccountAvatarProvider
{
    private const int AvatarSize = 160;

    public bool CanHandle(in AccountAvatarRequest request)
        => request.Provider == MailProvider.QQ
            && request.Domain == "qq.com"
            && IsQqNumber(request.Account);

    public IReadOnlyList<string> Resolve(in AccountAvatarRequest request)
        => [$"https://q.qlogo.cn/g?b=qq&nk={request.Account}&s={AvatarSize}"];

    private static bool IsQqNumber(string account)
    {
        if (account.Length is < 5 or > 12)
        {
            return false;
        }

        foreach (var ch in account)
        {
            if (ch is < '0' or > '9')
            {
                return false;
            }
        }

        return true;
    }
}
