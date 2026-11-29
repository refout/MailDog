using MailDog.Contracts.Dto;
using MailDog.UI.Services;

namespace MailDog.UI.Tests;

public sealed class AccountAvatarServiceTests
{
    [Fact]
    public void QqNumberUsesQqAvatar()
    {
        var candidates = AccountAvatarService.ResolveCandidates(MailProvider.QQ, "10001@qq.com");

        var url = Assert.Single(candidates);
        Assert.StartsWith("https://q.qlogo.cn/g?b=qq&nk=10001&s=", url, StringComparison.Ordinal);
    }

    [Fact]
    public void QqAliasFallsBackToInitial()
    {
        // 别名地址没有对应的 qlogo，硬拼会拿到别人的头像。
        Assert.Empty(AccountAvatarService.ResolveCandidates(MailProvider.QQ, "myalias@qq.com"));
        Assert.Empty(AccountAvatarService.ResolveCandidates(MailProvider.QQ, "10001@foxmail.com"));
    }

    [Fact]
    public void SharedProviderDomainsAreSkipped()
    {
        // 同一服务商多账户会显示同一张 logo，不如保留首字母区分。
        Assert.Empty(AccountAvatarService.ResolveCandidates(MailProvider.Outlook, "a@outlook.com"));
        Assert.Empty(AccountAvatarService.ResolveCandidates(MailProvider.Outlook, "a@hotmail.com"));
        Assert.Empty(AccountAvatarService.ResolveCandidates(MailProvider.Custom, "a@163.com"));
    }

    [Fact]
    public void CustomDomainUsesSiteIcon()
    {
        var candidates = AccountAvatarService.ResolveCandidates(MailProvider.Custom, "me@junai-tech.com");

        Assert.Equal(
            new[] { "https://junai-tech.com/apple-touch-icon.png", "https://junai-tech.com/favicon.ico" },
            candidates);
    }

    [Theory]
    [InlineData("no-at-sign")]
    [InlineData("@qq.com")]
    [InlineData("a@")]
    [InlineData("a@localhost")]
    [InlineData("a@bad host.com")]
    [InlineData("a@.com")]
    public void MalformedAddressIsRejected(string email)
    {
        Assert.Empty(AccountAvatarService.ResolveCandidates(MailProvider.Custom, email));
    }
}
