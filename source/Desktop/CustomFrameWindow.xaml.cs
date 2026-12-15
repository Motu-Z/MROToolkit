using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MROToolkit.Desktop.Services;
using DrawingColor = System.Drawing.Color;

namespace MROToolkit.Desktop;

/// <summary>固件自定义逐键画面（1051）编辑窗口：102 键画布 + HSV/HEX 调色；改动实时下发，单个「保存」写入闪存。</summary>
public partial class CustomFrameWindow : Window
{
    private const double Unit = 28;
    private const double KeyInset = 1.5;

    private static readonly string[] PresetHex =
    {
        "#FF0000", "#FF8C00", "#FFD700", "#00D000", "#00E5FF", "#0040FF", "#8A2BE2", "#FFFFFF"
    };

    private sealed record KeyLayout(string Name, double X, double Y, double Width, double Height);

    private static readonly KeyLayout[] Layout = BuildLayout();

    private readonly PerKeyRgbView _rgb;
    private readonly string[] _names;
    private readonly Border?[] _keyViews;
    private readonly DrawingColor[] _colors;
    private bool _loading = true;
    private double _hue;
    private double _sat = 100;
    private double _val = 100;
    private int _stroke;
    private bool _busy;
    private readonly object _pushLock = new();
    private readonly System.Threading.SemaphoreSlim _sendGate = new(1, 1);
    private DrawingColor[]? _pendingColors;
    private bool _pushRequested;
    private bool _pushRunning;
    private bool _closed;

    public CustomFrameWindow(PerKeyRgbView rgb)
    {
        _rgb = rgb;
        InitializeComponent();
        _names = rgb.CustomKeyNames.ToArray();
        _keyViews = new Border?[_names.Length];
        _colors = new DrawingColor[_names.Length];
        for (int i = 0; i < _names.Length; i++)
        {
            _colors[i] = DrawingColor.FromArgb(255, 0, 0, 0);
        }
        BuildCanvas();
        BuildPresets();
        DrawingColor[]? saved = rgb.LoadSavedCustomFrame(out _);
        if (saved != null && saved.Length == _colors.Length)
        {
            Array.Copy(saved, _colors, _colors.Length);
        }
        _loading = false;
        RefreshColorUi();
        RefreshCanvas();
        int colored = CountColored();
        StatusText.Text = colored > 0
            ? $"已载入上次保存的画面 · {colored} 键着色"
            : "新画面：选好颜色后点按键涂色，改动实时下发到键盘，点「保存」写入键盘";
        PreviewMouseUp += (_, _) => _stroke = 0;
        Closed += (_, _) => _closed = true;
    }

