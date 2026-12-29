using System.Text.Json;
using MailDog.Contracts.Dto;
using MailDog.UI.Services;

namespace MailDog.UI.Tests;

public sealed class StartupSnapshotTests
{
    [Fact]
    public void SourceGeneratedSerializationRoundTrips()
    {
        var snapshot = new StartupSnapshot
        {
            Theme = "dark",
            Density = "normal",
            Material = "acrylic",
            BackgroundColor = "#112233",
            BackgroundOpacity = 72,
            FolderTitle = "所有收件箱",
            SelectedMessageId = 10,
            SelectedBodyPlain = "正文缓存",
            Accounts =
            [
                new StartupAccountSnapshot
                {
                    IsDefault = true,
                    Account = new AccountDto
                    {
                        Id = "account-1",
                        Email = "me@example.com",
                        DisplayName = "我",
                        Provider = MailProvider.QQ,
                        Status = AccountStatus.Ok
                    },
                    Folders =
                    [
                        new FolderDto
                        {
                            Id = 20,
                            AccountId = "account-1",
                            Name = "收件箱",
                            FullName = "INBOX",
                            Role = FolderRole.Inbox,
                            UnreadCount = 3
                        }
                    ]
                }
            ],
            Messages =
            [
                new MailSummaryDto
                {
                    Id = 10,
                    FolderId = 20,
                    AccountId = "account-1",
                    Subject = "主题",
                    FromName = "Alice",
                    FromAddress = "alice@example.com",
                    Preview = "预览",
                    Date = DateTimeOffset.UtcNow,
                    Flags = MailFlags.Seen | MailFlags.Flagged
                }
            ]
        };

        var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, StartupSnapshotJsonContext.Default.StartupSnapshot);
        var loaded = JsonSerializer.Deserialize(bytes, StartupSnapshotJsonContext.Default.StartupSnapshot);

        Assert.NotNull(loaded);
        Assert.Equal("dark", loaded!.Theme);
        Assert.Equal("正文缓存", loaded.SelectedBodyPlain);
        var account = Assert.Single(loaded.Accounts);
        Assert.Equal("me@example.com", account.Account.Email);
        Assert.Equal(3, Assert.Single(account.Folders).UnreadCount);
        var message = Assert.Single(loaded.Messages);
        Assert.Equal("主题", message.Subject);
        Assert.True(message.Flags.HasFlag(MailFlags.Flagged));
    }
}