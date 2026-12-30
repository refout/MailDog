using System.Diagnostics;
using System.Text;
using MailDog.Contracts.Dto;
using MailDog.Contracts.Ipc;
using MailDog.Contracts.Messages;
using MailDog.Contracts.Platform;

namespace MailDog.Cli;

/// <summary>所有命令都靠退出码说话，脚本能直接判成败。</summary>
internal static class Program
{
    private const int ExitOk = 0;
    private const int ExitFailure = 1;
    private const int ExitNotFound = 2;
    private const int ExitUnavailable = 3;
    private const int ExitRefused = 4;
    private const int ExitUsage = 5;
    private const int MaxCapturedChars = 200_000;

    public static async Task<int> Main(string[] args)
    {
        var started = Stopwatch.StartNew();
        string? command = null;
        var jsonRequested = false;
        CliPolicyDto? effectivePolicy = null;

        Console.OutputEncoding = Encoding.UTF8;

        var originalOut = Console.Out;
        var tee = new TeeTextWriter(originalOut, MaxCapturedChars);
        Console.SetOut(tee);

        int exitCode;

        try
        {
            exitCode = await RunAsync(args, (value, json) =>
            {
                command = value;
                jsonRequested = json;
            }, policy => effectivePolicy = policy).ConfigureAwait(false);
        }
        finally
        {
            Console.SetOut(originalOut);
        }

        CliAudit.Record(
            command,
            exitCode,
            started.Elapsed,
            jsonRequested ? tee.Captured : null,
            jsonRequested,
            jsonRequested && tee.Truncated,
            effectivePolicy);

        return exitCode;
    }

