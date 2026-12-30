using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Mail;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FluentIcons.Common;
using MailDog.Contracts.Dto;
using MailDog.Contracts.Ipc;
using MailDog.Contracts.Messages;
using MailDog.Contracts.Platform;
using MailDog.Html;
using MailDog.UI.Services;
using MailDog.UI.Views;

namespace MailDog.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    [RelayCommand]
    private async Task ExportDiagnosticsAsync()
    {
        if (IsExportingDiagnostics)
        {
            return;
        }

        var window = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)
            ?.MainWindow;

        if (window is null)
        {
            return;
        }

        var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出 MailDog 诊断包",
            SuggestedFileName = $"MailDog-diagnostics-{DateTime.Now:yyyyMMdd-HHmm}.zip",
            ShowOverwritePrompt = true
        });

        var path = file?.TryGetLocalPath();

        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        IsExportingDiagnostics = true;
        DiagnosticsStatus = "正在整理诊断包…";

        try
        {
            AccountHealthDto[] health = [];

            if (_engine.IsConnected)
            {
                try
                {
                    health = (await _engine.RequestAsync<AccountHealthResponse>(
                        IpcMessageTypes.GetAccountHealth,
                        new GetAccountHealthRequest()).ConfigureAwait(true)).Items;
                }
                catch
                {
                    // 健康快照取不到时仍然导出日志与配置。
                }
            }

            var accounts = Accounts
                .Select(account => new DiagnosticsExporter.AccountSnapshot(
                    account.Id,
                    account.Email,
                    account.DisplayName,
                    account.StatusText))
                .ToArray();

            var settings = BuildSettings();

            await Task.Run(() => DiagnosticsExporter.Export(
                path,
                AppVersion,
                settings,
                accounts,
                health)).ConfigureAwait(true);

            DiagnosticsStatus = $"已导出 {Path.GetFileName(path)}";
        }
        catch (Exception exception)
        {
            DiagnosticsStatus = $"导出失败：{GetErrorMessage(exception)}";
        }
        finally
        {
            IsExportingDiagnostics = false;
        }
    }

    [RelayCommand]
    private async Task DownloadCliAsync()
    {
        if (IsDownloadingCli)
        {
            return;
        }

        var bundle = CliBundle.Find();

        if (bundle is null)
        {
            CliDownloadStatus = "当前构建没有附带 CLI 包，请使用发布版安装包。";
            return;
        }

        IsDownloadingCli = true;
        CliDownloadStatus = "正在下载并解压到安装目录…";

        var destination = CliBundle.DownloadPath(AppContext.BaseDirectory, AppVersion);

        try
        {
            await Task.Run(() => File.Copy(bundle, destination, true)).ConfigureAwait(true);

            try
            {
                await Task.Run(() => CliBundle.Extract(destination, AppContext.BaseDirectory)).ConfigureAwait(true);
            }
            catch (Exception exception)
            {
                CliDownloadStatus = $"已下载，但解压失败：{GetErrorMessage(exception)}；压缩包保留在 {destination}";
                RefreshCliState();
                return;
            }

            try
            {
                File.Delete(destination);
            }
            catch
            {
                // 解压成功后压缩包删不掉就留着；下次下载会覆盖。
            }

            CliCopyStatus = string.Empty;
            RefreshCliState();

            var installed = CliInstalledVersion.Length == 0 ? "版本未知" : $"{CliInstalledVersion} 版";
            CliDownloadStatus = CliUpdateAvailable
                // 本地开发装的 CLI 包可能比客户端旧；解压后仍然不是最新，就直说，别让用户以为更新失败。
                ? $"已解压 CLI（{installed}），但安装目录里的 CLI 包还是旧的，需要随发布版安装包一起更新。"
                : $"已安装 CLI（{installed}）：{ProductPaths.CliExecutableName}、{(OperatingSystem.IsWindows() ? "maildog.cmd" : "maildog")}、maildog-cli/";
        }
        catch (Exception exception)
        {
            CliDownloadStatus = $"下载失败：{GetErrorMessage(exception)}";
        }
        finally
        {
            IsDownloadingCli = false;
        }
    }

    /// <summary>打开安装目录，方便用户自己查看 CLI 和 Skill 文件。</summary>
    [RelayCommand]
    private void OpenCliFolder() => OpenDirectory(AppContext.BaseDirectory, "安装目录");

    /// <summary>打开 logs 目录，调用记录和原始 JSON 都在这里。</summary>
    [RelayCommand]
    private void OpenCliLogsFolder()
        => OpenDirectory(Path.Combine(ProductPaths.DataDirectory, "logs"), "日志目录");

    private void OpenDirectory(string path, string label)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception exception)
        {
            CliDownloadStatus = $"打开{label}失败：{GetErrorMessage(exception)}";
        }
    }

    [RelayCommand]
    private async Task RefreshAccountHealthAsync()
    {
        if (!_engine.IsConnected)
        {
            AccountHealthStatus = "后台尚未连接。";
            return;
        }

        try
        {
            var response = await _engine.RequestAsync<AccountHealthResponse>(
                IpcMessageTypes.GetAccountHealth,
                new GetAccountHealthRequest()).ConfigureAwait(true);

            AccountHealth.Clear();

            foreach (var item in response.Items)
            {
                AccountHealth.Add(new AccountHealthViewModel(item));
            }

            HasAccountHealth = AccountHealth.Count > 0;
            AccountHealthStatus = HasAccountHealth ? string.Empty : "还没有账户。";
        }
        catch (Exception exception)
        {
            AccountHealthStatus = $"读取失败：{GetErrorMessage(exception)}";
        }
    }

}
