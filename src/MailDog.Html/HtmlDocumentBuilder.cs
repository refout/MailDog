using System.Text;

namespace MailDog.Html;

/// <summary>把净化后的片段包装成完整文档，并注入 CSP、viewport 与基础排版样式。</summary>
public sealed class HtmlDocumentBuilder
{
    private const string LightCss = """
        :root { color-scheme: light; }
        *, *::before, *::after { box-sizing: border-box !important; }
        html, body { max-width: 100%; overflow-x: hidden; }
        html { overflow-y: auto; scrollbar-gutter: stable; }
        body {
          margin: 0; padding: 16px;
          font-family: "Segoe UI", "Microsoft YaHei UI", "PingFang SC", "Noto Sans SC", sans-serif;
          font-size: 14px; line-height: 1.65;
          color: #1b1b1b; background: #ffffff;
          word-wrap: break-word; overflow-wrap: anywhere;
        }
        .maildog-mail {
          box-sizing: border-box; width: 100%;
          max-width: 900px; margin: 0 auto; padding: 24px;
          background: #ffffff; color: #1b1b1b;
          border-radius: 10px;
        }
        .maildog-mail a { color: #0f6cbd; }
        .maildog-mail pre { background: #f6f6f6; color: #1b1b1b; }
        a { color: #0f6cbd; text-decoration: none; }
        a:hover { text-decoration: underline; }
        img { max-width: 100% !important; height: auto !important; }
        table { width: 100% !important; max-width: 100% !important; table-layout: auto !important; }
        td, th { width: auto !important; max-width: 100% !important; }
        blockquote { margin: 12px 0; padding: 4px 16px; border-left: 3px solid #d0d0d0; color: #5c5c5c; }
        pre, code { font-family: "Cascadia Mono", Consolas, monospace; font-size: 13px; }
        pre { padding: 12px; background: #f6f6f6; border-radius: 6px; overflow-x: auto; }
        h1, h2, h3, h4, h5, h6 { line-height: 1.3; margin: 20px 0 8px; }
        h1 { font-size: 24px; } h2 { font-size: 20px; } h3 { font-size: 17px; }
        p { margin: 0 0 12px; }
        hr { border: 0; border-top: 1px solid #e0e0e0; margin: 20px 0; }
        ::-webkit-scrollbar { width: 10px; height: 10px; }
        ::-webkit-scrollbar-track { background: transparent; }
        ::-webkit-scrollbar-button { display: none; width: 0; height: 0; }
        ::-webkit-scrollbar-corner { background: transparent; }
        ::-webkit-scrollbar-thumb {
          background: rgba(0, 0, 0, 0.26);
          border: 2px solid transparent;
          border-radius: 4px;
          background-clip: content-box;
        }
        ::-webkit-scrollbar-thumb:hover { background: rgba(0, 0, 0, 0.42); background-clip: content-box; }
        @media (max-width: 560px) {
          body { padding: 8px; }
          .maildog-mail { padding: 14px; border-radius: 6px; }
        }
        """;

    private const string DarkCss = """
        :root { color-scheme: dark; }
        *, *::before, *::after { box-sizing: border-box !important; }
        html, body { max-width: 100%; overflow-x: hidden; }
        html { overflow-y: auto; scrollbar-gutter: stable; }
        body {
          margin: 0; padding: 16px;
          font-family: "Segoe UI", "Microsoft YaHei UI", "PingFang SC", "Noto Sans SC", sans-serif;
          font-size: 14px; line-height: 1.65;
          color: #e8e8e8; background: #202020;
          word-wrap: break-word; overflow-wrap: anywhere;
        }
        /* 邮件正文大多是白底黑字的固定排版，整块反相后再把图片反回来，
           这样正文里写死的颜色、背景、表格在暗色下也能保持可读。
           反相会把邮件里的大片白底压成纯黑，与主题底色脱节；所以卡片再叠一层
           lighten 混合，让比阅读区底色更暗的像素（包括白底反出来的黑）落回主题色。 */
        .maildog-mail {
          box-sizing: border-box; width: 100%;
          max-width: 900px; margin: 0 auto; padding: 24px;
          background: __MAILDOG_CARD_BG__; color: #1b1b1b;
          border-radius: 10px;
          filter: invert(1) hue-rotate(180deg);
          mix-blend-mode: lighten;
        }
        .maildog-mail img,
        .maildog-mail video,
        .maildog-mail canvas,
        .maildog-mail svg {
          filter: invert(1) hue-rotate(180deg);
        }
        .maildog-mail img { opacity: 0.92; }
        .maildog-mail a { color: #0f6cbd; }
        .maildog-mail pre { background: __MAILDOG_PRE_BG__; color: #1b1b1b; }
        a { color: #7cc0ff; text-decoration: none; }
        a:hover { text-decoration: underline; }
        img { max-width: 100% !important; height: auto !important; }
        table { width: 100% !important; max-width: 100% !important; table-layout: auto !important; }
        td, th { width: auto !important; max-width: 100% !important; }
        blockquote { margin: 12px 0; padding: 4px 16px; border-left: 3px solid #d0d0d0; color: #5c5c5c; }
        pre, code { font-family: "Cascadia Mono", Consolas, monospace; font-size: 13px; }
        pre { padding: 12px; background: #f6f6f6; border-radius: 6px; overflow-x: auto; }
        h1, h2, h3, h4, h5, h6 { line-height: 1.3; margin: 20px 0 8px; }
        h1 { font-size: 24px; } h2 { font-size: 20px; } h3 { font-size: 17px; }
        p { margin: 0 0 12px; }
        hr { border: 0; border-top: 1px solid #e0e0e0; margin: 20px 0; }
        ::-webkit-scrollbar { width: 10px; height: 10px; }
        ::-webkit-scrollbar-track { background: transparent; }
        ::-webkit-scrollbar-button { display: none; width: 0; height: 0; }
        ::-webkit-scrollbar-corner { background: transparent; }
        ::-webkit-scrollbar-thumb {
          background: rgba(255, 255, 255, 0.28);
          border: 2px solid transparent;
          border-radius: 4px;
          background-clip: content-box;
        }
        ::-webkit-scrollbar-thumb:hover { background: rgba(255, 255, 255, 0.46); background-clip: content-box; }
        @media (max-width: 560px) {
          body { padding: 8px; }
          .maildog-mail { padding: 14px; border-radius: 6px; }
        }
        """;

