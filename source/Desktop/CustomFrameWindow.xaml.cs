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

    private sealed class LayoutRect
    {
        internal string Name = "";
        internal double X;
        internal double Y;
        internal double Left;
        internal double Top;
        internal double Right;
        internal double Bottom;
    }

    private readonly KeyLayout[] _layout;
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
        _layout = BuildLayout(rgb.CustomKeyCenters());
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

    // 以 KeyboardRgb 键位表的物理中心坐标为基准排布（画布 20×6 键距）；
    // 方向键物理上是底行右侧的半高键，这里按实机位置归位；宽键按标称宽度绘制。
    private static KeyLayout[] BuildLayout(IReadOnlyList<(string Name, double X, double Y)> centers)
    {
        var rects = new List<LayoutRect>(centers.Count);
        foreach ((string name, double rawX, double rawY) in centers)
        {
            double cx = rawX;
            double cy = rawY;
            if (name == "ArrowLeft") { cx = 12.0; cy = 5.25; }
            else if (name == "ArrowUp") { cx = 13.0; cy = 4.75; }
            else if (name == "ArrowDown") { cx = 13.0; cy = 5.25; }
            else if (name == "ArrowRight") { cx = 14.0; cy = 5.25; }

            double width = name switch
            {
                "Backspace" => 2.0,
                "Tab" => 1.5,
                "CapsLock" => 1.75,
                "Enter" => 1.5,
                "ShiftL" => 1.25,
                "ShiftR" => 2.25,
                "Space" => 4.75,
                "Numpad0" => 2.0,
                "CtrlL" or "AltL" => 1.25,
                "Backslash" => 0.75,
                _ => 1.0
            };
            double height = name switch
            {
                "Enter" or "NumpadPlus" or "NumpadEnter" => 2.0,
                "ArrowLeft" or "ArrowUp" or "ArrowDown" or "ArrowRight" => 0.5,
                _ => 1.0
            };
            rects.Add(new LayoutRect
            {
                Name = name,
                X = cx,
                Y = cy,
                Left = cx - width / 2,
                Right = cx + width / 2,
                Top = cy - height / 2,
                Bottom = cy + height / 2
            });
        }

        // 同一水平带内相邻键若重叠，在两者中心中点处切分，保证不互相压盖。
        for (int i = 0; i < rects.Count; i++)
        {
            for (int j = i + 1; j < rects.Count; j++)
            {
                LayoutRect a = rects[i];
                LayoutRect b = rects[j];
                if (!(a.Top < b.Bottom - 1e-6 && b.Top < a.Bottom - 1e-6)) continue;
                if (!(a.Left < b.Right - 1e-6 && b.Left < a.Right - 1e-6)) continue;
                double mid = (a.X + b.X) / 2;
                if (a.X <= b.X)
                {
                    a.Right = mid;
                    b.Left = mid;
                }
                else
                {
                    a.Left = mid;
                    b.Right = mid;
                }
            }
        }

        // 物理坐标左边界 -0.5 对应画布 0。
        var result = new KeyLayout[rects.Count];
        for (int i = 0; i < rects.Count; i++)
        {
            LayoutRect r = rects[i];
            result[i] = new KeyLayout(r.Name, r.Left + 0.5, r.Top + 0.5, r.Right - r.Left, r.Bottom - r.Top);
        }
        return result;
    }

    private void BuildCanvas()
    {
        var layoutByName = new Dictionary<string, KeyLayout>(StringComparer.Ordinal);
        foreach (KeyLayout layout in _layout) layoutByName[layout.Name] = layout;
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