    private static KeyLayout[] BuildLayout()
    {
        var keys = new List<KeyLayout>();
        void Row(double y, params (string Name, double Width, double Height)[] items)
        {
            double x = 0;
            foreach ((string name, double width, double height) in items)
            {
                if (name.Length == 0)
                {
                    x += width;
                    continue;
                }
                keys.Add(new KeyLayout(name, x, y, width, height <= 0 ? 1 : height));
                x += width;
            }
        }
        Row(0, ("Esc", 1, 0), ("F1", 1, 0), ("F2", 1, 0), ("F3", 1, 0), ("F4", 1, 0), ("F5", 1, 0),
            ("F6", 1, 0), ("F7", 1, 0), ("F8", 1, 0), ("F9", 1, 0), ("F10", 1, 0), ("F11", 1, 0), ("F12", 1, 0),
            ("FnLockCam", 1, 0), ("PrtSc", 1, 0), ("Del", 1, 0), ("Home", 1, 0), ("PgUp", 1, 0), ("PgDn", 1, 0), ("End", 1, 0));
        Row(1, ("Grave", 1, 0), ("1", 1, 0), ("2", 1, 0), ("3", 1, 0), ("4", 1, 0), ("5", 1, 0), ("6", 1, 0),
            ("7", 1, 0), ("8", 1, 0), ("9", 1, 0), ("0", 1, 0), ("Minus", 1, 0), ("Equals", 1, 0), ("Backspace", 2, 0),
            ("NumLock", 1, 0), ("NumpadDiv", 1, 0), ("NumpadMul", 1, 0), ("NumpadMinus", 1, 0));
        Row(2, ("Tab", 1.5, 0), ("Q", 1, 0), ("W", 1, 0), ("E", 1, 0), ("R", 1, 0), ("T", 1, 0), ("Y", 1, 0),
            ("U", 1, 0), ("I", 1, 0), ("O", 1, 0), ("P", 1, 0), ("BracketL", 1, 0), ("BracketR", 1, 0),
            ("Enter", 1.5, 2), ("Numpad7", 1, 0), ("Numpad8", 1, 0), ("Numpad9", 1, 0), ("NumpadPlus", 1, 2));
        Row(3, ("CapsLock", 1.75, 0), ("A", 1, 0), ("S", 1, 0), ("D", 1, 0), ("F", 1, 0), ("G", 1, 0), ("H", 1, 0),
            ("J", 1, 0), ("K", 1, 0), ("L", 1, 0), ("Semicolon", 1, 0), ("Quote", 1, 0), ("Backslash", 0.75, 0),
            ("", 1.5, 0), ("Numpad4", 1, 0), ("Numpad5", 1, 0), ("Numpad6", 1, 0));
        Row(4, ("ShiftL", 2.25, 0), ("ISO_Backslash", 1, 0), ("Z", 1, 0), ("X", 1, 0), ("C", 1, 0), ("V", 1, 0),
            ("B", 1, 0), ("N", 1, 0), ("M", 1, 0), ("Comma", 1, 0), ("Period", 1, 0), ("Slash", 1, 0),
            ("ShiftR", 1.75, 0), ("Numpad1", 1, 0), ("Numpad2", 1, 0), ("Numpad3", 1, 0), ("NumpadEnter", 1, 2));
        Row(5, ("CtrlL", 1.25, 0), ("Fn", 1, 0), ("Windows", 1, 0), ("AltL", 1.25, 0), ("Space", 4.75, 0),
            ("AltGr", 1, 0), ("CopilotKey", 1, 0), ("", 1, 0), ("ArrowUp", 1, 0), ("", 1.75, 0),
            ("Numpad0", 2, 0), ("NumpadDecimal", 1, 0));
        Row(6, ("", 11.25, 0), ("ArrowLeft", 1, 0), ("ArrowDown", 1, 0), ("ArrowRight", 1, 0));
        return keys.ToArray();
    }

    private void BuildCanvas()
    {
        var layoutByName = new Dictionary<string, KeyLayout>(StringComparer.Ordinal);
        foreach (KeyLayout layout in Layout) layoutByName[layout.Name] = layout;
        for (int i = 0; i < _names.Length; i++)
        {
            if (!layoutByName.TryGetValue(_names[i], out KeyLayout? layout)) continue;
            Border border = new()
            {
                Width = layout.Width * Unit - 3,
                Height = layout.Height * Unit - 3,
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                Background = Brushes.Transparent,
                Cursor = Cursors.Hand,
                ToolTip = _names[i],
                Tag = i
            };
            border.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
            border.MouseLeftButtonDown += Key_LeftDown;
            border.MouseRightButtonDown += Key_RightDown;
            border.MouseEnter += Key_Enter;
            Canvas.SetLeft(border, KeyInset + layout.X * Unit);
            Canvas.SetTop(border, KeyInset + layout.Y * Unit);
            KeyboardCanvas.Children.Add(border);
            _keyViews[i] = border;
        }
    }

