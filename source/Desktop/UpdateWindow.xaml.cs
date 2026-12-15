using System;
using System.Diagnostics;
using System.Windows;
using MROToolkit.Update;

using MROToolkit.Desktop.Resources;
using MROToolkit.Desktop.Services;
namespace MROToolkit.Desktop;

public partial class UpdateWindow : Window
{
    private UpdateInfo? _info;
    private bool _useInstaller;

    internal UpdateWindow()
    {
        InitializeComponent();
        VersionText.Text = WpfStrings.UpdateWindow_xaml_Text + WpfBackend.ReleaseVersion;
    }

    private async void UpdateWindow_ContentRendered(object? sender, EventArgs e)
    {
        ContentRendered -= UpdateWindow_ContentRendered;
        UpdateInfo? info = null;
        string failure = WpfStrings.UpdateCheckNoResult;
        try
        {
            info = await UpdateChecker.CheckSourcesAsync(force: true);
        }
        catch (Exception ex)
        {
            failure = WpfStrings.UpdateCheckFailedPrefix + ex.Message;
        }

        if (!IsVisible) return;
        CheckProgress.IsIndeterminate = false;
        CheckProgress.Visibility = Visibility.Collapsed;
        NotesText.Visibility = Visibility.Visible;
        if (info == null)
        {
            HeadingText.Text = WpfStrings.CheckUpdateButton_Content;
            NotesText.Text = failure;
            return;
        }
        ShowResult(info);
    }

    private void ShowResult(UpdateInfo info)
    {
        _info = info;
        Title = WpfStrings.UpdateWindow_xaml_Title + (info.LatestVersion ?? WpfBackend.ReleaseVersion);
        VersionText.Text = WpfStrings.UpdateWindow_xaml_Text + (info.CurrentVersion ?? WpfBackend.ReleaseVersion)
            + "    " + WpfStrings.UpdateLatestVersionLabel + (info.LatestVersion ?? WpfStrings.CommonUnknown)
            + (string.IsNullOrWhiteSpace(info.Channel) ? "" : "    " + WpfStrings.UpdateChannelLabel + info.Channel);
        DateText.Text = string.IsNullOrWhiteSpace(info.ReleaseDate) ? "" : WpfStrings.UpdateReleaseDateLabel + info.ReleaseDate;
        NotesText.Text = string.IsNullOrWhiteSpace(info.Notes) ? WpfStrings.UpdateNoNotes : info.Notes;
        PackageChoiceLabel.Text = WpfStrings.L("下载内容：", "Download: ");
        UpdatePackageChoice.Content = WpfStrings.L("免安装更新包（推荐，就地替换文件）", "Portable update package (replace files in place)");
        InstallerPackageChoice.Content = WpfStrings.L("安装包（setup.exe）", "Installer (setup.exe)");
        LinkButtons.Visibility = Visibility.Visible;
        if (info.UpdateAvailable && info.HasInstallerChoice)
        {
            _useInstaller = MROToolkit.Update.UpdateInstaller.LooksLikeInstallerPackage(info);
            PackageChoicePanel.Visibility = Visibility.Visible;
            UpdatePackageChoice.IsChecked = !_useInstaller;
            InstallerPackageChoice.IsChecked = _useInstaller;
        }
        if (!info.UpdateAvailable)
        {
            // 已是最新：标题不能还写「发现新版本」，但服务器上最新一版的内容照常显示，只是不给下载入口。
            HeadingText.Text = WpfStrings.L("已是最新版本", "You are up to date");
            StatusText.Text = WpfStrings.L("当前版本 ", "Current version ")
                + (info.CurrentVersion ?? WpfBackend.ReleaseVersion)
                + WpfStrings.L(" 已是最新，下面是该版本的更新内容", " is up to date; notes below");
        }
        else
        {
            HeadingText.Text = WpfStrings.L("发现新版本", "New version available");
            DownloadUpdateButton.Visibility = Visibility.Visible;
        }
    }

    /// <summary>当前选中的下载内容：选了安装包就用安装包那份资产，否则用免安装更新包。</summary>
    private UpdateInfo? Selected => _info is { } info && _useInstaller
        ? info with { FileName = info.SetupFileName, DownloadUrl = info.SetupDownloadUrl, Size = info.SetupSize, Sha256 = info.SetupSha256 }
        : _info;

    private void PackageKind_Changed(object sender, RoutedEventArgs e)
    {
        if (InstallerPackageChoice == null)
        {
            return;
        }
        _useInstaller = InstallerPackageChoice.IsChecked == true;
    }

