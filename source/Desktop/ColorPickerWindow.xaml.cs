using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

using MROToolkit.Desktop.Resources;
namespace MROToolkit.Desktop;

public partial class ColorPickerWindow : Window
{
    internal static IReadOnlyList<System.Drawing.Color> PresetColors { get; } =
        Array.AsReadOnly(LightChannelSettings.ManualPalette
            .Select(System.Drawing.Color.FromArgb).ToArray());

    public System.Drawing.Color? Result { get; private set; }

    public int? PresetIndex { get; private set; }

    public ColorPickerWindow(System.Drawing.Color initial)
    {
        InitializeComponent();
        for (int i = 0; i < PresetColors.Count; i++)
        {
            System.Drawing.Color color = PresetColors[i];
            int index = i;
            Button button = new()
            {
                Height = 28,
                Margin = new Thickness(3),
                Padding = new Thickness(0),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(
                    color.A, color.R, color.G, color.B)),
                ToolTip = $"#{color.R:X2}{color.G:X2}{color.B:X2}"
            };
            button.Click += (_, _) =>
            {
                Result = PresetColors[index];
                PresetIndex = index + 1;
                DialogResult = true;
            };
            PresetGrid.Children.Add(button);
        }
        StatusText.Text = WpfStrings.L("当前 ", "Current ") + $"#{initial.R:X2}{initial.G:X2}{initial.B:X2}";
    }

    internal static System.Drawing.Color? ChooseCustomColor(Window? owner, System.Drawing.Color initial)
    {
        using System.Windows.Forms.ColorDialog dialog = new()
        {
            FullOpen = true,
            Color = initial
        };
        System.Windows.Forms.DialogResult result = owner is { IsVisible: true }
            ? dialog.ShowDialog(new WindowOwner(owner))
            : dialog.ShowDialog();
        return result == System.Windows.Forms.DialogResult.OK ? dialog.Color : null;
    }

    private void Custom_Click(object sender, RoutedEventArgs e)
    {
        if (ChooseCustomColor(this, Result ?? System.Drawing.Color.White) is System.Drawing.Color color)
        {
            Result = color;
            PresetIndex = null;
            DialogResult = true;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private sealed class WindowOwner(Window window) : System.Windows.Forms.IWin32Window
    {
        public nint Handle => new WindowInteropHelper(window).Handle;
    }
}
