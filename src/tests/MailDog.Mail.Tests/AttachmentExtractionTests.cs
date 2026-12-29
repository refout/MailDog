using MailDog.Mail.Mime;
using MimeKit;

namespace MailDog.Mail.Tests;

public sealed class AttachmentExtractionTests
{
    [Fact]
    public void InlineAlternativeBodiesAreNotAttachments()
    {
        var message = Load("""
            From: Apple <no_reply@example.com>
            To: user@example.com
            Subject: Receipt
            MIME-Version: 1.0
            Content-Type: multipart/alternative; boundary="alt"

            --alt
            Content-Type: text/plain; charset=utf-8
            Content-Disposition: inline

            Receipt plain text
            --alt
            Content-Type: text/html; charset=utf-8
            Content-Disposition: inline

            <html><body>Receipt HTML</body></html>
            --alt--
            """);

        var body = MimeConverter.ExtractBody(message);

        Assert.Equal("Receipt plain text", body.PlainText?.Trim());
        Assert.Contains("Receipt HTML", body.Html);
        Assert.Empty(body.Attachments);
    }

    [Fact]
    public void NamedAndUnnamedAttachmentsAreKeptInOrder()
    {
        var message = Load("""
            From: sender@example.com
            To: user@example.com
            Subject: Files
            MIME-Version: 1.0
            Content-Type: multipart/mixed; boundary="mix"

            --mix
            Content-Type: text/plain; charset=utf-8

            See attached.
            --mix
            Content-Type: application/pdf; name="report.pdf"
            Content-Disposition: attachment; filename="report.pdf"
            Content-Transfer-Encoding: base64

            JVBERi0xLjQ=
            --mix
            Content-Type: application/octet-stream
            Content-Disposition: attachment
            Content-Transfer-Encoding: base64

            AQIDBA==
            --mix--
            """);

        var body = MimeConverter.ExtractBody(message);

        Assert.Collection(
            body.Attachments,
            attachment =>
            {
                Assert.Equal("report.pdf", attachment.FileName);
                Assert.Equal("application/pdf", attachment.MimeType);
                Assert.False(attachment.IsInline);
            },
            attachment =>
            {
                Assert.Equal("未命名附件-2.bin", attachment.FileName);
                Assert.Equal("application/octet-stream", attachment.MimeType);
                Assert.False(attachment.IsInline);
            });
        Assert.NotNull(MimeConverter.FindAttachment(message, 0));
        Assert.Equal("report.pdf", MimeConverter.FindAttachment(message, 0)?.FileName);
    }

    [Fact]
    public void CidInlineImageRemainsAnAttachmentButHtmlBodyDoesNot()
    {
        var message = Load("""
            From: sender@example.com
            To: user@example.com
            Subject: Inline image
            MIME-Version: 1.0
            Content-Type: multipart/related; boundary="rel"

            --rel
            Content-Type: text/html; charset=utf-8
            Content-Disposition: inline

            <html><body><img src="cid:logo@example"></body></html>
            --rel
            Content-Type: image/png
            Content-ID: <logo@example>
            Content-Disposition: inline
            Content-Transfer-Encoding: base64

            iVBORw0KGgo=
            --rel--
            """);

        var body = MimeConverter.ExtractBody(message);

        var attachment = Assert.Single(body.Attachments);
        Assert.Equal("image/png", attachment.MimeType);
        Assert.Equal("logo@example", attachment.ContentId);
        Assert.True(attachment.IsInline);
        Assert.EndsWith(".png", attachment.FileName, StringComparison.Ordinal);
    }

    private static MimeMessage Load(string raw)
    {
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(raw));
        return MimeMessage.Load(stream);
    }
}