using MailDog.UI.Services;

namespace MailDog.UI.Tests;

/// <summary>主题可读性：文字色对各自的底色必须过 WCAG 门槛，避免浅色主题下灰得看不清。</summary>
public sealed class ThemeContrastTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PrimaryTextMeetsAaaOnBothSurfaces(bool dark)
    {
        var primary = ThemeContrast.Text(TextRole.Primary, dark);

        Assert.True(ThemeContrast.ContrastRatio(primary, ThemeContrast.Surface(dark, pane: false)) >= 7d);
        Assert.True(ThemeContrast.ContrastRatio(primary, ThemeContrast.Surface(dark, pane: true)) >= 7d);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SecondaryAndTertiaryTextMeetAaOnBothSurfaces(bool dark)
    {
        foreach (var role in new[] { TextRole.Secondary, TextRole.Tertiary })
        {
            var color = ThemeContrast.Text(role, dark);

            Assert.True(
                ThemeContrast.ContrastRatio(color, ThemeContrast.Surface(dark, pane: false)) >= 4.5d,
                $"{role} on window surface");
            Assert.True(
                ThemeContrast.ContrastRatio(color, ThemeContrast.Surface(dark, pane: true)) >= 4.5d,
                $"{role} on pane surface");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisabledTextStaysVisibleButNotCompeting(bool dark)
    {
        var disabled = ThemeContrast.Text(TextRole.Disabled, dark);

        Assert.True(ThemeContrast.ContrastRatio(disabled, ThemeContrast.Surface(dark, pane: true)) >= 2.5d);
    }

    [Fact]
    public void ContrastRatioIsSymmetricAndBounded()
    {
        var white = Avalonia.Media.Colors.White;
        var black = Avalonia.Media.Colors.Black;

        Assert.Equal(21d, ThemeContrast.ContrastRatio(white, black), 1);
        Assert.Equal(1d, ThemeContrast.ContrastRatio(white, white), 4);
        Assert.Equal(
            ThemeContrast.ContrastRatio(white, black),
            ThemeContrast.ContrastRatio(black, white),
            4);
    }

    [Fact]
    public void LighterTextIsPreferredInDarkTheme()
    {
        Assert.True(
            ThemeContrast.RelativeLuminance(ThemeContrast.Text(TextRole.Primary, dark: true))
            > ThemeContrast.RelativeLuminance(ThemeContrast.Text(TextRole.Tertiary, dark: true)));
    }
}
