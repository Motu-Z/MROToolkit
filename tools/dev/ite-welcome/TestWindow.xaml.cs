global using MROToolkit.Hardware.KeyboardWelcome;
global using Logger = System.Diagnostics.Trace;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text;
using Microsoft.Win32;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;


namespace WelcomeTest;

public partial class TestWindow : Window
{
    private readonly Color[] colors = new Color[7];
    private readonly string logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MRT-WelcomeTest", "tests.txt");
    private string? devicePath;
    private byte? keyboardFirmware;
    private byte[]? beforePreview;
    private byte[]? lastPreview;
    private bool busy;
    private bool logSaveFailed;

    [STAThread]
    public static void Main()
    {
        using var singleInstance = new Mutex(true, @"Local\MRT-WelcomeTest", out bool created);
        if (!created)
        {
            MessageBox.Show("迎宾测试工具已经打开。", "MRT");
            return;
        }
        new Application().Run(new TestWindow());
    }

    public TestWindow()
    {
        InitializeComponent();
        EffectChoice.ItemsSource = KeyboardWelcomeProtocol.SelectableEffects.Select(code =>
            code == 1 && keyboardFirmware == 0x12 ? "单色常亮（该固件按波浪下发）" : KeyboardWelcomeProtocol.Name(code)).ToArray();
        foreach (string name in new[] { "默认", "从左到右", "从右到左", "从下到上", "从上到下" })
            Direction.Items.Add(new ComboBoxItem { Content = name });
        Speed.ItemsSource = new[] { "1  最慢", "2  慢", "3  中等", "4  快", "5  最快" };
        ColorMode.ItemsSource = new[] { "单色", "七色循环" };
        for (int i = 0; i < colors.Length; i++)
        {
            var swatch = new Button { Height = 36, Margin = new Thickness(3, 0, 3, 0), Tag = i };
            swatch.Click += PickColor;
            Palette.Children.Add(swatch);
        }
        EffectChoice.SelectionChanged += (_, _) => UpdateEffectControls();
        ColorMode.SelectionChanged += (_, _) => UpdateEffectControls();
        ResetOptions();
        NvLight.ItemsSource = WelcomeVariable.Lights;
        Loaded += (_, _) => Record($"MRT 迎宾测试 · 会话开始 · {DateTimeOffset.Now:zzz} · 构建 {typeof(TestWindow).Module.ModuleVersionId:N}");
        EffectChoice.SelectionChanged += NvSelectionChanged;
        Speed.SelectionChanged += NvSelectionChanged;
        Direction.SelectionChanged += NvSelectionChanged;
        NvLight.SelectionChanged += NvSelectionChanged;
        WriteMode.SelectionChanged += NvSelectionChanged;
        ColorMode.SelectionChanged += NvSelectionChanged;
        NvEnabled.Checked += (_, _) => UpdateEffectControls();
        NvEnabled.Unchecked += (_, _) => UpdateEffectControls();
        NvEnabled.Checked += NvSelectionChanged;
        NvEnabled.Unchecked += NvSelectionChanged;
        LoadNvBaseline();
        Closing += (_, e) => e.Cancel = busy;
    }

    private void Reset_Click(object sender, RoutedEventArgs e) => ResetOptions();

    private void ResetOptions()
    {
        EffectChoice.SelectedIndex = 0;
        Speed.SelectedIndex = 2;
        Brightness.Value = 100;
        Direction.SelectedIndex = 1;
        ColorMode.SelectedIndex = 0;
        var defaults = new[] { Colors.Red, Color.FromRgb(255, 128, 0), Colors.Yellow, Colors.Lime, Colors.Cyan, Colors.Blue, Colors.Magenta };
        for (int i = 0; i < defaults.Length; i++) SetColor(i, defaults[i]);
        UpdateEffectControls();
    }

    private byte SelectedEffect => KeyboardWelcomeProtocol.SelectableEffects[EffectChoice.SelectedIndex];
    private byte SelectedSpeed => KeyboardWelcomeProtocol.Speeds[Speed.SelectedIndex];
    private byte ColorIndex => ColorMode.SelectedIndex == 1 ? (byte)8 : (byte)1;
    private int WelcomeCount => KeyboardWelcomeProtocol.ColorCount(SelectedEffect, ColorIndex, welcome: true);
    private byte WelcomeColorIndex => KeyboardWelcomeProtocol.WelcomeColorIndex(WelcomeCount);

