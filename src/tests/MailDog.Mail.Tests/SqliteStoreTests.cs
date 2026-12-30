using MailDog.Contracts.Dto;
using MailDog.Mail.Storage;
using Microsoft.Data.Sqlite;

namespace MailDog.Mail.Tests;

[Collection("Sqlite")]
public sealed class SqliteStoreTests : IDisposable
{
    private readonly string _directory;
    private readonly string _databasePath;
    private readonly SqliteStore _store;

    public SqliteStoreTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "maildog-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _databasePath = Path.Combine(_directory, "test.db");
        _store = new SqliteStore(_databasePath);
    }

    [Fact]
    public void SettingsRoundTrip()
    {
        var settings = new AppSettingsDto
        {
            Theme = "dark",
            Material = "acrylic",
            BackgroundColor = "#26282B",
            BackgroundOpacity = 72,
            NotificationsEnabled = false,
            NotificationSoundEnabled = false,
            NotificationSound = "mail",
            NotificationShowSubject = false,
            NotificationShowPreview = true,
            NotificationMerge = false,
            NotificationInboxOnly = false,
            NotificationQuietEnabled = true,
            NotificationQuietStart = "23:30",
            NotificationQuietEnd = "7:05",
            SyncIntervalMinutes = 15,
            CacheDays = 30,
            MarkReadOnOpen = false,
            ShowRemoteImages = true,
            SaveSentCopy = false,
            RunAtStartup = true,
            SendDelaySeconds = 30,
            RenderMode = "plain",
            AppLockEnabled = true,
            AppLockHash = "hash-value",
            AppLockSalt = "salt-value",
            AppLockTimeoutMinutes = 30,
            AccountSignatures =
            [
                new AccountSignatureDto { AccountId = "account-1", Signature = "账户签名" }
            ],
            AccountIdentities =
            [
                new AccountIdentityDto
                {
                    Id = "identity-1",
                    AccountId = "account-1",
                    Address = "alias@example.com",
                    DisplayName = "别名显示",
                    Signature = "别名签名"
                }
            ],
            AccountNotificationSounds =
            [
                new AccountNotificationSoundDto { AccountId = "account-1", Sound = "reminder" },
                new AccountNotificationSoundDto { AccountId = "account-2", Sound = "none" }
            ],
            Templates =
            [
                new MailTemplateDto
                {
                    Id = "template-1",
                    Name = "客户跟进",
                    Subject = "关于 {{subject}}",
                    Body = "您好，{{account}}",
                    IsQuickReply = true
                }
            ]
        };

        _store.SaveSettings(settings);
        var loaded = _store.GetSettings();

        Assert.Equal("dark", loaded.Theme);
        Assert.Equal("acrylic", loaded.Material);
        Assert.Equal("#26282B", loaded.BackgroundColor);
        Assert.Equal(72, loaded.BackgroundOpacity);
        Assert.False(loaded.NotificationsEnabled);
        Assert.False(loaded.NotificationSoundEnabled);
        Assert.Equal("mail", loaded.NotificationSound);
        Assert.False(loaded.NotificationShowSubject);
        Assert.True(loaded.NotificationShowPreview);
        Assert.False(loaded.NotificationMerge);
        Assert.False(loaded.NotificationInboxOnly);
        Assert.True(loaded.NotificationQuietEnabled);
        Assert.Equal("23:30", loaded.NotificationQuietStart);
        // 读回时补零，避免界面上出现 "7:05" 这种不成对的写法。
        Assert.Equal("07:05", loaded.NotificationQuietEnd);
        Assert.Equal(15, loaded.SyncIntervalMinutes);
        Assert.Equal(30, loaded.CacheDays);
        Assert.False(loaded.MarkReadOnOpen);
        Assert.True(loaded.ShowRemoteImages);
        Assert.False(loaded.SaveSentCopy);
        Assert.True(loaded.RunAtStartup);
        Assert.Equal(30, loaded.SendDelaySeconds);
        Assert.Equal("plain", loaded.RenderMode);
        Assert.True(loaded.AppLockEnabled);
        Assert.Equal("hash-value", loaded.AppLockHash);
        Assert.Equal("salt-value", loaded.AppLockSalt);
        Assert.Equal(30, loaded.AppLockTimeoutMinutes);

        var signature = Assert.Single(loaded.AccountSignatures);
        Assert.Equal("account-1", signature.AccountId);
        Assert.Equal("账户签名", signature.Signature);

        var identity = Assert.Single(loaded.AccountIdentities);
        Assert.Equal("identity-1", identity.Id);
        Assert.Equal("alias@example.com", identity.Address);
        Assert.Equal("别名显示", identity.DisplayName);
        Assert.Equal("别名签名", identity.Signature);

        Assert.Collection(
            loaded.AccountNotificationSounds,
            sound =>
            {
                Assert.Equal("account-1", sound.AccountId);
                Assert.Equal("reminder", sound.Sound);
            },
            sound =>
            {
                Assert.Equal("account-2", sound.AccountId);
                Assert.Equal("none", sound.Sound);
            });

        var template = Assert.Single(loaded.Templates);
        Assert.Equal("template-1", template.Id);
        Assert.Equal("客户跟进", template.Name);
        Assert.Equal("关于 {{subject}}", template.Subject);
        Assert.True(template.IsQuickReply);
    }

    [Fact]
    public void MessagesPagingFlagsAndBody()
    {
        var account = CreateAccount();
        _store.UpsertAccount(account);

        _store.UpsertFolders(account.Id,
        [
            new FolderRecord(0, account.Id, "INBOX", "收件箱", FolderRole.Inbox, 7, 0, 0, 0)
        ]);

        var folder = Assert.Single(_store.GetFolders(account.Id));
        var now = DateTimeOffset.UtcNow;

        var records = Enumerable.Range(1, 60)
            .Select(index => new MessageRecord(
                0,
                account.Id,
                folder.Id,
                index,
                $"message-{index}",
                $"主题 {index}",
                "Alice",
                "alice@example.com",
                "me@example.com",
                string.Empty,
                now.AddMinutes(index),
                1024,
                MailFlags.None,
                index % 2 == 0,
                string.Empty,
                BodyStates.NotFetched))
            .ToArray();

        var result = _store.UpsertMessages(account.Id, folder.Id, records);
        Assert.Equal(60, result.Count);
        Assert.NotNull(result.Latest);

        var firstPage = _store.QueryMessages(folder.Id, null, null, 50);
        Assert.Equal(50, firstPage.Items.Length);
        Assert.True(firstPage.HasMore);

        var secondPage = _store.QueryMessages(folder.Id, firstPage.NextDate, firstPage.NextId, 50);
        Assert.Equal(10, secondPage.Items.Length);
        Assert.False(secondPage.HasMore);

        var message = firstPage.Items[0];
        _store.UpdateSeen(message.Id, true);
        _store.UpdateFlagged(message.Id, true);

        var updated = Assert.Single(_store.QueryMessages(folder.Id, null, null, 1).Items);
        Assert.True((updated.Flags & MailFlags.Seen) != 0);
        Assert.True((updated.Flags & MailFlags.Flagged) != 0);
        Assert.Equal(59, _store.GetFolders(account.Id)[0].UnreadCount);

        _store.SaveBody(
            message.Id,
            "<p>Hello</p>",
            "Hello world",
            truncated: false,
            [new AttachmentRecord("a.txt", "text/plain", 12, null, false)]);

        var body = _store.GetBody(message.Id);
        Assert.NotNull(body);
        Assert.Equal("<p>Hello</p>", body.Html);
        Assert.Equal("Hello world", body.PlainText);
        Assert.Single(body.Attachments);
        Assert.Equal("Hello world", _store.GetMessage(message.Id)!.Preview);
    }

    [Fact]
    public void UpdateFlagManyUpdatesAllMessagesAndUnreadCount()
    {
        var account = CreateAccount();
        _store.UpsertAccount(account);

        _store.UpsertFolders(account.Id,
        [
            new FolderRecord(0, account.Id, "INBOX", "收件箱", FolderRole.Inbox, 7, 0, 0, 0)
        ]);

        var folder = Assert.Single(_store.GetFolders(account.Id));
        var now = DateTimeOffset.UtcNow;

        _store.UpsertMessages(account.Id, folder.Id,
        [
            new MessageRecord(0, account.Id, folder.Id, 1, "m1", "一", "A", "a@example.com",
                string.Empty, string.Empty, now, 10, MailFlags.None, false, string.Empty, BodyStates.NotFetched),
            new MessageRecord(0, account.Id, folder.Id, 2, "m2", "二", "B", "b@example.com",
                string.Empty, string.Empty, now.AddMinutes(1), 10, MailFlags.None, false, string.Empty, BodyStates.NotFetched),
            new MessageRecord(0, account.Id, folder.Id, 3, "m3", "三", "C", "c@example.com",
                string.Empty, string.Empty, now.AddMinutes(2), 10, MailFlags.None, false, string.Empty, BodyStates.NotFetched)
        ]);

        var ids = _store.QueryMessages(folder.Id, null, null, 10).Items.Select(item => item.Id).ToArray();
        Assert.Equal(3, ids.Length);
        Assert.Equal(3, _store.GetFolders(account.Id)[0].UnreadCount);

        _store.UpdateFlagMany(ids, MailFlags.Seen, true);

        var afterRead = _store.QueryMessages(folder.Id, null, null, 10).Items;
        Assert.All(afterRead, item => Assert.True((item.Flags & MailFlags.Seen) != 0));
        Assert.Equal(0, _store.GetFolders(account.Id)[0].UnreadCount);

        _store.UpdateFlagMany(ids, MailFlags.Flagged, true);
        Assert.All(
            _store.QueryMessages(folder.Id, null, null, 10).Items,
            item => Assert.True((item.Flags & MailFlags.Flagged) != 0));

        _store.UpdateFlagMany(ids, MailFlags.Seen, false);
        Assert.Equal(3, _store.GetFolders(account.Id)[0].UnreadCount);
    }

    [Fact]
    public void MarkScopeSeenCoversAllUnreadAndRespectsScopeAndAccountFilter()
    {
        var first = CreateAccount();
        var second = new AccountRecord(
            "account-2", MailProvider.QQ, "other@qq.com", "另一个", "password", null,
            DateTimeOffset.UtcNow, null, AccountStatus.Ok, null);
        _store.UpsertAccount(first);
        _store.UpsertAccount(second);
        _store.UpsertFolders(first.Id,
        [
            new FolderRecord(0, first.Id, "INBOX", "收件箱", FolderRole.Inbox, 7, 0, 0, 0)
        ]);
        _store.UpsertFolders(second.Id,
        [
            new FolderRecord(0, second.Id, "INBOX", "收件箱", FolderRole.Inbox, 7, 0, 0, 0)
        ]);
        var firstFolder = Assert.Single(_store.GetFolders(first.Id));
        var secondFolder = Assert.Single(_store.GetFolders(second.Id));
        var now = DateTimeOffset.UtcNow;
        _store.UpsertMessages(first.Id, firstFolder.Id, Enumerable.Range(1, 60)
            .Select(index => new MessageRecord(0, first.Id, firstFolder.Id, index, $"m{index}", $"主题 {index}",
                "A", "a@example.com", "me@qq.com", string.Empty, now.AddMinutes(index), 10, MailFlags.None,
                false, string.Empty, BodyStates.NotFetched))
            .ToArray());
        _store.UpsertMessages(second.Id, secondFolder.Id,
        [
            new MessageRecord(0, second.Id, secondFolder.Id, 1, "other", "另一账户", "B", "b@example.com",
                "other@qq.com", string.Empty, now.AddMinutes(70), 10, MailFlags.None, false,
                string.Empty, BodyStates.NotFetched)
        ]);

        var firstIds = _store.QueryMessages(firstFolder.Id, null, null, 100).Items.Select(item => item.Id).ToArray();
        Assert.Equal(60, _store.MarkScopeSeen(firstFolder.Id, null).Count);
        Assert.Equal(0, _store.GetFolders(first.Id)[0].UnreadCount);
        Assert.Equal(1, _store.GetFolders(second.Id)[0].UnreadCount);

        // 分页之外的旧邮件也必须被标为已读。
        _store.UpdateSeen(firstIds[^1], false);
        var again = _store.MarkScopeSeen(firstFolder.Id, null);
        Assert.Equal(firstIds[^1], Assert.Single(again).Id);
        Assert.Equal(0, _store.GetFolders(first.Id)[0].UnreadCount);

        _store.UpdateSeen(firstIds[0], false);
        _store.UpdateSeen(firstIds[1], false);
        var roleScoped = _store.MarkScopeSeen(null, FolderRole.Inbox, [first.Id]);
        Assert.Equal(2, roleScoped.Count);
        Assert.Equal(0, _store.GetFolders(first.Id)[0].UnreadCount);
        Assert.Equal(1, _store.GetFolders(second.Id)[0].UnreadCount);

        Assert.Throws<ArgumentException>(() => _store.MarkScopeSeen(null, null));
        Assert.Throws<ArgumentException>(() => _store.MarkScopeSeen(firstFolder.Id, FolderRole.Inbox));
    }

    [Fact]
    public void UpsertMessagesDropsLegacyInvalidUidRows()
    {
        var account = CreateAccount();
        _store.UpsertAccount(account);

        _store.UpsertFolders(account.Id,
        [
            new FolderRecord(0, account.Id, "INBOX", "收件箱", FolderRole.Inbox, 7, 0, 0, 0)
        ]);

        var folder = Assert.Single(_store.GetFolders(account.Id));
        var now = DateTimeOffset.UtcNow;

        _store.UpsertMessages(account.Id, folder.Id,
        [
            new MessageRecord(0, account.Id, folder.Id, 0, null, "旧数据", string.Empty, string.Empty,
                string.Empty, string.Empty, now, 10, MailFlags.None, false, string.Empty, BodyStates.NotFetched)
        ]);

        Assert.Single(_store.QueryMessages(folder.Id, null, null, 10).Items);

        _store.UpsertMessages(account.Id, folder.Id,
        [
            new MessageRecord(0, account.Id, folder.Id, 42, null, "新数据", string.Empty, string.Empty,
                string.Empty, string.Empty, now, 10, MailFlags.None, false, string.Empty, BodyStates.NotFetched)
        ]);

        var message = Assert.Single(_store.QueryMessages(folder.Id, null, null, 10).Items);
        Assert.Equal("新数据", message.Subject);
    }

    [Fact]
    public void SecretStoreRoundTrips()
    {
        var secrets = new SecretStore(_store);
        secrets.Save("test:secret", "imap_password", "auth-code");

        var value = secrets.TryLoad("test:secret", out var kind);
        Assert.Equal("auth-code", value);
        Assert.Equal("imap_password", kind);

        secrets.Delete("test:secret");
        Assert.Null(secrets.TryLoad("test:secret", out _));
    }

    [Fact]
    public void FolderUpsertKeepsUidValidity()
    {
        var account = CreateAccount();
        _store.UpsertAccount(account);

        _store.UpsertFolders(account.Id,
        [
            new FolderRecord(0, account.Id, "INBOX", "收件箱", FolderRole.Inbox, 9, 40, 3, 10)
        ]);

        _store.UpsertFolders(account.Id,
        [
            new FolderRecord(0, account.Id, "INBOX", "Inbox", FolderRole.Inbox, 11, 0, 5, 20)
        ]);

        var folder = Assert.Single(_store.GetFolders(account.Id));
        Assert.Equal(9, folder.UidValidity);
        Assert.Equal(5, folder.UnreadCount);
        Assert.Equal(20, folder.TotalCount);
        Assert.Equal("Inbox", folder.DisplayName);
    }

    [Fact]
    public void MoveMessageBetweenFoldersUpdatesCountsAndDropsPendingFlags()
    {
        var account = CreateAccount();
        _store.UpsertAccount(account);
        _store.UpsertFolders(account.Id,
        [
            new FolderRecord(0, account.Id, "INBOX", "收件箱", FolderRole.Inbox, 0, 0, 0, 0),
            new FolderRecord(0, account.Id, "Archive", "归档", FolderRole.Archive, 0, 0, 0, 0)
        ]);

        var inbox = _store.GetFolders(account.Id).Single(folder => folder.Role == FolderRole.Inbox);
        var archive = _store.GetFolders(account.Id).Single(folder => folder.Role == FolderRole.Archive);
        var now = DateTimeOffset.UtcNow;
        _store.UpsertMessages(account.Id, inbox.Id,
        [
            new MessageRecord(0, account.Id, inbox.Id, 11, "m1", "邮件一", "Alice", "alice@example.com",
                "me@example.com", string.Empty, now, 10, MailFlags.None, false, string.Empty, BodyStates.NotFetched),
            new MessageRecord(0, account.Id, inbox.Id, 12, "m2", "邮件二", "Bob", "bob@example.com",
                "me@example.com", string.Empty, now.AddMinutes(1), 10, MailFlags.None, false, string.Empty, BodyStates.NotFetched)
        ]);

        var messages = _store.QueryMessages(inbox.Id, null, null, 10).Items;

        var moved = Assert.Single(messages, message => message.Subject == "邮件一");
        _store.QueuePendingFlag(moved.Id, "Seen", true, now);
        _store.MoveMessageToFolder(moved.Id, archive.Id);

        var stored = Assert.IsType<MessageRecord>(_store.GetMessage(moved.Id));
        Assert.Equal(archive.Id, stored.FolderId);
        Assert.Equal(-stored.Id, stored.Uid);
        Assert.Empty(_store.GetDuePendingFlags(now.AddMinutes(1), 10));

        var source = Assert.Single(_store.GetFolders(account.Id), folder => folder.Id == inbox.Id);
        var target = Assert.Single(_store.GetFolders(account.Id), folder => folder.Id == archive.Id);
        Assert.Equal(1, source.TotalCount);
        Assert.Equal(1, target.TotalCount);
        Assert.Single(_store.QueryMessages(archive.Id, null, null, 10).Items);
    }

    [Fact]
    public void DeleteMessageRemovesRowAndPendingFlag()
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
            new MessageRecord(0, account.Id, folder.Id, 21, "m3", "待删除", "Alice", "alice@example.com",
                "me@example.com", string.Empty, now, 10, MailFlags.None, false, string.Empty, BodyStates.NotFetched)
        ]);

        var message = Assert.Single(_store.QueryMessages(folder.Id, null, null, 10).Items);

        _store.QueuePendingFlag(message.Id, "Flagged", true, now);
        _store.DeleteMessage(message.Id);

        Assert.Null(_store.GetMessage(message.Id));
        Assert.Empty(_store.QueryMessages(folder.Id, null, null, 10).Items);
        Assert.Empty(_store.GetDuePendingFlags(now.AddMinutes(1), 10));
        Assert.Equal(0, Assert.Single(_store.GetFolders(account.Id)).TotalCount);
    }

    [Fact]
    public void RenameAndDeleteFolderUpdateLocalState()
    {
        var account = CreateAccount();
        _store.UpsertAccount(account);
        _store.UpsertFolders(account.Id,
        [
            new FolderRecord(0, account.Id, "Projects", "Projects", FolderRole.Other, 0, 0, 0, 0),
            new FolderRecord(0, account.Id, "INBOX", "收件箱", FolderRole.Inbox, 0, 0, 0, 0)
        ]);

        var projects = _store.GetFolders(account.Id).Single(folder => folder.Role == FolderRole.Other);
        _store.RenameFolder(projects.Id, "Work", "Work");

        var renamed = Assert.IsType<FolderRecord>(_store.GetFolder(projects.Id));
        Assert.Equal("Work", renamed.FullName);
        Assert.Equal("Work", renamed.DisplayName);

        var now = DateTimeOffset.UtcNow;
        _store.UpsertMessages(account.Id, projects.Id,
        [
            new MessageRecord(0, account.Id, projects.Id, 31, "m4", "归档邮件", "Alice", "alice@example.com",
                "me@example.com", string.Empty, now, 10, MailFlags.None, false, string.Empty, BodyStates.NotFetched)
        ]);

        var message = Assert.Single(_store.QueryMessages(projects.Id, null, null, 10).Items);
        _store.QueuePendingFlag(message.Id, "Seen", true, now);
        _store.DeleteFolder(projects.Id);

        Assert.Null(_store.GetFolder(projects.Id));
        Assert.DoesNotContain(_store.GetFolders(account.Id), folder => folder.Id == projects.Id);
        Assert.Single(_store.GetFolders(account.Id));
        Assert.Null(_store.GetMessage(message.Id));
    }

    [Fact]
    public void OutboxRoundTripAttemptAndRecovery()
    {
        var account = CreateAccount();
        _store.UpsertAccount(account);

        var now = DateTimeOffset.UtcNow;
        var record = new OutboxRecord(
            0,
            account.Id,
            "to@example.com",
            "cc@example.com",
            string.Empty,
            "主题",
            "正文",
            "<original@example.com>",
            "<outbox@example.com>",
            OutboxStatuses.Pending,
            0,
            now,
            null,
            now,
            null,
            [],
            IsMarkdown: true,
            BodyHtml: "<p>富文本</p>",
            FromAddress: "alias@example.com",
            FromName: "别名显示");

        var id = _store.InsertOutbox(record,
        [
            new OutboxAttachmentRecord(0, "a.txt", "C:\\tmp\\a.txt", "text/plain", 10)
        ]);

        var loaded = Assert.IsType<OutboxRecord>(_store.GetOutbox(id));
        Assert.Equal("to@example.com", loaded.ToAddresses);
        Assert.Equal("<outbox@example.com>", loaded.MessageId);
        Assert.True(loaded.IsMarkdown);
        Assert.Equal("<p>富文本</p>", loaded.BodyHtml);
        Assert.Equal("alias@example.com", loaded.FromAddress);
        Assert.Equal("别名显示", loaded.FromName);
        Assert.Single(loaded.Attachments);

        var due = _store.GetDueOutbox(now.AddSeconds(1), 5);
        Assert.Single(due);

        Assert.Equal(1, _store.BeginOutboxAttempt(id, now.AddMinutes(1)));
        Assert.Equal(OutboxStatuses.Sending, _store.GetOutbox(id)!.Status);

        Assert.Equal(1, _store.RecoverInterruptedOutbox());
        Assert.Equal(OutboxStatuses.Pending, _store.GetOutbox(id)!.Status);

        _store.CompleteOutbox(id, now.AddMinutes(2));
        Assert.Equal(OutboxStatuses.Sent, _store.GetOutbox(id)!.Status);
        Assert.NotNull(_store.GetOutbox(id)!.SentUtc);

        Assert.Empty(_store.GetDueOutbox(now.AddMinutes(10), 5));
    }

    [Fact]
    public void ActiveOutboxListsOnlyUnsentAndDeleteRemovesRecord()
    {
        var account = CreateAccount();
        _store.UpsertAccount(account);
        var now = DateTimeOffset.UtcNow;

        OutboxRecord Create(string subject, string status) => new(
            0,
            account.Id,
            "to@example.com",
            string.Empty,
            string.Empty,
            subject,
            "正文",
            null,
            $"<{subject}@example.com>",
            status,
            0,
            now,
            null,
            now,
            null,
            []);

        var pending = _store.InsertOutbox(Create("待发送", OutboxStatuses.Pending), []);
        var failed = _store.InsertOutbox(Create("失败", OutboxStatuses.Failed), []);
        var sent = _store.InsertOutbox(Create("已发送", OutboxStatuses.Sent), []);

        var active = _store.GetActiveOutbox();
        Assert.Equal(2, active.Count);
        Assert.DoesNotContain(active, record => record.Id == sent);

        Assert.True(_store.DeleteOutbox(failed));
        Assert.Null(_store.GetOutbox(failed));
        Assert.Single(_store.GetActiveOutbox());
        Assert.Equal(pending, _store.GetActiveOutbox()[0].Id);
    }

    [Fact]
    public void SearchMessageIdsFindsCachedBodyWithinFolderScope()
    {
        var account = CreateAccount();
        _store.UpsertAccount(account);
        _store.UpsertFolders(account.Id,
        [
            new FolderRecord(0, account.Id, "INBOX", "收件箱", FolderRole.Inbox, 0, 0, 0, 0),
            new FolderRecord(0, account.Id, "ARCHIVE", "归档", FolderRole.Archive, 0, 0, 0, 0)
        ]);

        var folders = _store.GetFolders(account.Id);
        var inbox = Assert.Single(folders, folder => folder.Role == FolderRole.Inbox);
        var archive = Assert.Single(folders, folder => folder.Role == FolderRole.Archive);
        var now = DateTimeOffset.UtcNow;

        _store.UpsertMessages(account.Id, inbox.Id,
        [
            new MessageRecord(0, account.Id, inbox.Id, 1, "m1", "项目进度", "Alice", "alice@example.com",
                "me@example.com", string.Empty, now, 1, MailFlags.None, false, string.Empty, BodyStates.NotFetched)
        ]);
        _store.UpsertMessages(account.Id, archive.Id,
        [
            new MessageRecord(0, account.Id, archive.Id, 2, "m2", "旧项目", "Alice", "alice@example.com",
                "me@example.com", string.Empty, now.AddDays(-1), 1, MailFlags.None, false, string.Empty, BodyStates.NotFetched)
        ]);

        var inboxMessage = Assert.Single(_store.QueryMessages(inbox.Id, null, null, 10).Items);
        var archiveMessage = Assert.Single(_store.QueryMessages(archive.Id, null, null, 10).Items);
        _store.SaveBody(inboxMessage.Id, null, "会议纪要与项目进度安排", false, []);
        _store.SaveBody(archiveMessage.Id, null, "无关内容", false, []);

        Assert.Equal([inboxMessage.Id], _store.SearchMessageIds("会议", inbox.Id, null));
        Assert.Equal([inboxMessage.Id], _store.SearchMessageIds("项目进度", inbox.Id, null));
        Assert.Empty(_store.SearchMessageIds("会议", archive.Id, null));
    }

    [Fact]
    public void BackupAndRestoreRoundTrip()
    {
        var directory = Path.Combine(Path.GetTempPath(), "maildog-backup-tests", Guid.NewGuid().ToString("N"));
        var databasePath = Path.Combine(directory, "maildog.db");
        var archivePath = Path.Combine(directory, "backup.zip");
        Directory.CreateDirectory(directory);

        try
        {
            var store = new SqliteStore(databasePath);
            var account = CreateAccount();
            store.UpsertAccount(account);
            var backup = new LocalBackupService(store, databasePath);

            var result = backup.CreateBackup(archivePath);
            Assert.True(result.Size > 0);
            Assert.True(File.Exists(archivePath));

            var restore = backup.StageRestore(archivePath);
            Assert.True(restore.Staged);
            Assert.True(restore.RestartRequired);

            store.Dispose();
            LocalBackupService.ApplyPendingRestore(databasePath);

            using var reopened = new SqliteStore(databasePath);
            Assert.Single(reopened.GetAccounts());
        }
        finally
        {
            try
            {
                Directory.Delete(directory, true);
            }
            catch
            {
            }
        }
    }

    [Fact]
    public void EncryptedBackupRequiresPasswordAndRestores()
    {
        var directory = Path.Combine(Path.GetTempPath(), "maildog-backup-tests", Guid.NewGuid().ToString("N"));
        var databasePath = Path.Combine(directory, "maildog.db");
        var archivePath = Path.Combine(directory, "backup.mdog");
        Directory.CreateDirectory(directory);

        try
        {
            var store = new SqliteStore(databasePath);
            store.UpsertAccount(CreateAccount());
            var backup = new LocalBackupService(store, databasePath);

            var result = backup.CreateBackup(archivePath, "correct horse battery staple");
            Assert.True(result.Encrypted);
            Assert.True(File.Exists(archivePath));
            Assert.True(result.Size > 0);

            var header = File.ReadAllBytes(archivePath).AsSpan(0, 8);
            Assert.Equal("MDLOBK1\0"u8.ToArray(), header.ToArray());

            var missing = Assert.Throws<InvalidOperationException>(() => backup.StageRestore(archivePath));
            Assert.Contains("加密备份", missing.Message);

            var wrong = Assert.Throws<InvalidOperationException>(
                () => backup.StageRestore(archivePath, "wrong-password"));
            Assert.Contains("密码不正确", wrong.Message);
            Assert.False(File.Exists(Path.Combine(directory, "maildog.restore.db")));

            var restore = backup.StageRestore(archivePath, "correct horse battery staple");
            Assert.True(restore.Staged);
            Assert.True(restore.RestartRequired);

            store.Dispose();
            LocalBackupService.ApplyPendingRestore(databasePath);

            using var reopened = new SqliteStore(databasePath);
            Assert.Single(reopened.GetAccounts());
        }
        finally
        {
            try
            {
                Directory.Delete(directory, true);
            }
            catch
            {
            }
        }
    }

    [Fact]
    public void TagsRoundTripAndCascadeWithMessages()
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
            new MessageRecord(0, account.Id, folder.Id, 51, "m1", "客户报价", "Alice", "alice@example.com",
                "me@example.com", string.Empty, now, 10, MailFlags.None, false, string.Empty, BodyStates.NotFetched),
            new MessageRecord(0, account.Id, folder.Id, 52, "m2", "项目排期", "Bob", "bob@example.com",
                "me@example.com", string.Empty, now.AddMinutes(1), 10, MailFlags.None, false, string.Empty, BodyStates.NotFetched)
        ]);

        var messages = _store.QueryMessages(folder.Id, null, null, 10).Items;

        var client = _store.SaveTag(new TagDto { Name = " 客户 ", Color = "#AABBCC" });
        var project = _store.SaveTag(new TagDto { Name = "项目", Color = "not-a-color" });
        Assert.Equal("客户", client.Name);
        Assert.Equal("#AABBCC", client.Color);
        Assert.Equal("#0F7B0F", project.Color);

        var renamed = _store.SaveTag(new TagDto { Id = client.Id, Name = "重点客户", Color = "#123456" });
        Assert.Equal(client.Id, renamed.Id);
        Assert.Equal("重点客户", renamed.Name);

        Assert.Equal(2, _store.GetTags().Count);
        Assert.Throws<KeyNotFoundException>(() => _store.SaveTag(new TagDto { Id = 999, Name = "不存在" }));
        var duplicate = Assert.Throws<InvalidOperationException>(
            () => _store.SaveTag(new TagDto { Name = "重点客户" }));
        Assert.Contains("已存在", duplicate.Message);

        var affected = _store.SetMessageTags([messages[0].Id, messages[1].Id], [client.Id], add: true);
        Assert.Equal(2, affected);
        Assert.Equal(0, _store.SetMessageTags([messages[0].Id], [client.Id], add: true));

        var assignments = _store.GetMessageTags([messages[0].Id, messages[1].Id]);
        Assert.Equal(2, assignments.Count);
        Assert.All(assignments, assignment => Assert.Equal([client.Id], assignment.TagIds));

        Assert.Empty(_store.GetMessageTags([]));
        Assert.Equal(1, _store.SetMessageTags([messages[0].Id], [client.Id], add: false));
        Assert.Single(_store.GetMessageTags([messages[0].Id, messages[1].Id]));

        _store.DeleteTag(client.Id);
        Assert.Single(_store.GetTags());
        Assert.Empty(_store.GetMessageTags([messages[0].Id, messages[1].Id]));

        _store.SetMessageTags([messages[0].Id], [project.Id], add: true);
        _store.DeleteMessage(messages[0].Id);
        Assert.Empty(_store.GetMessageTags([messages[0].Id]));
    }

    [Fact]
    public void AccountServerRoundTrip()
    {
        var account = CreateAccount();
        _store.UpsertAccount(account);

        _store.UpsertAccountServer(new AccountServerRecord(
            account.Id,
            "imap.example.com",
            143,
            true,
            "smtp.example.com",
            587,
            true));

        var server = Assert.IsType<AccountServerRecord>(_store.GetAccountServer(account.Id));
        Assert.Equal("imap.example.com", server.ImapHost);
        Assert.Equal(143, server.ImapPort);
        Assert.True(server.ImapStartTls);
        Assert.Equal("smtp.example.com", server.SmtpHost);
        Assert.Equal(587, server.SmtpPort);
        Assert.True(server.SmtpStartTls);
    }

    [Fact]
    public void PruneMessagesKeepsFlaggedAndRecentMail()
    {
        var account = CreateAccount();
        _store.UpsertAccount(account);
        _store.UpsertFolders(account.Id,
        [
            new FolderRecord(0, account.Id, "INBOX", "收件箱", FolderRole.Inbox, 0, 0, 0, 0)
        ]);

        var folder = Assert.Single(_store.GetFolders(account.Id));
        var now = DateTimeOffset.UtcNow;
        var old = now.AddDays(-120);

        _store.UpsertMessages(account.Id, folder.Id,
        [
            new MessageRecord(0, account.Id, folder.Id, 1, "old", "旧邮件", "A", "a@example.com",
                "me@example.com", string.Empty, old, 1, MailFlags.None, false, string.Empty, BodyStates.NotFetched),
            new MessageRecord(0, account.Id, folder.Id, 2, "flagged", "已加旗标", "A", "a@example.com",
                "me@example.com", string.Empty, old, 1, MailFlags.Flagged, false, string.Empty, BodyStates.NotFetched),
            new MessageRecord(0, account.Id, folder.Id, 3, "new", "新邮件", "A", "a@example.com",
                "me@example.com", string.Empty, now, 1, MailFlags.None, false, string.Empty, BodyStates.NotFetched)
        ]);

        Assert.Equal(1, _store.PruneMessages(90));

        var remaining = _store.QueryMessages(folder.Id, null, null, 10).Items;
        Assert.Equal(2, remaining.Length);
        Assert.DoesNotContain(remaining, message => message.Subject == "旧邮件");
        Assert.Contains(remaining, message => message.Subject == "已加旗标");
        Assert.Contains(remaining, message => message.Subject == "新邮件");
    }

    [Fact]
    public void PendingFlagsSupersedeAndRetry()
    {
        var now = DateTimeOffset.UtcNow;

        _store.QueuePendingFlag(42, "Seen", true, now);
        _store.QueuePendingFlag(42, "Seen", false, now);

        var first = Assert.Single(_store.GetDuePendingFlags(now.AddSeconds(1), 10));
        Assert.Equal("Seen", first.Flag);
        Assert.False(first.Value);
        Assert.Equal(0, first.Attempts);

        _store.FailPendingFlag(first.Id, now.AddMinutes(5), "网络错误");

        Assert.Empty(_store.GetDuePendingFlags(now.AddMinutes(1), 10));

        var retry = Assert.Single(_store.GetDuePendingFlags(now.AddMinutes(6), 10));
        Assert.Equal(1, retry.Attempts);
        Assert.Equal("网络错误", retry.LastError);

        _store.CompletePendingFlag(retry.Id);
        Assert.Empty(_store.GetDuePendingFlags(now.AddMinutes(10), 10));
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

    [Fact]
    public void RulesRoundTripAndHits()
    {
        var fromRule = new RuleDto
        {
            Field = " from ",
            Pattern = "  noreply@  ",
            AccountId = "account-a",
            MarkRead = true,
            Mute = true,
            Enabled = true
        };

        var firstId = _store.SaveRule(fromRule);
        var anyRule = new RuleDto { Field = "any", Pattern = "账单", Flag = true, MoveToJunk = true, TargetFolderId = 42 };
        var secondId = _store.SaveRule(anyRule);

        var rules = _store.GetRules();

        Assert.Equal(2, rules.Count);
        var first = Assert.Single(rules, rule => rule.Id == firstId);
        Assert.Equal("from", first.Field);
        Assert.Equal("noreply@", first.Pattern);
        Assert.Equal("account-a", first.AccountId);
        Assert.True(first.MarkRead);
        Assert.True(first.Mute);
        Assert.False(first.Flag);
        Assert.Equal(0, first.Hits);

        var second = Assert.Single(rules, rule => rule.Id == secondId);
        Assert.Null(second.AccountId);
        Assert.True(second.Flag);
        Assert.True(second.MoveToJunk);
        Assert.Equal(42, second.TargetFolderId);

        _store.IncrementRuleHits([firstId, firstId, secondId]);
        var afterHits = _store.GetRules();
        Assert.Equal(2, Assert.Single(afterHits, rule => rule.Id == firstId).Hits);
        Assert.Equal(1, Assert.Single(afterHits, rule => rule.Id == secondId).Hits);

        var disabled = new RuleDto
        {
            Id = firstId,
            Field = first.Field,
            Pattern = first.Pattern,
            AccountId = first.AccountId,
            MarkRead = first.MarkRead,
            Mute = first.Mute,
            Enabled = false
        };

        Assert.Equal(firstId, _store.SaveRule(disabled));
        Assert.False(Assert.Single(_store.GetRules(), rule => rule.Id == firstId).Enabled);

        Assert.True(_store.DeleteRule(secondId));
        Assert.False(_store.DeleteRule(secondId));
        Assert.Single(_store.GetRules());
    }

    [Fact]
    public void SearchIndexBackfillAndCompactAreSafeToRun()
    {
        var account = CreateAccount();
        _store.UpsertAccount(account);
        _store.UpsertFolders(account.Id,
        [
            new FolderRecord(0, account.Id, "INBOX", "收件箱", FolderRole.Inbox, 7, 0, 0, 0)
        ]);
        var folder = Assert.Single(_store.GetFolders(account.Id));
        var now = DateTimeOffset.UtcNow;

        _store.UpsertMessages(account.Id, folder.Id,
        [
            new MessageRecord(0, account.Id, folder.Id, 82, "backfill", "索引测试", "Bob", "bob@example.com",
                "me@example.com", string.Empty, now, 10, MailFlags.None, false, string.Empty, BodyStates.NotFetched)
        ]);

        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_databasePath}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM message_fts;";
            command.ExecuteNonQuery();
        }

        Assert.Equal(1, _store.BackfillSearchIndex());
        _store.Compact();

        Assert.True(File.Exists(_databasePath));
    }

    [Fact]
    public void FindRuleMatchesOnlyReturnsMatchingMessagesInAccount()
    {
        var account = CreateAccount();
        _store.UpsertAccount(account);
        _store.UpsertFolders(account.Id,
        [
            new FolderRecord(0, account.Id, "INBOX", "收件箱", FolderRole.Inbox, 7, 0, 0, 0)
        ]);
        var folder = Assert.Single(_store.GetFolders(account.Id));
        var now = DateTimeOffset.UtcNow;

        _store.UpsertMessages(account.Id, folder.Id,
        [
            new MessageRecord(0, account.Id, folder.Id, 83, "r1", "月度账单", "Bank", "bank@example.com",
                "me@example.com", string.Empty, now, 10, MailFlags.None, false, string.Empty, BodyStates.NotFetched),
            new MessageRecord(0, account.Id, folder.Id, 84, "r2", "周末活动", "Club", "club@example.com",
                "me@example.com", string.Empty, now, 10, MailFlags.None, false, string.Empty, BodyStates.NotFetched)
        ]);

        var matches = _store.FindRuleMatches(new RuleDto
        {
            AccountId = account.Id,
            Field = "subject",
            Pattern = "账单"
        });

        Assert.Single(matches);
        Assert.Equal("月度账单", matches[0].Subject);
    }

    [Fact]
    public void RoleAndSearchQueriesCanFilterByAccountIds()
    {
        var first = CreateAccount();
        var second = CreateAccount() with { Id = "account-2", Email = "other@qq.com", DisplayName = "另一个" };
        _store.UpsertAccount(first);
        _store.UpsertAccount(second);
        _store.UpsertFolders(first.Id,
        [
            new FolderRecord(0, first.Id, "INBOX", "收件箱", FolderRole.Inbox, 7, 0, 0, 0)
        ]);
        _store.UpsertFolders(second.Id,
        [
            new FolderRecord(0, second.Id, "INBOX", "收件箱", FolderRole.Inbox, 7, 0, 0, 0)
        ]);
        var firstFolder = Assert.Single(_store.GetFolders(first.Id));
        var secondFolder = Assert.Single(_store.GetFolders(second.Id));
        var now = DateTimeOffset.UtcNow;

        _store.UpsertMessages(first.Id, firstFolder.Id,
        [
            new MessageRecord(0, first.Id, firstFolder.Id, 1, "a1", "账单 一号", "Alice", "alice@example.com",
                "me@example.com", string.Empty, now, 10, MailFlags.None, false, string.Empty, BodyStates.NotFetched)
        ]);
        _store.UpsertMessages(second.Id, secondFolder.Id,
        [
            new MessageRecord(0, second.Id, secondFolder.Id, 1, "b1", "账单 二号", "Bob", "bob@example.com",
                "me@example.com", string.Empty, now.AddMinutes(1), 10, MailFlags.None, false, string.Empty, BodyStates.NotFetched)
        ]);

        var rolePage = _store.QueryMessagesByRole(FolderRole.Inbox, null, null, 10, [second.Id]);
        Assert.Equal("账单 二号", Assert.Single(rolePage.Items).Subject);
        Assert.Empty(_store.QueryMessagesByRole(FolderRole.Inbox, null, null, 10, []).Items);
        Assert.Equal(2, _store.QueryMessagesByRole(FolderRole.Inbox, null, null, 10).Items.Length);

        var searchItems = _store.SearchMessageSummaries("账单", null, null, 10, [first.Id]);
        Assert.Equal("账单 一号", Assert.Single(searchItems).Subject);
        Assert.Empty(_store.SearchMessageSummaries("账单", null, null, 10, []));
        Assert.Equal(2, _store.SearchMessageSummaries("账单", null, null, 10).Count);

        var folderItems = _store.SearchMessageSummaries("账单", null, null, 10, null, [secondFolder.Id]);
        Assert.Equal("账单 二号", Assert.Single(folderItems).Subject);
        Assert.Empty(_store.SearchMessageSummaries("账单", null, null, 10, null, []));
    }

    [Fact]
    public void SnoozeHidesMessageThenWakesUnread()
    {
        var account = CreateAccount();
        _store.UpsertAccount(account);
        _store.UpsertFolders(account.Id,
        [
            new FolderRecord(0, account.Id, "INBOX", "收件箱", FolderRole.Inbox, 7, 0, 0, 0)
        ]);
        var folder = Assert.Single(_store.GetFolders(account.Id));
        var now = DateTimeOffset.UtcNow;

        _store.UpsertMessages(account.Id, folder.Id,
        [
            new MessageRecord(0, account.Id, folder.Id, 81, "m1", "稍后提醒", "Alice", "alice@example.com",
                "me@example.com", string.Empty, now, 10, MailFlags.None, false, string.Empty, BodyStates.NotFetched)
        ]);

        var message = Assert.Single(_store.QueryMessages(folder.Id, null, null, 10).Items);
        Assert.Equal(1, _store.GetFolders(account.Id)[0].UnreadCount);

        _store.SnoozeMessage(message.Id, now.AddMinutes(10));

        Assert.Empty(_store.QueryMessages(folder.Id, null, null, 10).Items);
        Assert.Empty(_store.SearchMessageSummaries("稍后", null, null, 10));
        Assert.Equal(0, _store.GetFolders(account.Id)[0].UnreadCount);
        Assert.True(_store.GetMessage(message.Id)!.Flags.HasFlag(MailFlags.Seen));

        // 服务端同步把 Seen 覆盖回未读时，稍后提醒仍然不回到列表、也不计入未读数。
        _store.UpsertMessages(account.Id, folder.Id,
        [
            new MessageRecord(0, account.Id, folder.Id, 81, "m1", "稍后提醒", "Alice", "alice@example.com",
                "me@example.com", string.Empty, now, 10, MailFlags.None, false, string.Empty, BodyStates.NotFetched)
        ]);
        Assert.Empty(_store.QueryMessages(folder.Id, null, null, 10).Items);
        Assert.Equal(0, _store.GetFolders(account.Id)[0].UnreadCount);

        Assert.Empty(_store.WakeDueSnoozes(now.AddMinutes(9)));

        var due = Assert.Single(_store.WakeDueSnoozes(now.AddMinutes(11)));
        Assert.Equal(message.Id, due.MessageId);
        Assert.Equal(account.Id, due.AccountId);
        Assert.Equal(folder.Id, due.FolderId);
        Assert.False(_store.GetMessage(message.Id)!.Flags.HasFlag(MailFlags.Seen));
        Assert.Single(_store.QueryMessages(folder.Id, null, null, 10).Items);
        Assert.Equal(1, _store.GetFolders(account.Id)[0].UnreadCount);
    }

    [Fact]
    public void UpgradeFromV14CreatesRestorableBackup()
    {
        var directory = Path.Combine(Path.GetTempPath(), "maildog-backup", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var database = Path.Combine(directory, "maildog.db");

        try
        {
            using (var initial = new SqliteStore(database))
            {
                Assert.Equal(19, GetUserVersion(database));
            }

            // 造一个 v14 库：去掉 v15 新列并把 user_version 退回 14。
            using (var connection = new SqliteConnection($"Data Source={database};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    ALTER TABLE rules DROP COLUMN target_folder_id;
                    PRAGMA user_version = 14;
                    """;
                command.ExecuteNonQuery();
            }

            using var upgraded = new SqliteStore(database);
            Assert.NotNull(upgraded.LastMigrationBackupPath);
            var backup = upgraded.LastMigrationBackupPath!;
            Assert.True(File.Exists(backup));
            Assert.Contains("pre-v14", Path.GetFileName(backup), StringComparison.Ordinal);
            Assert.Equal(19, GetUserVersion(database));
            Assert.Equal(14, GetUserVersion(backup));
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch
            {
                // 临时目录清理失败不影响测试结论。
            }
        }
    }

    private static int GetUserVersion(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    public void Dispose()
    {
        _store.Dispose();

        foreach (var file in Directory.EnumerateFiles(_directory))
        {
            try
            {
                File.Delete(file);
            }
            catch
            {
                // 测试清理失败忽略。
            }
        }

        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch
        {
            // 测试清理失败忽略。
        }
    }
}
