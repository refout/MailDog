using MailDog.Contracts.Dto;
using MailDog.Contracts.Ipc;
using MailDog.Contracts.Messages;
using MailDog.Contracts.Platform;
using MailDog.Contracts.Serialization;
using MailDog.Engine.Ipc;
using MailDog.Mail.Accounts;
using MailDog.Mail.Storage;

namespace MailDog.Engine.Tests;

public sealed class CliPolicyEnforcementTests : IDisposable
{
    private readonly string _directory;
    private readonly SqliteStore _store;
    private readonly RequestRouter _router;

    public CliPolicyEnforcementTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "maildog-engine-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _store = new SqliteStore(Path.Combine(_directory, "test.db"));
        _router = new RequestRouter(
            _store,
            new AccountService(_store, new SecretStore(_store)),
            null!,
            null!,
            null!,
            null!,
            null!);
    }

    [Fact]
    public void CliConnectionsCannotSavePolicyOrCallUiOnlyRequests()
    {
        var deniedPolicy = Assert.ThrowsAsync<IpcPermissionDeniedException>(
            () => _router.HandleAsync(
                IpcCodecRegistry.Create(
                    IpcMessageTypes.SaveCliPolicy,
                    new SaveCliPolicyRequest
                    {
                        Policy = new CliPolicyDto { AllowedAccounts = ["first@example.com"] }
                    }),
                IpcClientKinds.Cli,
                CancellationToken.None));

        Assert.NotNull(deniedPolicy);

        var deniedSettings = Assert.ThrowsAsync<IpcPermissionDeniedException>(
            () => _router.HandleAsync(
                IpcCodecRegistry.Create(IpcMessageTypes.GetSettings, new GetSettingsRequest()),
                IpcClientKinds.Cli,
                CancellationToken.None));

        Assert.NotNull(deniedSettings);
        Assert.Empty(_store.GetCliPolicy().AllowedAccounts);
    }

    [Fact]
    public async Task CliConnectionsOnlySeeAllowedAccounts()
    {
        SeedTwoAccounts();

        var defaults = await RequestAsync<AccountsResponse>(
            IpcMessageTypes.GetAccounts,
            new GetAccountsRequest(),
            IpcClientKinds.Cli);
        Assert.Empty(defaults.Items);

        var uiSaved = await _router.HandleAsync(
            IpcCodecRegistry.Create(
                IpcMessageTypes.SaveCliPolicy,
                new SaveCliPolicyRequest
                {
                    Policy = new CliPolicyDto { AllowedAccounts = ["first@example.com"] }
                }),
            IpcClientKinds.Ui,
            CancellationToken.None);
        Assert.IsType<CliPolicyResponse>(uiSaved);

        var cliAccounts = await RequestAsync<AccountsResponse>(
            IpcMessageTypes.GetAccounts,
            new GetAccountsRequest(),
            IpcClientKinds.Cli);
        Assert.Equal("first@example.com", Assert.Single(cliAccounts.Items).Email);
        Assert.Equal("first@example.com", Assert.Single(_router.CreateHelloAck(IpcClientKinds.Cli).Accounts).Email);
        Assert.Equal(2, _router.CreateHelloAck(IpcClientKinds.Ui).Accounts.Length);

        var uiAccounts = await RequestAsync<AccountsResponse>(
            IpcMessageTypes.GetAccounts,
            new GetAccountsRequest(),
            IpcClientKinds.Ui);
        Assert.Equal(2, uiAccounts.Items.Length);

        await Assert.ThrowsAsync<IpcPermissionDeniedException>(
            () => _router.HandleAsync(
                IpcCodecRegistry.Create(
                    IpcMessageTypes.GetFolders,
                    new GetFoldersRequest { AccountId = "account-2" }),
                IpcClientKinds.Cli,
                CancellationToken.None));

        var cliInbox = await RequestAsync<MessagesPageResponse>(
            IpcMessageTypes.GetMessages,
            new GetMessagesRequest { Role = FolderRole.Inbox, Limit = 50 },
            IpcClientKinds.Cli);
        Assert.Equal("account-1", cliInbox.Items.Select(item => item.AccountId).Distinct().Single());

        var uiInbox = await RequestAsync<MessagesPageResponse>(
            IpcMessageTypes.GetMessages,
            new GetMessagesRequest { Role = FolderRole.Inbox, Limit = 50 },
            IpcClientKinds.Ui);
        Assert.Equal(2, uiInbox.Items.Length);

        var search = await RequestAsync<MessageSearchResponse>(
            IpcMessageTypes.SearchMessages,
            new SearchMessagesRequest { Query = "账单", AllFolders = true, Limit = 20 },
            IpcClientKinds.Cli);
        Assert.Equal("account-1", Assert.Single(search.Items).AccountId);
    }

    [Fact]
    public async Task CliConnectionsCannotReadOrWriteOtherMailboxes()
    {
        SeedTwoAccounts();
        _store.SaveCliPolicy(new CliPolicyDto { AllowedAccounts = ["first@example.com"] });
        var secondMessage = _store.QueryMessagesByRole(FolderRole.Inbox, null, null, 50)
            .Items.Single(item => item.AccountId == "account-2");

        await Assert.ThrowsAsync<IpcPermissionDeniedException>(
            () => _router.HandleAsync(
                IpcCodecRegistry.Create(
                    IpcMessageTypes.GetMessageBody,
                    new GetMessageBodyRequest { MessageId = secondMessage.Id }),
                IpcClientKinds.Cli,
                CancellationToken.None));

        await Assert.ThrowsAsync<IpcPermissionDeniedException>(
            () => _router.HandleAsync(
                IpcCodecRegistry.Create(
                    IpcMessageTypes.MarkReadBatch,
                    new MarkReadBatchRequest { MessageIds = [secondMessage.Id], IsRead = true }),
                IpcClientKinds.Cli,
                CancellationToken.None));

        await Assert.ThrowsAsync<IpcPermissionDeniedException>(
            () => _router.HandleAsync(
                IpcCodecRegistry.Create(
                    IpcMessageTypes.SendMail,
                    new SendMailRequest
                    {
                        AccountId = "account-2",
                        To = "to@example.com",
                        Subject = "x",
                        BodyText = "x"
                    }),
                IpcClientKinds.Cli,
                CancellationToken.None));

        _store.SaveCliPolicy(new CliPolicyDto
        {
            ReadOnly = true,
            AllowedAccounts = ["first@example.com"]
        });

        await Assert.ThrowsAsync<IpcPermissionDeniedException>(
            () => _router.HandleAsync(
                IpcCodecRegistry.Create(
                    IpcMessageTypes.SendMail,
                    new SendMailRequest
                    {
                        AccountId = "account-1",
                        To = "to@example.com",
                        Subject = "x",
                        BodyText = "x"
                    }),
                IpcClientKinds.Cli,
                CancellationToken.None));
    }

    [Fact]
    public async Task CliMarkAllReadIsLimitedToAllowedAccountsAndWritePermission()
    {
        SeedTwoAccounts();
        var secondFolder = Assert.Single(_store.GetFolders("account-2"));
        _store.SaveCliPolicy(new CliPolicyDto { AllowedAccounts = ["first@example.com"] });

        await Assert.ThrowsAsync<IpcPermissionDeniedException>(
            () => _router.HandleAsync(
                IpcCodecRegistry.Create(
                    IpcMessageTypes.MarkAllRead,
                    new MarkAllReadRequest { FolderId = secondFolder.Id }),
                IpcClientKinds.Cli,
                CancellationToken.None));

        _store.SaveCliPolicy(new CliPolicyDto
        {
            ReadOnly = true,
            AllowedAccounts = ["first@example.com"]
        });

        await Assert.ThrowsAsync<IpcPermissionDeniedException>(
            () => _router.HandleAsync(
                IpcCodecRegistry.Create(
                    IpcMessageTypes.MarkAllRead,
                    new MarkAllReadRequest { Role = FolderRole.Inbox }),
                IpcClientKinds.Cli,
                CancellationToken.None));
    }

    [Fact]
    public void LegacyPolicyFileIsImportedOnceButIgnoredAfterward()
    {
        var legacyPath = Path.Combine(_directory, "cli-policy.json");
        CliPolicyStore.Save(
            new CliPolicyDto { ReadOnly = true, AllowedAccounts = ["first@example.com"] },
            legacyPath);

        _store.MigrateLegacyCliPolicy(legacyPath);
        var migrated = _store.GetCliPolicy();
        Assert.True(migrated.ReadOnly);
        Assert.Equal(["first@example.com"], migrated.AllowedAccounts);

        // 导入后旧文件再被改写也不会覆盖数据库里的有效权限。
        CliPolicyStore.Save(
            new CliPolicyDto { AllowedAccounts = ["first@example.com", "second@example.com"] },
            legacyPath);
        _store.MigrateLegacyCliPolicy(legacyPath);
        Assert.Equal(["first@example.com"], _store.GetCliPolicy().AllowedAccounts);
    }

    private async Task<T> RequestAsync<T>(string type, IIpcMessage request, string clientKind)
        where T : IIpcMessage
        => (T)(await _router.HandleAsync(
            IpcCodecRegistry.Create(type, request),
            clientKind,
            CancellationToken.None))!;

    private void SeedTwoAccounts()
    {
        var first = new AccountRecord(
            "account-1", MailProvider.QQ, "first@example.com", "First", "password", null,
            DateTimeOffset.UtcNow, null, AccountStatus.Ok, null);
        var second = new AccountRecord(
            "account-2", MailProvider.QQ, "second@example.com", "Second", "password", null,
            DateTimeOffset.UtcNow, null, AccountStatus.Ok, null);
        _store.UpsertAccount(first);
        _store.UpsertAccount(second);
        _store.UpsertFolders("account-1",
        [
            new FolderRecord(0, "account-1", "INBOX", "收件箱", FolderRole.Inbox, 7, 0, 0, 0)
        ]);
        _store.UpsertFolders("account-2",
        [
            new FolderRecord(0, "account-2", "INBOX", "收件箱", FolderRole.Inbox, 7, 0, 0, 0)
        ]);
        var firstFolder = Assert.Single(_store.GetFolders("account-1"));
        var secondFolder = Assert.Single(_store.GetFolders("account-2"));
        var now = DateTimeOffset.UtcNow;
        _store.UpsertMessages("account-1", firstFolder.Id,
        [
            new MessageRecord(0, "account-1", firstFolder.Id, 1, "m1", "第一封账单", "Alice", "alice@example.com",
                "first@example.com", string.Empty, now, 10, MailFlags.None, false, string.Empty, BodyStates.NotFetched)
        ]);
        _store.UpsertMessages("account-2", secondFolder.Id,
        [
            new MessageRecord(0, "account-2", secondFolder.Id, 1, "m2", "第二封账单", "Bob", "bob@example.com",
                "second@example.com", string.Empty, now.AddMinutes(1), 10, MailFlags.None, false, string.Empty, BodyStates.NotFetched)
        ]);
    }

    public void Dispose()
    {
        _store.Dispose();
        Directory.Delete(_directory, recursive: true);
    }
}
