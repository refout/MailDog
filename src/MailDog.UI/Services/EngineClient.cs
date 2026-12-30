using System.IO.Pipes;
using System.Diagnostics;
using System.Collections.Concurrent;
using MailDog.Contracts.Ipc;
using MailDog.Contracts.Messages;
using MailDog.Contracts.Platform;
using MailDog.Contracts.Serialization;

namespace MailDog.UI.Services;

public sealed class IpcException : Exception
{
    public IpcException(string code, string message, string? detail = null)
        : base(message)
    {
        Code = code;
        Detail = detail;
    }

    public string Code { get; }

    public string? Detail { get; }
}

public sealed class EngineClient : IAsyncDisposable
{
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<IpcEnvelope>> _pending = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly object _stateGate = new();
    private NamedPipeClientStream? _pipe;
    private Task? _readTask;
    private bool _readAlive;
    private bool _disposed;
    private long _requestId;

    public bool IsConnected
    {
        get
        {
            lock (_stateGate)
            {
                return !_disposed && _readAlive && _pipe is not null;
            }
        }
    }

    public event Action<IIpcMessage>? EventReceived;

    public event Action<string>? Disconnected;

    public event Action? EngineStarting;

    public async Task<HelloAck> ConnectAsync(CancellationToken cancellationToken)
    {
        await _connectGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(EngineClient));
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token);
            var effectiveToken = linked.Token;

            for (var attempt = 0; attempt < 2; attempt++)
            {
                var pipe = GetCurrentPipe();

                if (pipe is null)
                {
                    pipe = await OpenPipeAsync(effectiveToken).ConfigureAwait(false);
                    AttachPipe(pipe);
                }

                HelloAck ack;

                try
                {
                    ack = await RequestAsync<HelloAck>(
                        IpcMessageTypes.Hello,
                        new HelloRequest
                        {
                            ProtocolVersion = IpcProtocol.Version,
                            ClientVersion = typeof(EngineClient).Assembly.GetName().Version?.ToString() ?? "0.1.0",
                            ClientKind = IpcClientKinds.Ui
                        },
                        TimeSpan.FromSeconds(5),
                        effectiveToken).ConfigureAwait(false);
                }
                catch (IpcException)
                {
                    throw;
                }
                catch (Exception exception) when (exception is not OperationCanceledException
                                                  || !effectiveToken.IsCancellationRequested)
                {
                    // 旧管道可能已经半关闭但 IsConnected 仍有残留；清掉后重建一次。
                    if (attempt == 0)
                    {
                        DetachPipe(pipe, "正在重新连接后台…", notify: false);
                        continue;
                    }

                    throw;
                }

                if (ack.ProtocolVersion != IpcProtocol.Version)
                {
                    throw new InvalidOperationException($"Engine 协议版本不兼容：{ack.ProtocolVersion}");
                }

                return ack;
            }

            throw new InvalidOperationException("无法连接到 MailDog 后台。");
        }
        finally
        {
            _connectGate.Release();
        }
    }

    private async Task<NamedPipeClientStream> OpenPipeAsync(CancellationToken cancellationToken)
    {
        // Engine 常驻时直连很快返回；首次启动只短等一次就拉起 Engine，避免先空等 1 秒。
        var pipe = await TryConnectAsync(cancellationToken, 200).ConfigureAwait(false);

        if (pipe is null)
        {
            StartEngine();
            pipe = await WaitForEngineAsync(cancellationToken).ConfigureAwait(false);
        }

        return pipe ?? throw new InvalidOperationException(
            $"无法连接到 MailDog 后台。请确认 {ProductPaths.EngineExecutableName} 与 {ProductPaths.UiExecutableName} 位于同一目录，或先启动 {ProductPaths.EngineExecutableName}。");
    }

    private NamedPipeClientStream? GetCurrentPipe()
    {
        lock (_stateGate)
        {
            return _pipe;
        }
    }

    private void AttachPipe(NamedPipeClientStream pipe)
    {
        lock (_stateGate)
        {
            if (_disposed)
            {
                pipe.Dispose();
                throw new ObjectDisposedException(nameof(EngineClient));
            }

            _pipe = pipe;
            _readAlive = true;
            _readTask = ReadLoopAsync(pipe, _cts.Token);
        }
    }

    public async Task<TResponse> RequestAsync<TResponse>(
        string type,
        IIpcMessage request,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
        where TResponse : IIpcMessage
    {
        var pipe = GetCurrentPipe() ?? throw new InvalidOperationException("尚未连接 Engine。");
        if (!IsConnected)
        {
            throw new InvalidOperationException("与 Engine 的连接已断开。");
        }

        var requestId = Interlocked.Increment(ref _requestId);
        var completion = new TaskCompletionSource<IpcEnvelope>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[requestId] = completion;

        try
        {
            var envelope = IpcCodecRegistry.Create(type, request, requestId);
            var payload = IpcJson.Serialize(envelope);

            try
            {
                await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await IpcFrame.WriteAsync(pipe, payload, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    _writeGate.Release();
                }
            }
            catch (Exception exception) when (exception is IOException
                                              or ObjectDisposedException
                                              or InvalidOperationException)
            {
                DetachPipe(pipe, "与 Engine 的连接已断开。", notify: true);
                throw new InvalidOperationException("与 Engine 的连接已断开。", exception);
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout ?? TimeSpan.FromSeconds(IpcProtocol.DefaultRequestTimeoutSeconds));

            var response = await completion.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            var message = IpcCodecRegistry.Read(response);

            if (message is ErrorResponse error)
            {
                throw new IpcException(error.Code, error.Message, error.Detail);
            }

            return (TResponse)message;
        }
        finally
        {
            _pending.TryRemove(requestId, out _);
        }
    }

    /// <summary>
    /// 取账户在服务商的头像原图。只有 Engine 手里有令牌，UI 不碰凭据；
    /// 拿不到（没授权、没设头像、离线）都返回 null。
    /// </summary>
    public async Task<byte[]?> GetAccountAvatarAsync(
        string accountId,
        CancellationToken cancellationToken = default)
    {
        var response = await RequestAsync<AccountAvatarResponse>(
            IpcMessageTypes.GetAccountAvatar,
            new GetAccountAvatarRequest { AccountId = accountId },
            TimeSpan.FromSeconds(20),
            cancellationToken).ConfigureAwait(false);

        return response.Image;
    }

    private async Task ReadLoopAsync(NamedPipeClientStream pipe, CancellationToken cancellationToken)
    {
        string reason = "与 Engine 的连接已断开。";

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var payload = await IpcFrame.ReadAsync(pipe, cancellationToken).ConfigureAwait(false);
                if (payload is null)
                {
                    reason = "Engine 已关闭连接。";
                    break;
                }

                var envelope = IpcJson.Deserialize(payload);

                if (envelope.RequestId != 0 && _pending.TryRemove(envelope.RequestId, out var completion))
                {
                    completion.TrySetResult(envelope);
                    continue;
                }

                try
                {
                    EventReceived?.Invoke(IpcCodecRegistry.Read(envelope));
                }
                catch
                {
                    // 未知事件类型忽略。
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            reason = exception.Message;
        }
        finally
        {
            DetachPipe(pipe, reason, notify: true);
        }
    }

    private void DetachPipe(NamedPipeClientStream pipe, string reason, bool notify)
    {
        bool shouldNotify;

        lock (_stateGate)
        {
            if (!ReferenceEquals(_pipe, pipe))
            {
                return;
            }

            _pipe = null;
            _readAlive = false;
            _readTask = null;
            shouldNotify = notify && !_disposed;
        }

        try
        {
            pipe.Dispose();
        }
        catch
        {
            // 已经释放时忽略。
        }

        FailPending();

        if (shouldNotify)
        {
            Disconnected?.Invoke(reason);
        }
    }

    private void FailPending()
    {
        foreach (var pending in _pending.Values)
        {
            pending.TrySetException(new InvalidOperationException("与 Engine 的连接已断开。"));
        }

        _pending.Clear();
    }

    private static async Task<NamedPipeClientStream?> TryConnectAsync(
        CancellationToken cancellationToken,
        int timeoutMilliseconds = 1000)
    {
        var pipe = new NamedPipeClientStream(
            ".",
            IpcProtocol.PipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        try
        {
            await pipe.ConnectAsync(timeoutMilliseconds, cancellationToken).ConfigureAwait(false);
            return pipe;
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            return null;
        }
    }

    private static async Task<NamedPipeClientStream?> WaitForEngineAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 40; attempt++)
        {
            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            var pipe = await TryConnectAsync(cancellationToken, 250).ConfigureAwait(false);
            if (pipe is not null)
            {
                return pipe;
            }
        }

        return null;
    }

    private void StartEngine()
    {
        var path = ResolveEnginePath();

        if (path is null)
        {
            return;
        }

        EngineStarting?.Invoke();

        try
        {
            var startInfo = new ProcessStartInfo(path)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(path) ?? string.Empty
            };

            var uiPath = Environment.ProcessPath;
            if (!string.Equals(Path.GetFileName(uiPath), ProductPaths.UiExecutableName, StringComparison.OrdinalIgnoreCase))
            {
                uiPath = Path.Combine(AppContext.BaseDirectory, ProductPaths.UiExecutableName);
            }

            if (File.Exists(uiPath))
            {
                startInfo.Environment["MAILDOG_UI_PATH"] = uiPath;
            }

            Process.Start(startInfo);
        }
        catch
        {
            // 由后续连接超时给出用户可见错误。
        }
    }

    private static string? ResolveEnginePath()
    {
        var path = Environment.GetEnvironmentVariable("MAILDOG_ENGINE_PATH");

        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            return path;
        }

        path = Path.Combine(AppContext.BaseDirectory, ProductPaths.EngineExecutableName);

        if (File.Exists(path))
        {
            return path;
        }

        // 开发时 UI 与 Engine 分属不同输出目录，向上查找同仓库的 Engine 构建产物。
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        var runtime = ProductPaths.RuntimeIdentifier;
        var configurations = AppContext.BaseDirectory.Contains(
            $"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}",
            StringComparison.OrdinalIgnoreCase)
            ? new[] { "Release", "Debug" }
            : new[] { "Debug", "Release" };

        for (var depth = 0; depth < 6 && directory is not null; depth++, directory = directory.Parent)
        {
            var binRoot = Path.Combine(directory.FullName, "MailDog.Engine", "bin");

            if (!Directory.Exists(binRoot))
            {
                continue;
            }

            foreach (var configuration in configurations)
            {
                if (configuration == "Release")
                {
                    // 优先使用最近一次 AOT 发布产物，避免误用陈旧的 Release apphost。
                    var artifact = Path.Combine(
                        directory.FullName,
                        "artifacts",
                        runtime,
                        "engine",
                        ProductPaths.EngineExecutableName);

                    if (File.Exists(artifact))
                    {
                        return artifact;
                    }
                }

                // Engine 在 Windows 上是 net11.0-windows，Linux 上是 net11.0，
                // 目录名不固定，所以按前缀找一遍。
                string[] targetFrameworks;

                try
                {
                    targetFrameworks = Directory.GetDirectories(
                        Path.Combine(binRoot, configuration),
                        "net11.0*");
                }
                catch (DirectoryNotFoundException)
                {
                    targetFrameworks = [];
                }

                foreach (var targetFramework in targetFrameworks)
                {
                    // 优先使用 RID 发布产物，避免误用旧的非 RID apphost。
                    var published = Path.Combine(
                        targetFramework,
                        runtime,
                        ProductPaths.EngineExecutableName);

                    if (File.Exists(published))
                    {
                        return published;
                    }

                    var candidate = Path.Combine(
                        targetFramework,
                        ProductPaths.EngineExecutableName);

                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }
        }

        return null;
    }

    public async ValueTask DisposeAsync()
    {
        NamedPipeClientStream? pipe;
        Task? readTask;

        lock (_stateGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            pipe = _pipe;
            _pipe = null;
            _readAlive = false;
            readTask = _readTask;
            _readTask = null;
        }

        _cts.Cancel();
        FailPending();

        if (pipe is not null)
        {
            try
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // 关闭时忽略。
            }
        }

        if (readTask is not null)
        {
            try
            {
                await readTask.ConfigureAwait(false);
            }
            catch
            {
                // 关闭时忽略。
            }
        }

        _writeGate.Dispose();
        _connectGate.Dispose();
        _cts.Dispose();
    }
}
