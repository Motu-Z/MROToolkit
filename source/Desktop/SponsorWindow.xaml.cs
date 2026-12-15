using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using MROToolkit.Desktop.Resources;
using MROToolkit.Update;

namespace MROToolkit.Desktop;

public partial class SponsorWindow : Window
{
    public SponsorWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ApplyDarkTitleBar();
    }

    private void OpenProject_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(UpdateChecker.RepositoryUrl) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[sponsor] " + ex.Message);
            ToastService.Show(WpfStrings.L("无法打开项目地址", "Could not open the project page"));
        }
    }

    private void ApplyDarkTitleBar()
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0)
        {
            return;
        }
        int enabled = 1;
        DwmSetWindowAttribute(hwnd, 20, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);
}
