using System.Text;
using MailDog.Contracts.Platform;

namespace MailDog.UI.Services;

/// <summary>记录 HTML 阅读导航的生命周期与失败原因，不记录邮件正文。</summary>
internal static class ReaderRenderLog
{
    private static readonly object Gate = new();

    public static void Write(
        string stage,
        int version,
        int attempt,
        int htmlLength,
        long elapsedMs = 0,
        string? detail = null)
    {
        try
        {
            var directory = Path.Combine(ProductPaths.DataDirectory, "logs");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"ui-{DateTime.Now:yyyyMMdd}.log");
            var builder = new StringBuilder()
                .Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
                .Append(" [html] stage=").Append(stage)
                .Append(" version=").Append(version)
                .Append(" attempt=").Append(attempt)
                .Append(" length=").Append(htmlLength)
                .Append(" elapsedMs=").Append(elapsedMs);

            if (!string.IsNullOrWhiteSpace(detail))
            {
                builder.Append(" detail=").Append(detail);
            }

            builder.AppendLine();
            lock (Gate)
            {
                File.AppendAllText(path, builder.ToString(), Encoding.UTF8);
            }
        }
        catch
        {
            // 诊断日志失败不影响邮件阅读。
        }
    }
}