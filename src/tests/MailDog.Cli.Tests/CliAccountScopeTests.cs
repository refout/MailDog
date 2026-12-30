using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using MailDog.Contracts.Dto;
using MailDog.Contracts.Ipc;
using MailDog.Contracts.Messages;
using MailDog.Contracts.Serialization;

namespace MailDog.Cli.Tests;

[Collection("CliPendingQueue")]
public sealed class CliAccountScopeTests
{
    [Fact]
    public async Task ListWithAccountDefaultsToThatAccountsInbox()
    {
        var pipeName = $"MailDog.Test.{Guid.NewGuid():N}";
        await using var engine = new FakeEngine(pipeName);
        await using var client = await ConnectAsync(pipeName);
        engine.MessagePages.Enqueue(new MessagesPageResponse());

        var args = Arguments.Parse(["list", "--account", "test@example.com", "--json"]);
        var (code, output, _) = await RunWithConsoleAsync(
            () => Commands.ListAsync(client, args, Allow("test@example.com"), CancellationToken.None));

        Assert.Equal(0, code);
        var request = Assert.Single(engine.MessagesRequests);
        Assert.Equal(100, request.FolderId);
        Assert.Null(request.Role);
        Assert.Equal(string.Empty, output.Trim());
    }

    [Fact]
    public async Task ListUnreadPagesForwardUntilEnoughUnread()
    {
        var pipeName = $"MailDog.Test.{Guid.NewGuid():N}";
        await using var engine = new FakeEngine(pipeName);
        await using var client = await ConnectAsync(pipeName);
        var nextDate = DateTimeOffset.UtcNow.AddHours(-1);
        engine.MessagePages.Enqueue(new MessagesPageResponse
        {
            Items =
            [
                Summary(1, "account-1", "已读一", MailFlags.Seen),
                Summary(2, "account-1", "已读二", MailFlags.Seen)
            ],
            HasMore = true,
            NextDate = nextDate,
            NextId = 2
        });
        engine.MessagePages.Enqueue(new MessagesPageResponse
        {
            Items =
            [
                Summary(3, "account-1", "未读甲", MailFlags.None),
                Summary(4, "account-1", "已读三", MailFlags.Seen),
                Summary(5, "account-1", "未读乙", MailFlags.None)
            ],
            HasMore = false
        });

        var args = Arguments.Parse(["list", "--unread", "--limit", "2", "--json"]);
        var (code, output, _) = await RunWithConsoleAsync(
            () => Commands.ListAsync(client, args, Allow("test@example.com"), CancellationToken.None));

        Assert.Equal(0, code);
        Assert.Equal(2, engine.MessagesRequests.Count);
        Assert.Null(engine.MessagesRequests[0].BeforeDate);
        Assert.Equal(nextDate, engine.MessagesRequests[1].BeforeDate);
        Assert.Equal(2, engine.MessagesRequests[1].BeforeId);
        Assert.Contains("未读甲", output);
        Assert.Contains("未读乙", output);
        Assert.DoesNotContain("已读", output);
    }

    [Fact]
    public async Task RestrictedListPassesAccountIdsAndFiltersLocally()
    {
        var pipeName = $"MailDog.Test.{Guid.NewGuid():N}";
        await using var engine = new FakeEngine(pipeName);
        await using var client = await ConnectAsync(pipeName);
        engine.MessagePages.Enqueue(new MessagesPageResponse
        {
            Items =
            [
                Summary(11, "account-2", "其他邮箱邮件", MailFlags.None),
                Summary(12, "account-1", "允许邮箱邮件", MailFlags.None)
            ],
            HasMore = false
        });

        var policy = new CliPolicyDto { AllowedAccounts = ["test@example.com"] };
        var args = Arguments.Parse(["list", "--limit", "1", "--json"]);
        var (code, output, _) = await RunWithConsoleAsync(
            () => Commands.ListAsync(client, args, policy, CancellationToken.None));

        Assert.Equal(0, code);
        var request = Assert.Single(engine.MessagesRequests);
        Assert.Equal(["account-1"], request.AccountIds!);
        Assert.Equal(FolderRole.Inbox, request.Role);
        Assert.Contains("允许邮箱邮件", output);
        Assert.DoesNotContain("其他邮箱邮件", output);
    }

