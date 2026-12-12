using Avalonia.Media;

namespace MailDog.UI.Services;

/// <summary>文字的语义角色，用来按主题取色并核对对比度。</summary>
public enum TextRole
{
    Primary,
    Secondary,
    Tertiary,
    Disabled
}

/// <summary>
/// 主题文字的唯一定义处：视图令牌（Themes/Tokens.axaml）和运行期调色板
/// （MainWindow.ApplyPalette）都取这里的值，避免两处各写一套十六进制。
/// 取值按 WCAG 2.1 相对亮度算过：正文 ≥ 7:1，次级/三级 ≥ 4.5:1，禁用态 ≥ 2.5:1。
/// </summary>
public static class ThemeContrast
{
    public static readonly Color LightPrimary = Color.Parse("#1B1B1B");
    public static readonly Color LightSecondary = Color.Parse("#5A5A5A");
    public static readonly Color LightTertiary = Color.Parse("#6E6E6E");
    public static readonly Color LightDisabled = Color.Parse("#9C9C9C");

    public static readonly Color DarkPrimary = Color.Parse("#FFFFFF");
    public static readonly Color DarkSecondary = Color.Parse("#C7C7C7");
    public static readonly Color DarkTertiary = Color.Parse("#9A9A9A");
    public static readonly Color DarkDisabled = Color.Parse("#7A7A7A");

    /// <summary>文字落上去的两块底：侧栏用 Pane，设置页与窗口底色用 Window。</summary>
    public static readonly Color LightSurfaceWindow = Color.Parse("#F3F3F3");
    public static readonly Color LightSurfacePane = Color.Parse("#FFFFFF");
    public static readonly Color DarkSurfaceWindow = Color.Parse("#202020");
    public static readonly Color DarkSurfacePane = Color.Parse("#272727");

    public static Color Text(TextRole role, bool dark) => role switch
    {
        TextRole.Primary => dark ? DarkPrimary : LightPrimary,
        TextRole.Secondary => dark ? DarkSecondary : LightSecondary,
        TextRole.Tertiary => dark ? DarkTertiary : LightTertiary,
        _ => dark ? DarkDisabled : LightDisabled
    };

    public static Color Surface(bool dark, bool pane)
        => dark
            ? (pane ? DarkSurfacePane : DarkSurfaceWindow)
            : (pane ? LightSurfacePane : LightSurfaceWindow);

    /// <summary>WCAG 2.1 相对亮度。</summary>
    public static double RelativeLuminance(Color color)
    {
        static double Channel(byte value)
        {
            var c = value / 255d;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(color.R)) + (0.7152 * Channel(color.G)) + (0.0722 * Channel(color.B));
    }

    /// <summary>WCAG 对比度，1~21。半透明前景先按不透明算，透明档由 ApplyPalette 再往正文色拉。</summary>
    public static double ContrastRatio(Color foreground, Color background)
    {
        var a = RelativeLuminance(foreground);
        var b = RelativeLuminance(background);
        var lighter = Math.Max(a, b);
        var darker = Math.Min(a, b);

        return (lighter + 0.05) / (darker + 0.05);
    }
}