    private void BuildPresets()
    {
        foreach (string hex in PresetHex)
        {
            if (!TryParseHex(hex, out DrawingColor color)) continue;
            Button button = new()
            {
                Width = 22,
                Height = 22,
                Margin = new Thickness(0, 0, 8, 0),
                Padding = new Thickness(0),
                Cursor = Cursors.Hand,
                Background = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B)),
                BorderThickness = new Thickness(1),
                ToolTip = hex
            };
            button.SetResourceReference(BorderBrushProperty, "CardBorderBrush");
            button.Click += (_, _) =>
            {
                (double h, double s, double v) = RgbToHsv(color);
                _hue = h;
                _sat = s;
                _val = v;
                RefreshColorUi();
            };
            PresetsPanel.Children.Add(button);
        }
    }

    private void Key_LeftDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border { Tag: int index })
        {
            _stroke = 1;
            PaintKey(index);
            e.Handled = true;
        }
    }

    private void Key_RightDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is Border { Tag: int index })
        {
            _stroke = 2;
            ClearKey(index);
            e.Handled = true;
        }
    }

    private void Key_Enter(object sender, MouseEventArgs e)
    {
        if (sender is not Border { Tag: int index }) return;
        if (_stroke == 1) PaintKey(index);
        else if (_stroke == 2) ClearKey(index);
    }

    private void PaintKey(int index)
    {
        DrawingColor color = CurrentColor();
        if (_colors[index].ToArgb() == color.ToArgb()) return;
        _colors[index] = color;
        RefreshKey(index);
        MarkEdited();
    }

    private void ClearKey(int index)
    {
        DrawingColor color = _colors[index];
        if (color.R == 0 && color.G == 0 && color.B == 0) return;
        _colors[index] = DrawingColor.FromArgb(255, 0, 0, 0);
        RefreshKey(index);
        MarkEdited();
    }

    private void MarkEdited()
    {
        StatusText.Text = $"已着色 {CountColored()} 键 · 未保存";
        RequestPush();
    }

    private void RequestPush()
    {
        DrawingColor[] snapshot = (DrawingColor[])_colors.Clone();
        lock (_pushLock)
        {
            _pendingColors = snapshot;
            _pushRequested = true;
            if (_pushRunning) return;
            _pushRunning = true;
        }
        _ = Task.Run(PushLoopAsync);
    }

    private async Task PushLoopAsync()
    {
        while (true)
        {
            DrawingColor[] colors;
            lock (_pushLock)
            {
                if (_closed || !_pushRequested || _pendingColors == null)
                {
                    _pushRunning = false;
                    return;
                }
                colors = _pendingColors;
                _pendingColors = null;
                _pushRequested = false;
            }
            try
            {
                await _sendGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (_closed) return;
                    if (!await EnsureReadyCoreAsync().ConfigureAwait(false))
                    {
                        PostPushStatus(false, "键盘未连接：" + _rgb.LastError);
                        continue;
                    }
                    bool ok = await Task.Run(() => _rgb.PlayFirmwareCustomFrame(colors, persist: false)).ConfigureAwait(false);
                    PostPushStatus(ok, ok ? null : "键盘未接受自定义画面");
                }
                finally
                {
                    _sendGate.Release();
                }
            }
            catch (Exception ex)
            {
                PostPushStatus(false, "下发失败：" + ex.Message);
            }
            await Task.Delay(40).ConfigureAwait(false);
        }
    }

    private void PostPushStatus(bool ok, string? error)
    {
        if (_closed) return;
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_closed || _busy) return;
                StatusText.Text = ok
                    ? $"已着色 {CountColored()} 键 · 实时下发到键盘（未保存）"
                    : error ?? "键盘未接受自定义画面";
            }));
        }
        catch
        {
            // 窗口已关闭
        }
    }

    private void RefreshKey(int index)
    {
        Border? border = _keyViews[index];
        if (border == null) return;
        DrawingColor color = _colors[index];
        border.Background = color.R == 0 && color.G == 0 && color.B == 0
            ? Brushes.Transparent
            : new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B));
    }

    private void RefreshCanvas()
    {
        for (int i = 0; i < _colors.Length; i++) RefreshKey(i);
    }

    private int CountColored()
    {
        int count = 0;
        foreach (DrawingColor color in _colors)
        {
            if (color.R != 0 || color.G != 0 || color.B != 0) count++;
        }
        return count;
    }

    private DrawingColor CurrentColor()
    {
        (int r, int g, int b) = HsvToRgb(_hue, _sat / 100.0, _val / 100.0);
        return DrawingColor.FromArgb(255, r, g, b);
    }

    private static (int R, int G, int B) HsvToRgb(double hue, double saturation, double value)
    {
        double h = ((hue % 360.0) + 360.0) % 360.0;
        double c = value * saturation;
        double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = value - c;
        double r = 0, g = 0, b = 0;
        switch ((int)(h / 60.0))
        {
            case 0: r = c; g = x; break;
            case 1: r = x; g = c; break;
            case 2: g = c; b = x; break;
            case 3: g = x; b = c; break;
            case 4: r = x; b = c; break;
            default: r = c; b = x; break;
        }
        return (ClampByte((r + m) * 255.0), ClampByte((g + m) * 255.0), ClampByte((b + m) * 255.0));
    }

    private static int ClampByte(double value) => Math.Clamp((int)Math.Round(value), 0, 255);

    private static (double H, double S, double V) RgbToHsv(DrawingColor color)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;
        double h = 0;
        if (delta > 0)
        {
            if (max == r) h = 60.0 * (((g - b) / delta) % 6.0);
            else if (max == g) h = 60.0 * ((b - r) / delta + 2.0);
            else h = 60.0 * ((r - g) / delta + 4.0);
            if (h < 0) h += 360.0;
        }
        double s = max <= 0 ? 0 : delta / max;
        return (h, s * 100.0, max * 100.0);
    }

    private static bool TryParseHex(string? text, out DrawingColor color)
    {
        color = DrawingColor.Black;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string value = text.Trim();
        if (value.StartsWith('#')) value = value.Substring(1);
        if (value.Length != 6) return false;
        if (!int.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb)) return false;
        color = DrawingColor.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);
        return true;
    }

    private void RefreshColorUi()
    {
        DrawingColor color = CurrentColor();
        Swatch.Background = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B));
        RgbText.Text = $"RGB : {color.R}, {color.G}, {color.B}";
        string hex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        if (!HexBox.IsKeyboardFocused && HexBox.Text != hex) HexBox.Text = hex;
        _loading = true;
        try
        {
            HueSlider.Value = _hue;
            SatSlider.Value = _sat;
            ValSlider.Value = _val;
        }
        finally
        {
            _loading = false;
        }
        HueText.Text = (int)Math.Round(_hue) + "°";
        SatText.Text = (int)Math.Round(_sat) + "%";
        ValText.Text = (int)Math.Round(_val) + "%";
        (int r0, int g0, int b0) = HsvToRgb(_hue, 0, _val / 100.0);
        (int r1, int g1, int b1) = HsvToRgb(_hue, 1, _val / 100.0);
        SatSlider.Background = new LinearGradientBrush(
            Color.FromRgb((byte)r0, (byte)g0, (byte)b0),
            Color.FromRgb((byte)r1, (byte)g1, (byte)b1), 0);
        (int r2, int g2, int b2) = HsvToRgb(_hue, _sat / 100.0, 1);
        ValSlider.Background = new LinearGradientBrush(
            Colors.Black, Color.FromRgb((byte)r2, (byte)g2, (byte)b2), 0);
    }

    private void Hsv_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || HueSlider == null || SatSlider == null || ValSlider == null) return;
        _hue = HueSlider.Value;
        _sat = SatSlider.Value;
        _val = ValSlider.Value;
        RefreshColorUi();
    }

    private void Hex_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loading || HexBox == null) return;
        if (!TryParseHex(HexBox.Text, out DrawingColor color)) return;
        (double h, double s, double v) = RgbToHsv(color);
        _hue = h;
        _sat = s;
        _val = v;
        RefreshColorUi();
    }

    private void Hex_LostFocus(object sender, RoutedEventArgs e)
    {
        RefreshColorUi();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        for (int i = 0; i < _colors.Length; i++) _colors[i] = DrawingColor.FromArgb(255, 0, 0, 0);
        RefreshCanvas();
        MarkEdited();
    }

    private async Task<bool> EnsureReadyCoreAsync()
    {
        if (_rgb.IsConnected) return true;
        if (await _rgb.EnsureHidReadyAsync().ConfigureAwait(false)) return true;
        return _rgb.Connect();
    }

    private async void Save_Click(object sender, RoutedEventArgs e) => await SaveAsync();

    private async Task SaveAsync()
    {
        if (_busy) return;
        _busy = true;
        SaveButton.IsEnabled = false;
        bool gateTaken = false;
        try
        {
            lock (_pushLock)
            {
                _pushRequested = false;
                _pendingColors = null;
            }
            await _sendGate.WaitAsync();
            gateTaken = true;
            DrawingColor[] colors = (DrawingColor[])_colors.Clone();
            if (!_rgb.SaveCustomFrame(colors, out string saveError))
            {
                StatusText.Text = "保存到本机失败：" + saveError;
                return;
            }
            if (!await EnsureReadyCoreAsync())
            {
                StatusText.Text = "已保存到本机；键盘未连接，未写入键盘闪存";
                return;
            }
            bool ok = await Task.Run(() => _rgb.PlayFirmwareCustomFrame(colors, persist: true));
            StatusText.Text = ok
                ? "已保存并写入键盘（断电保持）"
                : "已保存到本机，但写入键盘失败（键盘未接受自定义画面）";
        }
        catch (Exception ex)
        {
            StatusText.Text = "保存失败：" + ex.Message;
        }
        finally
        {
            if (gateTaken) _sendGate.Release();
            _busy = false;
            SaveButton.IsEnabled = true;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
