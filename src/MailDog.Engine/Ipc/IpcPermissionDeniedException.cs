namespace MailDog.Engine.Ipc;

/// <summary>命令行连接越权请求邮箱或写命令时抛出，由连接层映射为 permission_denied。</summary>
public sealed class IpcPermissionDeniedException : Exception
{
    public IpcPermissionDeniedException(string message)
        : base(message)
    {
    }
}
