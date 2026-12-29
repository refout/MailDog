using MailDog.Contracts.Dto;
using MailDog.Mail.Storage;
using Microsoft.Data.Sqlite;

namespace MailDog.Mail.Tests;

[Collection("Sqlite")]
public sealed class MailStorageMigrationTests : IDisposable
{
    private readonly string _directory;
    private readonly string _databasePath;
    private readonly SqliteStore _store;

    public MailStorageMigrationTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "maildog-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "storage.db");
        _store = new SqliteStore(_databasePath);
    }

    [Fact]
    public void ContactsTableFromOldVersionIsDropped()
    {
        _store.Dispose();
        using (var connection = new SqliteConnection($"Data Source={_databasePath};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE contacts (email_norm TEXT PRIMARY KEY);
                PRAGMA user_version = 18;
                """;
            command.ExecuteNonQuery();
        }

        using var migrated = new SqliteStore(_databasePath);
        using var check = new SqliteConnection($"Data Source={_databasePath};Pooling=False");
        check.Open();
        using var query = check.CreateCommand();
        query.CommandText = """
            SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'contacts';
            PRAGMA user_version;
            """;
        using var reader = query.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(0, reader.GetInt64(0));
        Assert.True(reader.NextResult());
        Assert.True(reader.Read());
        Assert.Equal(19, reader.GetInt64(0));
    }

    [Fact]
    public void QueryContactsAggregatesMailHistory()
    {
        var account = new AccountRecord(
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

        var items = _store.QueryContacts(100);

        Assert.Equal(2, items.Count);
        Assert.Equal("alice@example.com", items[0].Address);
        Assert.Equal("Alice", items[0].Name);
    }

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