    private void UpdateEffectControls()
    {
        if (EffectChoice.SelectedIndex < 0) return;
        byte effect = SelectedEffect;
        SpeedField.IsEnabled = KeyboardWelcomeProtocol.HasSpeed(effect);
        DirectionField.IsEnabled = KeyboardWelcomeProtocol.HasDirection(effect);
        bool diagonal = effect == 0xA5;
        for (int i = 3; i < Direction.Items.Count; i++)
            ((ComboBoxItem)Direction.Items[i]).IsEnabled = !diagonal;
        if (diagonal && Direction.SelectedIndex > 2) Direction.SelectedIndex = 0;
        bool direct = KeyboardWelcomeProtocol.CanPlayDirectly(effect);
        WriteMode.IsEnabled = direct && NvEnabled.IsChecked == true;
        if (!direct || NvEnabled.IsChecked != true) WriteMode.SelectedIndex = 0;
        PreviewButton.IsEnabled = direct && !busy && devicePath != null;
        PreviewButton.Content = direct ? "临时试灯" : "冲击需要软件渲染，仅设置迎宾参数";
        bool hasColorMode = KeyboardWelcomeProtocol.HasColorMode(effect);
        ColorMode.IsEnabled = hasColorMode;
        ColorHint.Text = KeyboardWelcomeProtocol.HasPalette(effect) ? "使用第一个色块" : "使用内置配色";
        ColorHint.Visibility = hasColorMode ? Visibility.Collapsed : Visibility.Visible;
        ColorMode.Visibility = hasColorMode ? Visibility.Visible : Visibility.Collapsed;
        Palette.IsEnabled = KeyboardWelcomeProtocol.HasPalette(effect);
        int count = KeyboardWelcomeProtocol.ColorCount(effect, ColorIndex);
        for (int i = 0; i < colors.Length; i++)
        {
            var swatch = (Button)Palette.Children[i];
            swatch.IsEnabled = i < count;
            swatch.Background = new SolidColorBrush(i < count ? colors[i] : Color.FromRgb(192, 201, 215));
        }
    }

    private string EffectSummary()
    {
        string summary = (string)EffectChoice.SelectedItem;
        if (KeyboardWelcomeProtocol.HasSpeed(SelectedEffect)) summary += $" · 速度 {Speed.SelectedItem}";
        if (KeyboardWelcomeProtocol.HasDirection(SelectedEffect)) summary += $" · {((ComboBoxItem)Direction.SelectedItem).Content}";
        return summary;
    }

    private static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private void SetColor(int index, Color color)
    {
        colors[index] = color;
        var button = (Button)Palette.Children[index];
        button.Background = new SolidColorBrush(color);
        button.ToolTip = $"迎宾色槽 {index + 9}  {Hex(color)}";
    }

