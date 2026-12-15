using System;
using System.Diagnostics;
using System.Windows;
using MROToolkit;

using MROToolkit.Desktop.Resources;
namespace MROToolkit.Desktop;

public partial class FeedbackWindow : Window
{
    private readonly OriginalStyleWindow _owner;

    public FeedbackWindow(OriginalStyleWindow owner)
    {
        InitializeComponent();
        _owner = owner;
        VersionText.Text = "MROToolkit " + MROToolkit.Desktop.Services.WpfBackend.ReleaseVersion;
        try
        {
            string model = MROToolkit.Desktop.Services.WpfBackend.Hw?.Capabilities.Model ?? "";
            DeviceText.Text = WpfStrings.FeedbackWindow_xaml_Text + (string.IsNullOrWhiteSpace(model) ? WpfStrings.CommonUnknown : model)
                + "\n" + WpfStrings.FeedbackSystemLabel + Environment.OSVersion.VersionString;
        }
        catch
        {
            DeviceText.Text = WpfStrings.FeedbackWindow_xaml_Text_2 + Environment.OSVersion.VersionString;
        }
    }

    private string BuildInfo()
    {
        string info = "MROToolkit " + MROToolkit.Desktop.Services.WpfBackend.ReleaseVersion + "\n" + DeviceText.Text;
        try
        {
            info += string.Format(WpfStrings.FeedbackGcuLineFormat,
                MROToolkit.Desktop.Services.WpfBackend.MachineGcuConnected ? WpfStrings.FeedbackConnected : WpfStrings.FeedbackDisconnected,
                MROToolkit.Desktop.Services.WpfBackend.MachineIsBaolongda ? WpfStrings.FeedbackYes : WpfStrings.FeedbackNo,
                MROToolkit.Desktop.Services.WpfBackend.MachineIsWujieSmuApu ? WpfStrings.FeedbackYes : WpfStrings.FeedbackNo);
        }
        catch
        {
        }
        return info;
    }

    private void CopyInfo_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(BuildInfo());
            StatusText.Text = WpfStrings.FeedbackWindow_xaml_Text_3;
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.FeedbackWindow_xaml_Text_4 + ex.Message;
        }
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            StatusText.Text = WpfStrings.FeedbackWindow_xaml_Text_5;
            await _owner.ExportDiagnosticPackForFeedbackAsync();
            StatusText.Text = WpfStrings.FeedbackWindow_xaml_Text_6;
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.FeedbackWindow_xaml_Text_7 + ex.Message;
        }
    }

    private void Issues_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://github.com/LiangyuLu-lly/L-Mechrevo/issues") { UseShellExecute = true });
            StatusText.Text = WpfStrings.FeedbackWindow_xaml_Text_8;
        }
        catch (Exception ex)
        {
            StatusText.Text = WpfStrings.FeedbackWindow_xaml_Text_9 + ex.Message;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