    public string Build(
        string sanitizedHtml,
        bool darkMode,
        bool allowRemoteImages,
        string? bodyBackground = null,
        string? extraCss = null)
    {
        var imageSource = allowRemoteImages ? "https: data:" : "data:";
        var css = darkMode ? BuildDarkCss(bodyBackground) : LightCss;

        var builder = new StringBuilder(sanitizedHtml.Length + css.Length + 1024);
        builder.Append("<!doctype html><html><head><meta charset=\"utf-8\">")
            .Append("<meta http-equiv=\"Content-Security-Policy\" content=\"")
            .Append("default-src 'none'; ")
            .Append("img-src ").Append(imageSource).Append("; ")
            .Append("style-src 'unsafe-inline'; ")
            .Append("script-src 'none'; object-src 'none'; frame-src 'none'; ")
            .Append("connect-src 'none'; form-action 'none'; base-uri 'none'\">")
            .Append("<meta name=\"referrer\" content=\"no-referrer\">")
            .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">")
            .Append("<style>").Append(css).Append(extraCss ?? string.Empty).Append("</style>")
            .Append("</head><body");

        if (!string.IsNullOrWhiteSpace(bodyBackground))
        {
            // 让正文背景与应用阅读区一致，避免 WebView 出现一块突兀的白色/黑色区域。
            builder.Append(" style=\"background:").Append(bodyBackground).Append('"');
        }

        builder.Append('>')
            .Append("<div class=\"maildog-mail\">")
            .Append(sanitizedHtml)
            .Append("</div></body></html>");

        return builder.ToString();
    }

    /// <summary>
    /// 暗色下正文整块反相，所以卡片的“显示色”是写入色经过 invert + hue-rotate(180deg) 的结果。
    /// 这里先把目标色过一次色相旋转再取补色，滤镜跑完后正好落回目标色，
    /// 卡片就不会永远是纯黑，而是和主题底色同色、只亮一点点做层次。
    /// </summary>
    private static string BuildDarkCss(string? bodyBackground)
    {
        var (r, g, b) = ParseHex(bodyBackground) ?? (0x20, 0x20, 0x20);
        var cardTarget = (Shift(r, 6), Shift(g, 6), Shift(b, 6));
        var preTarget = (Shift(r, 8), Shift(g, 8), Shift(b, 8));

        return DarkCss
            .Replace("__MAILDOG_CARD_BG__", ToHex(FilterPreImage(cardTarget)))
            .Replace("__MAILDOG_PRE_BG__", ToHex(FilterPreImage(preTarget)));
    }

    /// <summary>CSS 滤镜 hue-rotate(180deg) 在 sRGB 分量上的矩阵（cos=-1、sin=0），自逆。</summary>
    private static (double R, double G, double B) HueRotate180(double r, double g, double b)
        => (
            -0.574 * r + 1.430 * g + 0.144 * b,
            0.426 * r + 0.430 * g + 0.144 * b,
            0.426 * r + 1.430 * g - 0.856 * b);

    /// <summary>求滤镜输入色：invert(hue-rotate(180°, 目标色))。</summary>
    private static (byte R, byte G, byte B) FilterPreImage((byte R, byte G, byte B) target)
    {
        var rotated = HueRotate180(target.R / 255.0, target.G / 255.0, target.B / 255.0);
        return (
            (byte)Math.Clamp((int)Math.Round(255 - rotated.R * 255), 0, 255),
            (byte)Math.Clamp((int)Math.Round(255 - rotated.G * 255), 0, 255),
            (byte)Math.Clamp((int)Math.Round(255 - rotated.B * 255), 0, 255));
    }

    private static (byte R, byte G, byte B)? ParseHex(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var hex = value.Trim().TrimStart('#');
        if (hex.Length != 6)
        {
            return null;
        }

        try
        {
            return (
                Convert.ToByte(hex.Substring(0, 2), 16),
                Convert.ToByte(hex.Substring(2, 2), 16),
                Convert.ToByte(hex.Substring(4, 2), 16));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static byte Shift(byte value, int delta)
        => (byte)Math.Clamp(value + delta, 0, 255);

    private static string ToHex((byte R, byte G, byte B) color)
        => $"#{color.R:X2}{color.G:X2}{color.B:X2}";
}
