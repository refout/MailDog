using MailDog.Contracts.Dto;
using MailDog.Contracts.Messages;
using MailDog.Mail.Storage;
using Microsoft.Data.Sqlite;

namespace MailDog.Mail.Tests;

[Collection("Sqlite")]
public sealed class ContactStoreTests : IDisposable
{
    private readonly string _directory;
    private readonly string _databasePath;
    private readonly SqliteStore _store;

    public ContactStoreTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "maildog-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "contacts.db");
        _store = new SqliteStore(_databasePath);
    }

    [Fact]
    public void ContactOverridesHistoryAndDeleteHidesIt()
    {
        var account = CreateAccount();
        _store.UpsertAccount(account);
        _store.UpsertFolders(account.Id,
        [
            new FolderRecord(0, account.Id, "INBOX", "收件箱", FolderRole.Inbox, 0, 0, 0, 0)
        ]);
        var folder = Assert.Single(_store.GetFolders(account.Id));
        var now = DateTimeOffset.UtcNow;
        _store.UpsertMessages(account.Id, folder.Id,
        [
            CreateMessage(account.Id, folder.Id, 1, "alice@example.com", "Alice", now),
            CreateMessage(account.Id, folder.Id, 2, "bob@example.com", "Bob", now.AddMinutes(-1))
        ]);

        var initial = _store.QueryContacts(100);
        Assert.Equal(2, initial.Count);
        Assert.All(initial, item => Assert.False(item.IsManual));
        Assert.Empty(_store.QueryContacts(100, savedOnly: true));

        _store.SaveContact(new SaveContactRequest
        {
            Email = "Alice@Example.com",
            Name = "Alice Chen",
            Note = "客户",
            Avatar = [1, 2, 3]
        });

        var saved = Assert.Single(_store.QueryContacts(100), item => item.Address.Equals("Alice@Example.com", StringComparison.OrdinalIgnoreCase));
        Assert.True(saved.IsManual);
        Assert.Equal("Alice Chen", saved.Name);
        Assert.Equal("客户", saved.Note);
        Assert.True(saved.HasAvatar);
        Assert.Single(_store.QueryContacts(100, savedOnly: true), item => item.Address.Equals("Alice@Example.com", StringComparison.OrdinalIgnoreCase));

        _store.SaveContact(new SaveContactRequest
        {
            Email = "alice@example.com",
            Name = "Alice Updated",
            Note = "备注"
        });
        var preserved = Assert.Single(_store.QueryContacts(100), item => item.Address.Equals("alice@example.com", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("Alice Updated", preserved.Name);
        Assert.True(preserved.HasAvatar);

        _store.SaveContact(new SaveContactRequest
        {
            Email = "alice@example.com",
            Name = "Alice Updated",
            RemoveAvatar = true
        });
        var removed = Assert.Single(_store.QueryContacts(100), item => item.Address.Equals("alice@example.com", StringComparison.OrdinalIgnoreCase));
        Assert.False(removed.HasAvatar);

        _store.DeleteContact("alice@example.com");
        var afterDelete = _store.QueryContacts(100);
        var remaining = Assert.Single(afterDelete);
        Assert.Equal("bob@example.com", remaining.Address);
        Assert.Empty(_store.QueryContacts(100, savedOnly: true));

        _store.SaveContact(new SaveContactRequest { Email = "alice@example.com", Name = "Alice Back" });
        Assert.Contains(_store.QueryContacts(100), item => item.Address.Equals("alice@example.com", StringComparison.OrdinalIgnoreCase) && item.IsManual);
    }

    [Fact]
    public void MigrationRemovesOnlyBogusInlineBodyAttachments()
    {
        var account = CreateAccount();
        _store.UpsertAccount(account);
        _store.UpsertFolders(account.Id,
        [
            new FolderRecord(0, account.Id, "INBOX", "收件箱", FolderRole.Inbox, 0, 0, 0, 0)
        ]);
        var folder = Assert.Single(_store.GetFolders(account.Id));
        var message = CreateMessage(account.Id, folder.Id, 1, "apple@example.com", "Apple", DateTimeOffset.UtcNow);
        var inserted = _store.UpsertMessages(account.Id, folder.Id, [message]);
        var messageId = inserted.Latest!.Id;

        _store.SaveBody(messageId, "<p>receipt</p>", "receipt", false,
        [
            new AttachmentRecord("attachment", "text/plain", 10, null, true),
            new AttachmentRecord("attachment", "text/html", 20, null, true),
            new AttachmentRecord("receipt.pdf", "application/pdf", 30, null, false)
        ]);

        using (var connection = new SqliteConnection($"Data Source={_databasePath};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version = 15;";
            command.ExecuteNonQuery();
        }

        _store.Dispose();
        using var migrated = new SqliteStore(_databasePath);
        var body = migrated.GetBody(messageId);

        Assert.NotNull(body);
        var attachment = Assert.Single(body!.Attachments);
        Assert.Equal("receipt.pdf", attachment.FileName);
    }

    private static AccountRecord CreateAccount()
        => new(
            "account-1",
            MailProvider.QQ,
            "me@qq.com",
            "我",
            "password",
            null,
            DateTimeOffset.UtcNow,
            null,
            AccountStatus.Ok,
            null);

    private static MessageRecord CreateMessage(
        string accountId,
        long folderId,
        uint uid,
        string fromAddress,
        string fromName,
        DateTimeOffset date)
        => new(
            0,
            accountId,
            folderId,
            uid,
            $"message-{uid}",
            $"主题 {uid}",
            fromName,
            fromAddress,
            "me@qq.com",
            string.Empty,
            date,
            1024,
            MailFlags.None,
            false,
            string.Empty,
            BodyStates.NotFetched);

    public void Dispose()
    {
        _store.Dispose();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}