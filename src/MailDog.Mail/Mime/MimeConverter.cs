using System.Runtime.CompilerServices;
using System.Text;
using MailDog.Contracts.Dto;
using MailDog.Mail.Storage;
using MailKit;
using MimeKit;

namespace MailDog.Mail.Mime;

internal static class CharsetBootstrap
{
    // 在读取任何邮件之前注册代码页，否则 GB2312/GBK 等中文邮件会按 Latin-1 解码成乱码。
#pragma warning disable CA2255 // MailDog.Mail 只由 Engine 与测试加载，需要随程序集初始化注册代码页。
    [ModuleInitializer]
#pragma warning restore CA2255
    internal static void Initialize()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }
}

public static class MimeConverter
{
    private const int MaxBodyChars = 2 * 1024 * 1024;

    public static MessageRecord ToRecord(IMessageSummary summary, string accountId, long folderId)
    {
        var envelope = summary.Envelope;
        var from = envelope?.From.Mailboxes.FirstOrDefault();
        var to = envelope?.To.Mailboxes.Select(mailbox => mailbox.Address) ?? [];
        var cc = envelope?.Cc.Mailboxes.Select(mailbox => mailbox.Address) ?? [];

        return new MessageRecord(
            Id: 0,
            AccountId: accountId,
            FolderId: folderId,
            Uid: summary.UniqueId.Id,
            MessageId: envelope?.MessageId,
            Subject: envelope?.Subject ?? string.Empty,
            FromName: from?.Name ?? string.Empty,
            FromAddress: from?.Address ?? string.Empty,
            ToAddresses: string.Join("; ", to),
            CcAddresses: string.Join("; ", cc),
            Date: summary.Date == default ? DateTimeOffset.UtcNow : summary.Date,
            Size: (int)Math.Min(summary.Size ?? 0, int.MaxValue),
            Flags: ToFlags(summary.Flags ?? MessageFlags.None),
            HasAttachments: summary.Attachments?.Any() == true,
            Preview: string.Empty,
            BodyState: BodyStates.NotFetched,
            ThreadKey: BuildThreadKey(
                envelope?.MessageId,
                summary.Headers?["In-Reply-To"],
                summary.Headers?["References"]));
    }

    /// <summary>会话根取 References 的第一个 Message-ID，退化为 In-Reply-To 或自身 Message-ID。</summary>
    private static string? BuildThreadKey(string? messageId, string? inReplyTo, string? references)
    {
        var root = FirstMessageId(references)
                   ?? FirstMessageId(inReplyTo)
                   ?? NormalizeMessageId(messageId);
        return root;
    }

    private static string? FirstMessageId(string? header)
    {
        if (string.IsNullOrWhiteSpace(header))
        {
            return null;
        }

        var start = header.IndexOf('<');
        if (start >= 0)
        {
            var end = header.IndexOf('>', start + 1);
            if (end > start)
            {
                return NormalizeMessageId(header[(start + 1)..end]);
            }
        }

        var tokenEnd = header.IndexOfAny([' ', '\t', '\r', '\n']);
        return NormalizeMessageId(tokenEnd < 0 ? header : header[..tokenEnd]);
    }

    private static string? NormalizeMessageId(string? value)
    {
        var text = value?.Trim().Trim('<', '>').Trim();
        return string.IsNullOrEmpty(text) ? null : text.ToLowerInvariant();
    }

    public static (string? Html, string? PlainText, bool Truncated, AttachmentRecord[] Attachments) ExtractBody(MimeMessage message)
    {
        var html = message.HtmlBody;
        var plain = message.TextBody;
        var truncated = false;

        if (html is { Length: > MaxBodyChars })
        {
            html = html[..MaxBodyChars];
            truncated = true;
        }

        if (plain is { Length: > MaxBodyChars })
        {
            plain = plain[..MaxBodyChars];
            truncated = true;
        }

        var attachments = GetAttachmentParts(message)
            .Select((part, index) => new AttachmentRecord(
                FileName: BuildAttachmentFileName(part, index),
                MimeType: part.ContentType.MimeType,
                Size: part.Content?.Stream is { CanSeek: true } stream ? stream.Length : 0,
                ContentId: part.ContentId,
                IsInline: IsInline(part)))
            .ToArray();

        return (html, plain, truncated, attachments);
    }

    /// <summary>按与 <see cref="ExtractBody"/> 相同的顺序返回指定附件，供下载使用。</summary>
    public static MimePart? FindAttachment(MimeMessage message, int index)
    {
        var parts = GetAttachmentParts(message).ToArray();
        return index >= 0 && index < parts.Length ? parts[index] : null;
    }

    private static IEnumerable<MimePart> GetAttachmentParts(MimeMessage message)
        => message.BodyParts
            .OfType<MimePart>()
            .Where(IsAttachmentPart);

    /// <summary>
    /// 只有命名部件、明确声明为附件，或带 Content-ID 的内嵌资源才算附件。
    /// multipart/alternative 里的 text/plain、text/html 正文常带 inline 处置但没有文件名，
    /// 不能仅凭 inline 就当成附件。
    /// </summary>
    private static bool IsAttachmentPart(MimePart part)
    {
        if (!string.IsNullOrWhiteSpace(part.FileName)
            || part.ContentDisposition?.IsAttachment == true)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(part.ContentId))
        {
            return false;
        }

