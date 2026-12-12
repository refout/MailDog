using MailDog.UI.Services;

namespace MailDog.UI.Tests;

/// <summary>工具页 CLI 状态：装没装、版本对不对、按钮该出哪一个。</summary>
public sealed class CliInstallStatusTests
{
    [Theory]
    [InlineData("0.3.20.0", "0.3.20")]
    [InlineData("0.3.20", "0.3.20")]
    [InlineData(" 0.3.20.0 ", "0.3.20")]
    [InlineData("1.2.3.4.5", "1.2.3")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void NormalizeFileVersionKeepsThreeSegments(string? raw, string expected)
    {
        Assert.Equal(expected, CliInstallStatus.NormalizeFileVersion(raw));
    }

    [Fact]
    public void MissingFilesAreNotInstalledEvenWhenVersionGiven()
    {
        Assert.Equal(
            CliInstallPhase.NotInstalled,
            CliInstallStatus.Evaluate(installed: false, "0.3.20", "0.3.20"));
    }

    [Fact]
    public void InstalledWithUnreadableVersionCountsAsOutdated()
    {
        Assert.Equal(CliInstallPhase.Outdated, CliInstallStatus.Evaluate(true, string.Empty, "0.3.20"));
        Assert.Equal(CliInstallPhase.Outdated, CliInstallStatus.Evaluate(true, null, "0.3.20"));
        Assert.Equal(CliInstallPhase.Outdated, CliInstallStatus.Evaluate(true, "   ", "0.3.20"));
    }

    [Theory]
    [InlineData("0.3.20", "0.3.20")]
    [InlineData(" 0.3.20 ", "0.3.20")]
    [InlineData("0.3.20", "0.3.21")]
    [InlineData("0.3.15", "0.3.20")]
    public void OnlyMatchingVersionIsCurrent(string installed, string app)
    {
        var expected = installed.Trim() == app ? CliInstallPhase.Current : CliInstallPhase.Outdated;

        Assert.Equal(expected, CliInstallStatus.Evaluate(true, installed, app));
    }

    [Theory]
    [InlineData(CliInstallPhase.NotInstalled, "", "未安装")]
    [InlineData(CliInstallPhase.NotInstalled, "0.3.20", "未安装")]
    [InlineData(CliInstallPhase.Outdated, "", "版本未知")]
    [InlineData(CliInstallPhase.Current, "0.3.20", "0.3.20")]
    [InlineData(CliInstallPhase.Outdated, "0.3.15", "0.3.15")]
    public void VersionTextFollowsPhase(CliInstallPhase phase, string version, string expected)
    {
        Assert.Equal(expected, CliInstallStatus.VersionText(phase, version));
    }

    [Fact]
    public void UpdateButtonTextNamesTargetVersion()
    {
        Assert.Equal("更新到 0.3.21", CliInstallStatus.UpdateButtonText("0.3.21"));
    }
}
