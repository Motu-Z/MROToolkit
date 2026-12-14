using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MROToolkit.Desktop.Services;
using DrawingColor = System.Drawing.Color;

namespace MROToolkit.Desktop;

public partial class KeyboardWelcomeWindow : Window
{
    private readonly FirmwareWelcomeEditor _editor = new();
    private bool _busy;

    public KeyboardWelcomeWindow()
    {
        InitializeComponent();
        EffectChoice.ItemsSource = FirmwareWelcomeEditor.Effects;
        EffectChoice.DisplayMemberPath = nameof(FirmwareWelcomeOption.Name);
        SpeedChoice.ItemsSource = new[] { "0", "1", "2", "3", "4" };
        LightChoice.ItemsSource = new[] { "关灯", "1 档", "2 档", "3 档", "4 档" };
        foreach (string direction in new[] { "默认", "从左到右", "从右到左", "从下到上", "从上到下" })
            DirectionChoice.Items.Add(new ComboBoxItem { Content = direction });

        ModeChoice.SelectedIndex = 0;
        EnabledSwitch.Checked += (_, _) => UpdateControls();
        EnabledSwitch.Unchecked += (_, _) => UpdateControls();
        EffectChoice.SelectionChanged += (_, _) => UpdateControls();
        ColorModeChoice.SelectionChanged += (_, _) => UpdateControls();
        Loaded += async (_, _) => await ReadAsync();
        Closing += (_, e) => e.Cancel = _busy;
        UpdateControls();
    }

    internal static void Open(FrameworkElement source)
    {
        var editor = new KeyboardWelcomeWindow();
        if (GetWindow(source) is { IsVisible: true } owner)
            editor.Owner = owner;
        editor.ShowDialog();
    }

    private FirmwareWelcomeOption? SelectedEffect => EffectChoice.SelectedItem as FirmwareWelcomeOption;

    private void UpdateControls()
    {
        bool ready = !_busy && _editor.CanWrite;
        bool enabled = EnabledSwitch.IsChecked == true;
        EnabledSwitch.IsEnabled = ready;
        Options.IsEnabled = ready && enabled;
        ReadButton.IsEnabled = !_busy;
        WriteButton.IsEnabled = ready && (!enabled || SelectedEffect != null);

        var effect = SelectedEffect;
        int directions = effect?.DirectionCount ?? 0;
        SpeedChoice.IsEnabled = effect?.HasSpeed == true;
        LightChoice.IsEnabled = effect != null;
        DirectionChoice.IsEnabled = directions > 0;
        ModeChoice.IsEnabled = effect != null;
        for (int i = 0; i < DirectionChoice.Items.Count; i++)
            ((ComboBoxItem)DirectionChoice.Items[i]).IsEnabled = i < directions;
        if (directions > 0 && DirectionChoice.SelectedIndex >= directions)
            DirectionChoice.SelectedIndex = 0;

        bool hasPalette = effect?.HasColor == true;
        ColorModeChoice.IsEnabled = hasPalette && effect?.HasColorModes == true;
        ColorRow.IsEnabled = hasPalette;
        ColorRow.Children.Clear();
        if (effect == null) return;
        if (!hasPalette)
        {
            ColorRow.Children.Add(new TextBlock { Text = "内置配色", VerticalAlignment = VerticalAlignment.Center });
            return;
        }
        int count = effect.HasColorModes && ColorModeChoice.SelectedIndex == 1 ? _editor.Colors.Length : 1;
        for (int i = 0; i < count; i++)
        {
            int index = i;
            DrawingColor color = _editor.Colors[index];
            Button swatch = new()
            {
                Width = 26, Height = 24, Margin = new Thickness(0, 0, 5, 0),
                Background = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B)),
                ToolTip = $"编辑颜色 {i + 1} · #{color.R:X2}{color.G:X2}{color.B:X2}"
            };
            System.Windows.Automation.AutomationProperties.SetName(swatch, $"编辑颜色 {i + 1}");
            swatch.Click += (_, _) =>
            {
                ColorPickerWindow picker = new(_editor.Colors[index]) { Owner = this };
                if (picker.ShowDialog() == true && picker.Result is DrawingColor picked)
                {
                    _editor.Colors[index] = picked;
                    UpdateControls();
                }
            };
            ColorRow.Children.Add(swatch);
        }
    }

    private async void Read_Click(object sender, RoutedEventArgs e) => await ReadAsync();

    private async Task ReadAsync()
    {
        if (_busy) return;
        _busy = true;
        UpdateControls();
        WelcomeStatus.Text = "正在读取欢迎模式设置…";
        try
        {
            WelcomeStatus.Text = await _editor.ReadAsync();
            DisplayValues();
        }
        catch (Exception ex) { WelcomeStatus.Text = $"读取失败。{ex.Message}"; }
        finally
        {
            _busy = false;
            UpdateControls();
        }
    }

    private void DisplayValues()
    {
        if (_editor.Values is not { } values) return;
        EnabledSwitch.IsChecked = values.Enabled;
        SpeedChoice.SelectedIndex = values.Speed;
        LightChoice.SelectedIndex = values.Light;
        EffectChoice.SelectedIndex = values.Effect;
        DirectionChoice.SelectedIndex = values.Direction;
        ColorModeChoice.SelectedIndex = values.SevenColors ? 1 : 0;
    }

    private async void Write_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !WriteButton.IsEnabled) return;
        bool enabled = EnabledSwitch.IsChecked == true;
        int mode = enabled ? ModeChoice.SelectedIndex : 0;
        string action = enabled ? $"将「{SelectedEffect?.Name}」写入 {_editor.VariableName}" : "关闭固件欢迎模式";
        string prompt = action + "？";
        if (mode != 0)
            prompt += "\n实验写入可能改变键盘保存的默认灯效。";
        if (MessageBox.Show(this, prompt, Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
            != MessageBoxResult.Yes) return;

        var settings = new FirmwareWelcomeValues(enabled, EffectChoice.SelectedIndex, SpeedChoice.SelectedIndex,
            LightChoice.SelectedIndex, DirectionChoice.SelectedIndex, ColorModeChoice.SelectedIndex == 1);
        _busy = true;
        UpdateControls();
        WelcomeStatus.Text = "正在写入并核对欢迎模式参数…";
        try
        {
            WelcomeStatus.Text = await _editor.WriteAsync(settings, mode);
            DisplayValues();
        }
        catch (Exception ex)
        {
            WelcomeStatus.Text = $"{ex.Message} 请重新读取后再试。";
        }
        finally
        {
            _busy = false;
            UpdateControls();
        }
    }

    private void Log_Click(object sender, RoutedEventArgs e)
    {
        string path = _editor.LogPath;
        if (!File.Exists(path))
        {
            WelcomeStatus.Text = "还没有欢迎模式日志。";
            return;
        }
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { WelcomeStatus.Text = $"无法打开日志。{ex.Message}"; }
    }
}