        // 正文 text/plain、text/html 即使带 Content-ID 也只是正文，不是可下载附件。
        return !IsTextBodyMimeType(part.ContentType);
    }

    private static bool IsTextBodyMimeType(ContentType contentType)
        => string.Equals(contentType.MediaType, "text", StringComparison.OrdinalIgnoreCase)
           && (string.Equals(contentType.MediaSubtype, "plain", StringComparison.OrdinalIgnoreCase)
               || string.Equals(contentType.MediaSubtype, "html", StringComparison.OrdinalIgnoreCase));

    private static string BuildAttachmentFileName(MimePart part, int index)
    {
        var fileName = part.FileName?.Trim();
        if (!string.IsNullOrWhiteSpace(fileName))
        {
            return fileName;
        }

        return $"未命名附件-{index + 1}{ResolveExtension(part.ContentType)}";
    }

    private static string ResolveExtension(ContentType contentType)
    {
        var mediaType = contentType.MimeType.ToLowerInvariant();
        var mapped = mediaType switch
        {
            "text/plain" => ".txt",
            "text/html" => ".html",
            "text/calendar" => ".ics",
            "text/csv" => ".csv",
            "application/pdf" => ".pdf",
            "application/zip" => ".zip",
            "application/json" => ".json",
            "application/xml" or "text/xml" => ".xml",
            "application/msword" => ".doc",
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document" => ".docx",
            "application/vnd.ms-excel" => ".xls",
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" => ".xlsx",
            "application/vnd.ms-powerpoint" => ".ppt",
            "application/vnd.openxmlformats-officedocument.presentationml.presentation" => ".pptx",
            "message/rfc822" => ".eml",
            "image/png" => ".png",
            "image/jpeg" => ".jpg",
            "image/gif" => ".gif",
            "image/webp" => ".webp",
            "image/bmp" => ".bmp",
            "image/svg+xml" => ".svg",
            _ => string.Empty
        };

        if (mapped.Length > 0)
        {
            return mapped;
        }

        var subtype = contentType.MediaSubtype;
        if (string.IsNullOrWhiteSpace(subtype)
            || subtype.Equals("octet-stream", StringComparison.OrdinalIgnoreCase))
        {
            return ".bin";
        }

        var safe = new string(subtype
            .Where(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_')
            .ToArray())
            .Trim('.');
        return safe.Length > 0 ? "." + safe.ToLowerInvariant() : ".bin";
    }

    private static bool IsInline(MimePart part)
        => string.Equals(part.ContentDisposition?.Disposition, "inline", StringComparison.OrdinalIgnoreCase)
           || part.ContentId is not null;

    /// <summary>把正文中的 cid: 内嵌图片替换为 data URI，避免依赖 WebView 的 cid 协议。</summary>
    public static string? InlineCidImages(MimeMessage message, string? html)
    {
        if (string.IsNullOrEmpty(html) || !html.Contains("cid:", StringComparison.OrdinalIgnoreCase))
        {
            return html;
        }

        const long maxImageBytes = 5 * 1024 * 1024;
        const long maxTotalBytes = 10 * 1024 * 1024;
        long total = 0;

        foreach (var part in GetAttachmentParts(message))
        {
            if (part.ContentId is null
                || !string.Equals(part.ContentType.MediaType, "image", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var contentId = part.ContentId.Trim().Trim('<', '>');
            if (string.IsNullOrEmpty(contentId))
            {
                continue;
            }

            var marker = "cid:" + contentId;
            if (!html.Contains(marker, StringComparison.OrdinalIgnoreCase)
                && !html.Contains("cid:" + Uri.EscapeDataString(contentId), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            using var buffer = new MemoryStream();
            part.Content?.DecodeTo(buffer);
            var length = buffer.Length;
            if (length <= 0 || length > maxImageBytes || total + length > maxTotalBytes)
            {
                continue;
            }

            total += length;
            var dataUri = $"data:{part.ContentType.MimeType};base64,{Convert.ToBase64String(buffer.ToArray())}";
            html = html.Replace(marker, dataUri, StringComparison.OrdinalIgnoreCase);
            html = html.Replace(
                "cid:" + Uri.EscapeDataString(contentId),
                dataUri,
                StringComparison.OrdinalIgnoreCase);
        }

        return html;
    }

    public static MailBodyDto ToDto(
        MessageRecord message,
        string? html,
        string? plainText,
        bool truncated,
        IReadOnlyList<AttachmentRecord> attachments,
        bool fromCache = false)
        => new()
        {
            MessageId = message.Id,
            Subject = message.Subject,
            Html = html,
            PlainText = plainText,
            Truncated = truncated,
            FromCache = fromCache,
            Attachments = attachments.Select(attachment => new AttachmentDto
            {
                FileName = attachment.FileName,
                MimeType = attachment.MimeType,
                Size = attachment.Size,
                ContentId = attachment.ContentId,
                IsInline = attachment.IsInline
            }).ToArray(),
            FromName = message.FromName,
            FromAddress = message.FromAddress,
            ToAddresses = MimeConverter.SplitAddresses(message.ToAddresses),
            CcAddresses = MimeConverter.SplitAddresses(message.CcAddresses),
            Date = message.Date,
            RfcMessageId = message.MessageId
        };

    public static string[] SplitAddresses(string value)
        => string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split([';', ','], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static MailFlags ToFlags(MessageFlags flags)
    {
        var result = MailFlags.None;

        if ((flags & MessageFlags.Seen) != 0)
        {
            result |= MailFlags.Seen;
        }

        if ((flags & MessageFlags.Flagged) != 0)
        {
            result |= MailFlags.Flagged;
        }

        if ((flags & MessageFlags.Answered) != 0)
        {
            result |= MailFlags.Answered;
        }

        if ((flags & MessageFlags.Deleted) != 0)
        {
            result |= MailFlags.Deleted;
        }

        if ((flags & MessageFlags.Draft) != 0)
        {
            result |= MailFlags.Draft;
        }

        return result;
    }
}