    private void PickColor(object sender, RoutedEventArgs e)
    {
        int index = (int)((Button)sender).Tag;
        Color color = colors[index];
        using var dialog = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            Color = System.Drawing.Color.FromArgb(color.R, color.G, color.B)
        };
        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            SetColor(index, Color.FromRgb(dialog.Color.R, dialog.Color.G, dialog.Color.B));
    }

    private void SetBusy(bool value)
    {
        busy = value;
        Detect.IsEnabled = Options.IsEnabled = HidEditor.IsEnabled = !busy;
        ExportLog.IsEnabled = !busy;
        PreviewButton.IsEnabled = !busy && devicePath != null && KeyboardWelcomeProtocol.CanPlayDirectly(SelectedEffect);
        ReadNvButton.IsEnabled = !busy;
        NvEditor.IsEnabled = !busy && currentNv?.Target != null;
        BaselineButton.IsEnabled = !busy && currentNv?.HasData == true;
        ExportNvButton.IsEnabled = !busy && currentNv != null;
    }

    private async Task DetectKeyboard()
    {
        Device.Text = "正在检测…";
        Record("HID 检测键盘");
        using var keyboard = await Task.Run(() => KeyboardWelcomeProtocol.FindKeyboard(Record));
        if (!string.Equals(devicePath, keyboard.Path, StringComparison.OrdinalIgnoreCase))
        {
            beforePreview = null;
            lastPreview = null;
        }
        keyboardFirmware = await Task.Run(() => KeyboardWelcomeProtocol.OpenAndVerify(keyboard, Record));
        devicePath = keyboard.Path;
        string version = keyboardFirmware.HasValue ? $"固件 {keyboardFirmware:X2}" : "固件版本未知";
        Device.Text = $"ITE  {keyboard.VendorID:X4} / {keyboard.ProductID:X4}    ·    FF03 / 01    ·    {version}";
        int selectedEffect = EffectChoice.SelectedIndex;
        EffectChoice.ItemsSource = KeyboardWelcomeProtocol.SelectableEffects.Select(code =>
            code == 1 && keyboardFirmware == 0x12 ? "单色常亮（该固件按波浪下发）" : KeyboardWelcomeProtocol.Name(code)).ToArray();
        EffectChoice.SelectedIndex = selectedEffect;
        Record(keyboard.DeviceInfo);
        Status.Text = "试灯亮度仅用于预览，开机亮度在下方设置。";
    }

    private async void Detect_Click(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        SetBusy(true);
        try { await DetectKeyboard(); }
        catch (Exception ex) { ReportDeviceError(ex); }
        finally { SetBusy(false); }
    }

    private void ReportDeviceError(Exception ex)
    {
        devicePath = null;
        keyboardFirmware = null;
        Device.Text = "请重新检测键盘";
        Status.Text = ex.Message;
        Record($"HID {ex.GetType().Name} · {ex.Message}");
    }

    private async void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (busy || devicePath == null) return;
        string path = devicePath;
        SetBusy(true);
        try
        {
            byte light = (byte)Math.Round(Brightness.Value);
            var deviceColors = colors.Select(c => KeyboardWelcomeProtocol.DeviceColor(System.Drawing.Color.FromArgb(c.R, c.G, c.B), keyboardFirmware)).ToArray();
            var reports = KeyboardWelcomeProtocol.BuildPreview(SelectedEffect, SelectedSpeed, light,
                (byte)Direction.SelectedIndex, ColorIndex, deviceColors);
            int count = KeyboardWelcomeProtocol.ColorCount(SelectedEffect, ColorIndex);
            Status.Text = "正在试灯…";
            Record($"临时试灯 · {EffectSummary()} · 亮度 {light}% · {string.Join(" ", colors.Take(count).Select(Hex))}");
            await Task.Run(() =>
            {
                using var keyboard = KeyboardWelcomeProtocol.OpenKeyboard(path, keyboardFirmware, Record);
                var active = KeyboardWelcomeProtocol.ReadLighting(keyboard, Record);
                if (lastPreview == null || (active != null && !active.SequenceEqual(lastPreview)))
                    beforePreview = active;
                foreach (var report in reports) KeyboardWelcomeProtocol.SendReport(keyboard, report, "临时试灯", Record);
                lastPreview = reports[reports.Count - 1];
            });
            Status.Text = "临时试灯已发送。写入迎宾后将尝试恢复日常灯效参数。";
        }
        catch (Exception ex) { ReportDeviceError(ex); }
        finally { SetBusy(false); }
    }

    private void Record(string message)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(() => Record(message));
            return;
        }
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}{Environment.NewLine}";
        LogBox.AppendText(line);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            File.AppendAllText(logPath, line, System.Text.Encoding.UTF8);
        }
        catch (Exception ex)
        {
            logSaveFailed = true;
            LogBox.AppendText($"记录保存失败，{ex.Message}\n");
        }
        LogBox.ScrollToEnd();
    }

    private void ExportLog_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出迎宾测试日志",
            Filter = "文本文件 (*.txt)|*.txt",
            FileName = $"MRT-迎宾日志-{DateTime.Now:yyyyMMdd-HHmmss}.txt"
        };
        try
        {
            if (dialog.ShowDialog(this) != true) return;
            string log = logSaveFailed || !File.Exists(logPath) ? LogBox.Text : File.ReadAllText(logPath);
            File.WriteAllText(dialog.FileName, log, Encoding.UTF8);
            Record("日志已导出。");
        }
        catch (Exception ex) { Record($"日志导出失败，{ex.Message}"); }
    }

    private void Log_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (File.Exists(logPath)) Process.Start(new ProcessStartInfo(logPath) { UseShellExecute = true });
            else Status.Text = "未找到日志文件，请使用导出日志。";
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
}
