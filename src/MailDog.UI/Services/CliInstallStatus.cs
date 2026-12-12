namespace MailDog.UI.Services;

/// <summary>工具页里 CLI 的安装状态；判定只吃字符串和布尔值，不碰文件系统，方便单测。</summary>
public enum CliInstallPhase
{
    /// <summary>三样文件不全，按未安装处理。</summary>
    NotInstalled,

    /// <summary>装好了但版本读不到，或者和客户端版本对不上。</summary>
    Outdated,

    /// <summary>装好了，版本与客户端一致。</summary>
    Current
}

/// <summary>CLI 版本与界面文案的统一口径。</summary>
public static class CliInstallStatus
{
    /// <summary>文件版本是四段（0.3.20.0），界面和客户端版本号一样只留三段。</summary>
    public static string NormalizeFileVersion(string? fileVersion)
    {
        if (string.IsNullOrWhiteSpace(fileVersion))
        {
            return string.Empty;
        }

        var trimmed = fileVersion.Trim();
        var parts = trimmed.Split('.');

        return parts.Length > 3 ? string.Join('.', parts[..3]) : trimmed;
    }

    /// <summary>文件版本读不到也按可更新处理：宁可让用户重装一次，也别把旧版当最新。</summary>
    public static CliInstallPhase Evaluate(bool installed, string? installedVersion, string appVersion)
    {
        if (!installed)
        {
            return CliInstallPhase.NotInstalled;
        }

        if (string.IsNullOrWhiteSpace(installedVersion))
        {
            return CliInstallPhase.Outdated;
        }

        return string.Equals(installedVersion.Trim(), (appVersion ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)
            ? CliInstallPhase.Current
            : CliInstallPhase.Outdated;
    }

    public static string VersionText(CliInstallPhase phase, string? installedVersion)
    {
        if (phase == CliInstallPhase.NotInstalled)
        {
            return "未安装";
        }

        return string.IsNullOrWhiteSpace(installedVersion) ? "版本未知" : installedVersion.Trim();
    }

    public static string UpdateButtonText(string appVersion) => $"更新到 {appVersion}";
}