    // 有更新包时直接给更新包；只有安装包时才回退到发布页/安装包。
    private string? Link
    {
        get
        {
            UpdateInfo? selected = Selected;
            return !string.IsNullOrWhiteSpace(selected?.DownloadUrl) ? selected.DownloadUrl : _info?.DownloadPage;
        }
    }

    private void CopyLink_Click(object sender, RoutedEventArgs e)
    {
        string? link = Link;
        if (string.IsNullOrWhiteSpace(link))
        {
            StatusText.Text = WpfStrings.UpdateWindow_xaml_Text_2;
            return;
        }
        try
        {
            Clipboard.SetText(link);
            StatusText.Text = WpfStrings.UpdateWindow_xaml_Text_3;
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.FeedbackWindow_xaml_Text_4 + ex.Message;
        }
    }

    private void OpenLink_Click(object sender, RoutedEventArgs e)
    {
        string? link = Link;
        if (string.IsNullOrWhiteSpace(link))
        {
            StatusText.Text = WpfStrings.UpdateWindow_xaml_Text_4;
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(link) { UseShellExecute = true });
            StatusText.Text = WpfStrings.UpdateWindow_xaml_Text_5;
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.FeedbackWindow_xaml_Text_9 + ex.Message;
        }
    }

    private async void DownloadUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } target) return;
        DownloadUpdateButton.IsEnabled = false;
        try
        {
            if (!MROToolkit.Update.UpdateInstaller.IsDllUpdatePackage(target))
            {
                // setup 包更新：只下载安装器本身。GCU 组件不再随之自动下载，
                // 避免一路多拉几十兆、失败了还把整个更新卡住。
                StatusText.Text = WpfStrings.L("正在下载安装包…", "Downloading installer...");
                var setupProgress = new Progress<int>(p => StatusText.Text = WpfStrings.L("正在下载安装包 ", "Downloading installer ") + p + "%");
                MROToolkit.Update.DownloadResult setupResult = await MROToolkit.Update.UpdateInstaller.DownloadAsync(target, setupProgress);
                if (string.IsNullOrWhiteSpace(setupResult.Path))
                {
                    StatusText.Text = WpfStrings.L("下载失败：", "Download failed: ") + (setupResult.Reason ?? WpfStrings.L("未知错误", "Unknown error"));
                    return;
                }
                MROToolkit.Update.PackageVerification verify = MROToolkit.Update.UpdateInstaller.Verify(setupResult.Path, target);
                if (!verify.Ok)
                {
                    StatusText.Text = verify.Reason;
                    return;
                }
                if (!MROToolkit.Update.UpdateInstaller.StartInstaller(setupResult.Path))
                {
                    StatusText.Text = WpfStrings.L("安装器启动失败", "Failed to start installer");
                    return;
                }
                MROToolkit.Update.UpdateChecker.ResetCache();
                StatusText.Text = WpfStrings.L("安装器已启动，主程序即将退出", "Installer started; the app will exit");
                Application.Current.Shutdown();
                return;
            }
            StatusText.Text = WpfStrings.L("正在下载更新包…", "Downloading update package...");
            var progress = new Progress<int>(p => StatusText.Text = WpfStrings.L("正在下载更新包 ", "Downloading update package ") + p + "%");
            MROToolkit.Update.DownloadResult result = await MROToolkit.Update.UpdateInstaller.DownloadAsync(target, progress);
            if (string.IsNullOrWhiteSpace(result.Path))
            {
                StatusText.Text = WpfStrings.L("下载失败：", "Download failed: ") + (result.Reason ?? WpfStrings.L("未知错误", "Unknown error"));
                return;
            }
            if (!MROToolkit.Update.UpdateInstaller.VerifyDllPackage(result.Path, out string verifyReason))
            {
                StatusText.Text = verifyReason;
                return;
            }
            if (!MROToolkit.Update.UpdateInstaller.PrepareDllUpdater(result.Path, AppContext.BaseDirectory, out string startReason))
            {
                StatusText.Text = startReason;
                return;
            }
            MROToolkit.Update.UpdateChecker.ResetCache();
            StatusText.Text = WpfStrings.L("更新器已启动，主程序即将退出", "Updater started; the app will exit");
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.L("更新失败：", "Update failed: ") + ex.Message;
        }
        finally
        {
            DownloadUpdateButton.IsEnabled = true;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
