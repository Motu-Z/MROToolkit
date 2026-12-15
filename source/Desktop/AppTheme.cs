using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MROToolkit;

namespace MROToolkit.Desktop;

internal static class AppTheme
{
    private static readonly Lazy<BitmapImage> LightIcon = new(() => LoadIcon("app.png"));
    private static readonly Lazy<BitmapImage> DarkIcon = new(() => LoadIcon("app-dark.png"));

    internal static bool IsDark { get; private set; } = true;

    internal static void Apply(bool dark)
    {
        IsDark = dark;
        ResourceDictionary resources = Application.Current.Resources;
        BitmapImage icon = dark ? DarkIcon.Value : LightIcon.Value;
        if (!ReferenceEquals(resources["AppIcon"], icon))
            resources["AppIcon"] = icon;
        if (dark)
        {
            resources["WindowBgBrush"] = Brush("#0B0D10");
            resources["CardBrush"] = Brush("#FF161A20");
            resources["DockBrush"] = Brush("#B3161A20");
            resources["CardBorderBrush"] = Brush("#2AFFFFFF");
            resources["ControlBrush"] = Brush("#22FFFFFF");
            resources["ControlHoverBrush"] = Brush("#2AFFFFFF");
            resources["TextBrush"] = Brush("#F3F5F8");
            resources["MutedBrush"] = Brush("#CBD5E1");
            resources["HeaderStatBrush"] = Brush("#E2E9F2");
            resources["TrackBrush"] = Brush("#35FFFFFF");
            resources["WideSwitchCardBrush"] = Brush("#FF12161D");
            resources["WideSwitchRowBrush"] = Brush("#0DFFFFFF");
            resources["WideSwitchRowHoverBrush"] = Brush("#1AFFFFFF");
            resources["WideSwitchTrackBrush"] = Brush("#FF536174");
            resources["PopupBrush"] = Brush("#F21B2029");
            resources["SegmentCheckedBackgroundBrush"] = Brush("#22FFFFFF");
            resources["SegmentCheckedForegroundBrush"] = Brush("#F3F5F8");
            resources["GpuOverclockOffBackgroundBrush"] = Brush("#A6515865");
            resources["GpuOverclockOffForegroundBrush"] = Brush("#F8FAFC");
            resources["GpuOverclockOnBackgroundBrush"] = Brush("#5538BDF8");
            resources["GpuOverclockOnBorderBrush"] = Brush("#38BDF8");
            resources["GpuOverclockOnForegroundBrush"] = Brush("#7DD3FC");
        }
        else
        {
            resources["WindowBgBrush"] = Brush("#F7F8FA");
            resources["CardBrush"] = Brush("#FFFFFFFF");
            resources["DockBrush"] = Brush("#CCFFFFFF");
            resources["CardBorderBrush"] = Brush("#33000000");
            resources["ControlBrush"] = Brush("#1A000000");
            resources["ControlHoverBrush"] = Brush("#26000000");
            resources["TextBrush"] = Brush("#1B2029");
            resources["MutedBrush"] = Brush("#5A6574");
            resources["HeaderStatBrush"] = Brush("#3E4A59");
            resources["TrackBrush"] = Brush("#26000000");
            resources["WideSwitchCardBrush"] = Brush("#FFE7EDF3");
            resources["WideSwitchRowBrush"] = Brush("#A6FFFFFF");
            resources["WideSwitchRowHoverBrush"] = Brush("#E6FFFFFF");
            resources["WideSwitchTrackBrush"] = Brush("#FFD0D9E3");
            resources["PopupBrush"] = Brush("#FFFFFFFF");
            resources["SegmentCheckedBackgroundBrush"] = Brush("#1A3B82F6");
            resources["SegmentCheckedForegroundBrush"] = Brush("#1B2029");
            resources["GpuOverclockOffBackgroundBrush"] = Brush("#FFDDE3EA");
            resources["GpuOverclockOffForegroundBrush"] = Brush("#273444");
            resources["GpuOverclockOnBackgroundBrush"] = Brush("#663B82F6");
            resources["GpuOverclockOnBorderBrush"] = Brush("#2563EB");
            resources["GpuOverclockOnForegroundBrush"] = Brush("#1D4ED8");
        }
        ApplyCardOpacity();
    }

    internal static void ApplyCardOpacity()
    {
        try
        {
            ResourceDictionary resources = Application.Current.Resources;
            int opacity = Math.Clamp(AppConfig.Get("ui_card_opacity", 100), 0, 100);
            foreach (string key in new[] { "CardBrush", "WideSwitchCardBrush" })
            {
                if (resources[key] is SolidColorBrush brush)
                {
                    Color color = brush.Color;
                    color.A = (byte)Math.Round(opacity * 255.0 / 100.0);
                    resources[key] = new SolidColorBrush(color);
                }
            }
        }
        catch
        {
        }
    }

    private static SolidColorBrush Brush(string hex)
    {
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    }

    private static BitmapImage LoadIcon(string fileName)
    {
        BitmapImage icon = new(new Uri($"pack://application:,,,/MROToolkit;component/Assets/Icons/{fileName}", UriKind.Absolute));
        icon.Freeze();
        return icon;
    }
}
