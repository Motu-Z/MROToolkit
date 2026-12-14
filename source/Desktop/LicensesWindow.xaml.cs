using System.Diagnostics;
using System.IO;
using System.Windows;

using MROToolkit.Desktop.Resources;
namespace MROToolkit.Desktop;

public partial class LicensesWindow : Window
{
    public LicensesWindow()
    {
        InitializeComponent();
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string folder = Path.Combine(AppContext.BaseDirectory, "LICENSES");
            if (Directory.Exists(folder))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true });
            }
            else
            {
                MessageBox.Show(this, WpfStrings.LicensesWindow_xaml_MessageBoxShowthis, "MROToolkit", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (System.Exception ex)
        {
            MessageBox.Show(this, WpfStrings.LicensesWindow_xaml_MessageBoxShowthis_2 + ex.Message, "MROToolkit", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