    private static async Task<int> RunAsync(
        string[] args,
        Action<string?, bool> onCommand,
        Action<CliPolicyDto> onPolicy)
    {
        try
        {
            var arguments = Arguments.Parse(args);
            onCommand(arguments.Command, arguments.Json);

            if (arguments.Command is null
                || arguments.Command is "help"
                || arguments.Has("--help")
                || arguments.Has("-h"))
            {
                Console.WriteLine(Usage.Text);
                return ExitOk;
            }

            if (arguments.Command is "schema")
            {
                Console.WriteLine(Schema.Json(arguments.ReadOnly));
                return ExitOk;
            }

            if (arguments.Command is not ("accounts" or "folders" or "list" or "search" or "show" or "attachment" or "draft" or "send" or "mark" or "move" or "cancel" or "snooze" or "pending" or "approve" or "deny" or "quit" or "open"))
            {
                throw new UsageException($"不认识的命令：{arguments.Command}（用 maildog schema 看全部命令）");
            }

            if (arguments.Command is "deny")
            {
                return Commands.Deny(arguments);
            }

            using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var client = await EngineGateway.ConnectAsync(
                arguments.Value("--engine"),
                !arguments.Has("--no-start") && arguments.Command is not "quit",
                cancellation.Token,
                arguments.Command is "quit" ? "后台没有在运行，不需要退出。" : null).ConfigureAwait(false);

            try
            {
                // Agent 权限由 Engine 统一保管并校验；CLI 只取副本做提示与本地预检，不读取本地 JSON 文件。
                // quit/open 不涉及账号数据，也不能依赖新版才有的 getCliPolicy，否则无法关闭或拉起旧版 Engine。
                var policy = arguments.Command is "quit" or "open"
                    ? new CliPolicyDto()
                    : (await client.RequestAsync<CliPolicyResponse>(
                        IpcMessageTypes.GetCliPolicy,
                        new GetCliPolicyRequest(),
                        TimeSpan.FromSeconds(10),
                        cancellation.Token).ConfigureAwait(false)).Policy;
                onPolicy(policy);

                var isWriteCommand = CliPolicyDto.WriteCommands.Contains(arguments.Command, StringComparer.OrdinalIgnoreCase);
                if (isWriteCommand && (arguments.ReadOnly || !policy.IsAllowed(arguments.Command)))
                {
                    throw new CliException(
                        ExitRefused,
                        arguments.ReadOnly
                            ? "本次以 --read-only 运行，写命令已被拒绝。"
                            : "该写命令未在 Agent 权限里授权；到「CLI 调用记录 → Agent 权限」里开启。");
                }

                return arguments.Command switch
                {
                    "accounts" => await Commands.AccountsAsync(client, arguments, policy, cancellation.Token).ConfigureAwait(false),
                    "folders" => await Commands.FoldersAsync(client, arguments, policy, cancellation.Token).ConfigureAwait(false),
                    "list" => await Commands.ListAsync(client, arguments, policy, cancellation.Token).ConfigureAwait(false),
                    "search" => await Commands.SearchAsync(client, arguments, policy, cancellation.Token).ConfigureAwait(false),
                    "show" => await Commands.ShowAsync(client, arguments, policy, cancellation.Token).ConfigureAwait(false),
                    "attachment" => await Commands.AttachmentAsync(client, arguments, policy, cancellation.Token).ConfigureAwait(false),
                    "draft" => await Commands.DraftAsync(client, arguments, policy, cancellation.Token).ConfigureAwait(false),
                    "send" => await Commands.SendAsync(client, arguments, policy, cancellation.Token).ConfigureAwait(false),
                    "mark" => await Commands.MarkAsync(client, arguments, policy, cancellation.Token).ConfigureAwait(false),
                    "move" => await Commands.MoveAsync(client, arguments, policy, cancellation.Token).ConfigureAwait(false),
                    "cancel" => await Commands.CancelAsync(client, arguments, policy, cancellation.Token).ConfigureAwait(false),
                    "snooze" => await Commands.SnoozeAsync(client, arguments, policy, cancellation.Token).ConfigureAwait(false),
                    "approve" => await Commands.ApproveAsync(client, arguments, policy, cancellation.Token).ConfigureAwait(false),
                    "pending" => await Commands.PendingAsync(client, arguments, policy, cancellation.Token).ConfigureAwait(false),
                    "quit" => await Commands.QuitAsync(client, arguments, cancellation.Token).ConfigureAwait(false),
                    "open" => await Commands.OpenUiAsync(client, arguments, cancellation.Token).ConfigureAwait(false),
                    _ => ExitUsage
                };
            }
            finally
            {
                await client.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (UsageException exception)
        {
            Console.Error.WriteLine($"用法错误：{exception.Message}");
            Console.Error.WriteLine("用 maildog schema 看全部命令与开关。");
            return ExitUsage;
        }
        catch (CliException exception)
        {
            Console.Error.WriteLine($"错误：{exception.Message}");
            return exception.ExitCode;
        }
        catch (IpcCallException exception)
        {
            Console.Error.WriteLine($"Engine 返回错误：{exception.Message}");

            if (!string.IsNullOrWhiteSpace(exception.Detail))
            {
                Console.Error.WriteLine($"详情：{exception.Detail}");
            }

            return exception.Code switch
            {
                IpcErrorCodes.NotFound => ExitNotFound,
                IpcErrorCodes.UpstreamUnavailable => ExitUnavailable,
                IpcErrorCodes.AuthRequired => ExitUnavailable,
                IpcErrorCodes.Timeout => ExitUnavailable,
                IpcErrorCodes.InvalidRequest => ExitUsage,
                IpcErrorCodes.ProtocolMismatch => ExitRefused,
                IpcErrorCodes.PermissionDenied => ExitRefused,
                _ => ExitFailure
            };
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"失败：{exception.Message}");
            return ExitFailure;
        }
    }

    public static string Version
        => typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}

/// <summary>命令自己抛的业务错误，带退出码。</summary>
internal sealed class CliException : Exception
{
    public CliException(int exitCode, string message) : base(message)
    {
        ExitCode = exitCode;
    }

    public int ExitCode { get; }
}