    [Fact]
    public async Task RestrictedSearchPassesAccountIdsAndHidesOtherAccounts()
    {
        var pipeName = $"MailDog.Test.{Guid.NewGuid():N}";
        await using var engine = new FakeEngine(pipeName);
        await using var client = await ConnectAsync(pipeName);
        engine.SearchResponse = new MessageSearchResponse
        {
            Items =
            [
                Summary(21, "account-2", "其他邮箱命中", MailFlags.None),
                Summary(22, "account-1", "允许邮箱命中", MailFlags.None)
            ]
        };

        var policy = new CliPolicyDto { AllowedAccounts = ["test@example.com"] };
        var args = Arguments.Parse(["search", "发票", "--json"]);
        var (code, output, _) = await RunWithConsoleAsync(
            () => Commands.SearchAsync(client, args, policy, CancellationToken.None));

        Assert.Equal(0, code);
        Assert.NotNull(engine.LastSearch);
        Assert.True(engine.LastSearch.AllFolders);
        Assert.Equal(["account-1"], engine.LastSearch.AccountIds!);
        Assert.Contains("允许邮箱命中", output);
        Assert.DoesNotContain("其他邮箱命中", output);
    }

    [Fact]
    public async Task SearchWithAccountPassesAccountFilterToEngine()
    {
        var pipeName = $"MailDog.Test.{Guid.NewGuid():N}";
        await using var engine = new FakeEngine(pipeName);
        await using var client = await ConnectAsync(pipeName);
        engine.SearchResponse = new MessageSearchResponse
        {
            Items =
            [
                Summary(31, "account-1", "其他邮箱命中", MailFlags.None),
                Summary(32, "account-2", "指定邮箱命中", MailFlags.None)
            ]
        };

        var args = Arguments.Parse(["search", "发票", "--account", "work@example.com", "--json"]);
        var (code, output, _) = await RunWithConsoleAsync(
            () => Commands.SearchAsync(client, args, Allow("work@example.com"), CancellationToken.None));

        Assert.Equal(0, code);
        Assert.NotNull(engine.LastSearch);
        Assert.Equal(["account-2"], engine.LastSearch.AccountIds!);
        Assert.Contains("指定邮箱命中", output);
        Assert.DoesNotContain("其他邮箱命中", output);
    }

    [Fact]
    public async Task RestrictedListWithNoAllowedAccountsSkipsEngineQuery()
    {
        var pipeName = $"MailDog.Test.{Guid.NewGuid():N}";
        await using var engine = new FakeEngine(pipeName);
        await using var client = await ConnectAsync(pipeName);

        var policy = new CliPolicyDto { AllowedAccounts = [] };
        var args = Arguments.Parse(["list"]);
        var (code, output, _) = await RunWithConsoleAsync(
            () => Commands.ListAsync(client, args, policy, CancellationToken.None));

        Assert.Equal(0, code);
        Assert.Empty(engine.MessagesRequests);
        Assert.Contains("没有允许访问任何邮箱", output);
    }

