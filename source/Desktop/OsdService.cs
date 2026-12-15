using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MROToolkit.Desktop.Services;
using MROToolkit.Desktop.Resources;

namespace MROToolkit.Desktop;

// OSD 交互参考：OpenRevo (https://github.com/faintonce/open-revo, GPL-3.0)。

/// <summary>
/// 轻量 OSD：性能模式、灯光、屏幕亮度、快捷键锁状态的即时提示。
/// 窗口不激活、不抢焦点，短时自动消失；新提示覆盖旧提示。
/// </summary>
internal static class OsdService
{
    private static Window? _window;
    private static DispatcherTimer? _timer;
    // 被总开关挡掉的次数（带上序号是为了不被日志去重，诊断包里能看出“到底挡了几条”）。
    private static int _suppressed;

    internal static bool IsNotificationWindow(Window window) => ReferenceEquals(window, _window);

    internal static void Show(string glyph, string title, string value)
    {
        Show(glyph, title, value, TimeSpan.FromSeconds(1.7));
    }

    internal static void Show(string glyph, string title, string value, TimeSpan duration)
    {
        ShowCoreDispatch(glyph, null, title, value, duration);
    }

    internal static void ShowImage(ImageSource image, string title, string value)
    {
        ShowCoreDispatch(null, image, title, value, TimeSpan.FromSeconds(1.7));
    }

    /// <summary>触摸板 OSD 使用专门的触摸板图标（不再借用通用按键字形）。</summary>
    internal static void ShowTouchpad(string title, string value)
    {
        try
        {
            BitmapImage image = new(new Uri("pack://application:,,,/Assets/Icons/icons8_touchpad_96.png", UriKind.Absolute));
            ShowImage(image, title, value);
        }
        catch
        {
            Show("\uE7C9", title, value);
        }
    }

    private static void ShowCoreDispatch(string? glyph, ImageSource? image, string title, string value, TimeSpan duration)
    {
        if (MROToolkit.AppConfig.Get("lm_osd_enabled", 1) == 0)
        {
            Logger.WriteError("[osd] disabled by lm_osd_enabled=0（累计 " + (++_suppressed)
                + " 条：" + title + " " + value + "）");
            return;
        }
        Application? app = Application.Current;
        if (app == null)
        {
            return;
        }
        app.Dispatcher.BeginInvoke(new Action(() => ShowCore(glyph, image, title, value, duration)));
    }

    private static Border CreateContent(string? glyph, ImageSource? image, string title, string value)
    {
            TextBlock glyphText = new()
            {
                Text = glyph,
            // 单字符走图标字体；Num / Fn / Aa 这类文字图标必须用正文字体（否则是方框）。
            FontFamily = MROToolkit.Desktop.Services.QuickGlyphs.Font(glyph),
            FontSize = MROToolkit.Desktop.Services.QuickGlyphs.IsText(glyph) ? 20 : 30,
            FontWeight = MROToolkit.Desktop.Services.QuickGlyphs.Weight(glyph),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 16, 0)
            };
            TextBlock titleText = new()
            {
                Text = title,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 12, 0)
            };
            TextBlock valueText = new()
            {
                Text = value,
                FontSize = 20,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            glyphText.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            titleText.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            valueText.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            StackPanel row = new() { Orientation = Orientation.Horizontal };
            if (image != null)
            {
                var symbol = new Border
                {
                    Width = 30, Height = 30, Margin = new Thickness(0, 0, 16, 0),
                    OpacityMask = new ImageBrush(image) { Stretch = Stretch.Uniform }
                };
                symbol.SetResourceReference(Border.BackgroundProperty, "TextBrush");
                row.Children.Add(symbol);
            }
        else if (MROToolkit.Desktop.Services.QuickIconFactory.CreateForOsd(glyph, 30) is { } vector)
        {
            vector.Margin = new Thickness(0, 0, 16, 0);
            row.Children.Add(vector);
        }
        else if (!string.IsNullOrEmpty(glyph))
            {
                row.Children.Add(glyphText);
            }
            row.Children.Add(titleText);
            row.Children.Add(valueText);

            Border border = new()
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(20, 12, 24, 12),
                Child = row
            };

            border.SetResourceReference(Border.BackgroundProperty, "PopupBrush");
            border.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
        return border;
    }

    private static void ShowCore(string? glyph, ImageSource? image, string title, string value, TimeSpan duration)
    {
        try
        {
            _timer?.Stop();
            _window?.Close();

            Border border = CreateContent(glyph, image, title, value);
            Window window = new()
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ShowInTaskbar = false,
                ShowActivated = false,
                Topmost = true,
                ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight,
                Content = border,
                IsHitTestVisible = false
            };
            window.Loaded += (_, _) =>
            {
                Rect area = SystemParameters.WorkArea;
                window.Left = area.Left + (area.Width - window.ActualWidth) / 2;
                window.Top = area.Bottom - window.ActualHeight - 110;
            };
            window.Show();
            _window = window;
            _timer = new DispatcherTimer { Interval = duration };
            _timer.Tick += (_, _) =>
            {
                _timer?.Stop();
                if (ReferenceEquals(_window, window))
                {
                    _window = null;
                }
                window.Close();
            };
            _timer.Start();
        }
        catch (Exception ex)
        {
            Logger.WriteError("[osd] show failed: " + ex.GetType().Name + " " + ex.Message);
        }
    }

    internal static void ShowQuickSwitch(string key, bool on)
    {
        string label = QuickSwitchService.DisplayLabel(key);
        string value = on ? WpfStrings.StateOn : WpfStrings.StateOff;
        if (string.Equals(key, "touchpad", StringComparison.OrdinalIgnoreCase)
            || string.Equals(key, "touchpadtoggle", StringComparison.OrdinalIgnoreCase))
        {
            ShowTouchpad(label, value);
            return;
        }
        Show(OriginalStyleWindow.QuickGlyph(key), label, value);
    }
}
