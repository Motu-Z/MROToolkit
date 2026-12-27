using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MROToolkit.Desktop;

public partial class CustomColorDialogWindow : Window
{
    private bool _syncing;
    public System.Drawing.Color? Result { get; private set; }

    public CustomColorDialogWindow(System.Drawing.Color initial)
    {
        InitializeComponent();
        SetColor(initial);
    }

    private void SetColor(System.Drawing.Color color)
    {
        _syncing = true;
        RedSlider.Value = color.R;
        GreenSlider.Value = color.G;
        BlueSlider.Value = color.B;
        HexBox.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        _syncing = false;
        UpdatePreview(color);
    }

    private System.Drawing.Color CurrentColor() => System.Drawing.Color.FromArgb(
        Math.Clamp((int)Math.Round(RedSlider.Value), 0, 255),
        Math.Clamp((int)Math.Round(GreenSlider.Value), 0, 255),
        Math.Clamp((int)Math.Round(BlueSlider.Value), 0, 255));

    private void UpdatePreview(System.Drawing.Color color)
    {
        Preview.Background = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B));
    }

    private void Channel_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing) return;
        System.Drawing.Color color = CurrentColor();
        _syncing = true;
        HexBox.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        _syncing = false;
        UpdatePreview(color);
    }

    private void HexBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncing) return;
        string text = HexBox.Text.Trim();
        if (text.StartsWith("#", StringComparison.Ordinal)) text = text[1..];
        if (text.Length != 6 || !int.TryParse(text, System.Globalization.NumberStyles.HexNumber, null, out int value)) return;
        SetColor(System.Drawing.Color.FromArgb((value >> 16) & 255, (value >> 8) & 255, value & 255));
    }

    private void Accept_Click(object sender, RoutedEventArgs e)
    {
        Result = CurrentColor();
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