    [Fact]
    public async Task RestrictedPendingHidesItemsFromOtherAccounts()
    {
        var queueDirectory = Path.Combine(Path.GetTempPath(), $"maildog-pending-{Guid.NewGuid():N}");
        Directory.CreateDirectory(queueDirectory);
        Environment.SetEnvironmentVariable("MAILDOG_PENDING_DIR", queueDirectory);

        var pipeName = $"MailDog.Test.{Guid.NewGuid():N}";
        await using var engine = new FakeEngine(pipeName);
        await using var client = await ConnectAsync(pipeName);

        try
        {
            CliPending.Create("send", "发送：允许邮箱的草稿 → a@example.com", "{\"accountId\":\"account-1\"}");
            CliPending.Create("send", "发送：其他邮箱的草稿 → b@example.com", "{\"accountId\":\"account-2\"}");

            var policy = new CliPolicyDto { AllowedAccounts = ["test@example.com"] };
            var args = Arguments.Parse(["pending"]);
            var (code, output, _) = await RunWithConsoleAsync(
                () => Commands.PendingAsync(client, args, policy, CancellationToken.None));

            Assert.Equal(0, code);
            Assert.Contains("允许邮箱的草稿", output);
            Assert.DoesNotContain("其他邮箱的草稿", output);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MAILDOG_PENDING_DIR", null);
            Directory.Delete(queueDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task DefaultPolicyDeniesAllAccounts()
    {
        var pipeName = $"MailDog.Test.{Guid.NewGuid():N}";
        await using var engine = new FakeEngine(pipeName);
        await using var client = await ConnectAsync(pipeName);

        var args = Arguments.Parse(["folders"]);
        var (code, output, _) = await RunWithConsoleAsync(
            () => Commands.FoldersAsync(client, args, new CliPolicyDto(), CancellationToken.None));

        Assert.Equal(0, code);
        Assert.Contains("没有允许访问任何邮箱", output);
        Assert.Empty(engine.FolderRequests);
    }

    [Fact]
    public async Task RestrictedMarkRejectsMessageOwnedByOtherAccount()
    {
        var pipeName = $"MailDog.Test.{Guid.NewGuid():N}";
        await using var engine = new FakeEngine(pipeName);
        await using var client = await ConnectAsync(pipeName);
        engine.MessageOwners[42] = "account-2";

        var policy = new CliPolicyDto { AllowedAccounts = ["test@example.com"] };
        var args = Arguments.Parse(["mark", "42", "--confirm", "--json"]);
        var exception = await Assert.ThrowsAsync<CliException>(
            () => Commands.MarkAsync(client, args, policy, CancellationToken.None));

        Assert.Equal(4, exception.ExitCode);
        Assert.Contains("未在 Agent 权限里允许访问", exception.Message);
        Assert.Empty(engine.MarkReadRequests);
    }

    private static CliPolicyDto Allow(params string[] emails)
        => new() { AllowedAccounts = emails };

    private static async Task<IpcClient> ConnectAsync(string pipeName)
    {
        var client = await IpcClient.TryConnectAsync(TimeSpan.FromSeconds(5), CancellationToken.None, pipeName);
        Assert.NotNull(client);
        await client.HelloAsync("test", CancellationToken.None);
        return client;
    }

    private static async Task<(int Code, string Output, string Error)> RunWithConsoleAsync(Func<Task<int>> action)
    {
        var originalOut = Console.Out;
        var originalError = Console.Error;
        using var output = new StringWriter();
        using var error = new StringWriter();
        Console.SetOut(output);
        Console.SetError(error);

        try
        {
            var code = await action();
            return (code, output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
        }
    }

    private static MailSummaryDto Summary(long id, string accountId, string subject, MailFlags flags)
        => new()
        {
            Id = id,
            AccountId = accountId,
            FolderId = accountId == "account-1" ? 100 : 200,
            Subject = subject,
            FromName = "Sender",
            FromAddress = "sender@example.com",
            Preview = subject,
            Date = DateTimeOffset.UtcNow.AddMinutes(-id),
            Flags = flags,
            Size = 100
        };

    private sealed class FakeEngine : IAsyncDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly NamedPipeServerStream _pipe;
        private readonly Task _loop;

        public FakeEngine(string pipeName)
        {
            _pipe = new NamedPipeServerStream(
                pipeName,
                PipeDirection.InOut,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            _loop = RunAsync();
        }

        public AccountDto[] Accounts { get; } =
        [
            new AccountDto
            {
                Id = "account-1",
                Email = "test@example.com",
                DisplayName = "Test",
                Provider = MailProvider.Custom,
                Status = AccountStatus.Ok
            },
            new AccountDto
            {
                Id = "account-2",
                Email = "work@example.com",
                DisplayName = "Work",
                Provider = MailProvider.Custom,
                Status = AccountStatus.Ok
            }
        ];

        public FolderDto[] Folders { get; } =
        [
            new FolderDto
            {
                Id = 100, AccountId = "account-1", Name = "Inbox", FullName = "INBOX", Role = FolderRole.Inbox
            },
            new FolderDto
            {
                Id = 200, AccountId = "account-2", Name = "Inbox", FullName = "INBOX", Role = FolderRole.Inbox
            }
        ];

        public Queue<MessagesPageResponse> MessagePages { get; } = new();

        public List<GetMessagesRequest> MessagesRequests { get; } = [];

        public List<MarkReadBatchRequest> MarkReadRequests { get; } = [];

        public List<GetFoldersRequest> FolderRequests { get; } = [];

        public Dictionary<long, string> MessageOwners { get; } = [];

        public SearchMessagesRequest? LastSearch { get; private set; }

        public MessageSearchResponse SearchResponse { get; set; } = new();

        private async Task RunAsync()
        {
            await _pipe.WaitForConnectionAsync(_cts.Token);

            while (!_cts.IsCancellationRequested)
            {
                var payload = await IpcFrame.ReadAsync(_pipe, _cts.Token);
                if (payload is null)
                {
                    return;
                }

                var request = IpcJson.Deserialize(payload);

                switch (request.Type)
                {
                    case IpcMessageTypes.Hello:
                        await ReplyAsync(
                            request,
                            IpcMessageTypes.HelloAck,
                            new HelloAck
                            {
                                ProtocolVersion = IpcProtocol.Version,
                                EngineVersion = "test",
                                Accounts = Accounts
                            },
                            IpcJsonContext.Default.HelloAck);
                        break;
                    case IpcMessageTypes.GetAccounts:
                        await ReplyAsync(
                            request,
                            IpcMessageTypes.Accounts,
                            new AccountsResponse { Items = Accounts },
                            IpcJsonContext.Default.AccountsResponse);
                        break;
                    case IpcMessageTypes.GetFolders:
                    {
                        var foldersRequest = request.Body.Deserialize(IpcJsonContext.Default.GetFoldersRequest)
                            ?? throw new InvalidOperationException("GetFoldersRequest is null");
                        FolderRequests.Add(foldersRequest);
                        await ReplyAsync(
                            request,
                            IpcMessageTypes.Folders,
                            new FoldersResponse
                            {
                                Items = Folders
                                    .Where(folder => string.Equals(folder.AccountId, foldersRequest.AccountId, StringComparison.Ordinal))
                                    .ToArray()
                            },
                            IpcJsonContext.Default.FoldersResponse);
                        break;
                    }
                    case IpcMessageTypes.GetMessages:
                    {
                        var messagesRequest = request.Body.Deserialize(IpcJsonContext.Default.GetMessagesRequest)
                            ?? throw new InvalidOperationException("GetMessagesRequest is null");
                        MessagesRequests.Add(messagesRequest);
                        var page = MessagePages.Count > 0 ? MessagePages.Dequeue() : new MessagesPageResponse();
                        await ReplyAsync(
                            request,
                            IpcMessageTypes.MessagesPage,
                            page,
                            IpcJsonContext.Default.MessagesPageResponse);
                        break;
                    }
                    case IpcMessageTypes.SearchMessages:
                        LastSearch = request.Body.Deserialize(IpcJsonContext.Default.SearchMessagesRequest);
                        await ReplyAsync(
                            request,
                            IpcMessageTypes.MessageSearch,
                            SearchResponse,
                            IpcJsonContext.Default.MessageSearchResponse);
                        break;
                    case IpcMessageTypes.GetMessageAccounts:
                    {
                        var ownersRequest = request.Body.Deserialize(IpcJsonContext.Default.GetMessageAccountsRequest)
                            ?? throw new InvalidOperationException("GetMessageAccountsRequest is null");
                        await ReplyAsync(
                            request,
                            IpcMessageTypes.MessageAccounts,
                            new MessageAccountsResponse
                            {
                                Items = ownersRequest.MessageIds
                                    .Where(MessageOwners.ContainsKey)
                                    .Select(id => new MessageAccountDto { MessageId = id, AccountId = MessageOwners[id] })
                                    .ToArray()
                            },
                            IpcJsonContext.Default.MessageAccountsResponse);
                        break;
                    }
                    case IpcMessageTypes.MarkReadBatch:
                        MarkReadRequests.Add(
                            request.Body.Deserialize(IpcJsonContext.Default.MarkReadBatchRequest)
                                ?? throw new InvalidOperationException("MarkReadBatchRequest is null"));
                        await ReplyAsync(
                            request,
                            IpcMessageTypes.Ok,
                            new OkResponse { Affected = 1 },
                            IpcJsonContext.Default.OkResponse);
                        break;
                    default:
                        throw new InvalidOperationException($"Unexpected request: {request.Type}");
                }
            }
        }

        private async Task ReplyAsync<T>(
            IpcEnvelope request,
            string type,
            T body,
            JsonTypeInfo<T> typeInfo)
        {
            var envelope = new IpcEnvelope
            {
                Type = type,
                RequestId = request.RequestId,
                Body = JsonSerializer.SerializeToElement(body, typeInfo)
            };

            await IpcFrame.WriteAsync(_pipe, IpcJson.Serialize(envelope), _cts.Token);
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            await _pipe.DisposeAsync();

            try
            {
                await _loop;
            }
            catch
            {
                // 测试收尾，管道被关闭属于预期。
            }

            _cts.Dispose();
        }
    }
}
