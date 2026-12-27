using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MROToolkit;

namespace MROToolkit.Desktop;

internal static class AppTheme
{
    internal const string DarkWindowBackgroundHex = "#0B0D10";
    internal const string LightWindowBackgroundHex = "#F7F8FA";

    private static readonly Lazy<BitmapImage> LightIcon = new(() => LoadIcon("app.png"));
    private static readonly Lazy<BitmapImage> DarkIcon = new(() => LoadIcon("app-dark.png"));

    internal static event Action? ShellIconChanged;
    internal static event Action? ThemeChanged;

    internal static string IconMode => AppConfig.GetString("ui_icon_mode")?.ToLowerInvariant() switch
    {
        "custom" => "custom",
        "accent" => "accent",
        _ => "default"
    };

    internal static bool IsDark { get; private set; } = true;
    internal static bool ShellIsDark
    {
        get
        {
            try
            {
                object? value = Microsoft.Win32.Registry.GetValue(
                    @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "SystemUsesLightTheme", null);
                return value is int light ? light == 0 : IsDark;
            }
            catch
            {
                return IsDark;
            }
        }
    }

    internal static void RefreshShellIcon()
    {
        bool dark = ShellIsDark;
        bool changed = TaskbarIcon.Refresh(dark);
        Application.Current.Resources["AppIcon"] = TaskbarIcon.Image;
        foreach (Window window in Application.Current.Windows)
        {
            TaskbarIcon.Update(window, dark);
        }
        if (changed)
        {
            ShellIconChanged?.Invoke();
        }
    }
    internal static bool UsesCustomIcon => string.Equals(AppConfig.GetString("ui_icon_mode"), "custom", StringComparison.OrdinalIgnoreCase);

    internal static Color CurrentIconColor
    {
        get
        {
            Color accent = Application.Current.Resources["AccentColor"] is Color color
                ? color : Color.FromRgb(59, 130, 246);
            Color selected = UsesCustomIcon ? IconColor(accent) : accent;
            return Color.FromRgb(selected.R, selected.G, selected.B);
        }
    }

    private static Color IconColor(Color fallback)
    {
        try
        {
            string? text = AppConfig.GetString("ui_icon_color");
            return string.IsNullOrWhiteSpace(text) ? fallback : (Color)ColorConverter.ConvertFromString(text);
        }
        catch
        {
            return fallback;
        }
    }

    internal static void ApplyAccent(Color color)
    {
        ResourceDictionary resources = Application.Current.Resources;
        resources["AccentColor"] = color;
        resources["AccentBrush"] = new SolidColorBrush(color);
        ApplyToggleAccent(resources, color);
        ApplySliderAccent(resources, color);
        if (IconMode != "default")
        {
            ImageSource icon = BuildAccentIcon(UsesCustomIcon ? IconColor(color) : color);
            resources["AppIconAccent"] = icon;
        }
        RefreshShellIcon();
    }

    internal static void Apply(bool dark)
    {
        IsDark = dark;
        ResourceDictionary resources = Application.Current.Resources;
        BitmapImage icon = dark ? DarkIcon.Value : LightIcon.Value;
        Color accent = resources["AccentColor"] is Color color ? color : Color.FromRgb(59, 130, 246);
        ApplyToggleAccent(resources, accent);
        ApplySliderAccent(resources, accent);
        ApplyFormControlTheme(resources, dark);
        if (IconMode != "default")
        {
            ImageSource custom = BuildAccentIcon(UsesCustomIcon ? IconColor(accent) : accent);
            resources["AppIconAccent"] = custom;
        }
        else
        {
            resources["AppIconAccent"] = icon;
        }
        RefreshShellIcon();
        if (dark)
        {
            ApplyToggleTheme(resources, dark: true);
            resources["WindowBgBrush"] = Brush(DarkWindowBackgroundHex);
            resources["CardBrush"] = Brush("#FF12161D");
            resources["DockBrush"] = Brush("#66161A20");
            resources["CardBorderBrush"] = Brush("#2AFFFFFF");
            resources["ControlBrush"] = Brush("#FF252A34");
            resources["ControlHoverBrush"] = Brush("#FF303743");
            resources["NavHoverBrush"] = Brush("#14FFFFFF");
            resources["NavSelectionBrush"] = Brush("#1FFFFFFF");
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
            ApplyToggleTheme(resources, dark: false);
            resources["WindowBgBrush"] = Brush(LightWindowBackgroundHex);
            resources["CardBrush"] = Brush("#FFE7EDF3");
            resources["DockBrush"] = Brush("#66FFFFFF");
            resources["CardBorderBrush"] = Brush("#33000000");
            resources["ControlBrush"] = Brush("#FFF7F9FB");
            resources["ControlHoverBrush"] = Brush("#FFFFFFFF");
            resources["NavHoverBrush"] = Brush("#0D000000");
            resources["NavSelectionBrush"] = Brush("#14000000");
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
        ThemeChanged?.Invoke();
    }

    private static void ApplyToggleAccent(ResourceDictionary resources, Color color)
    {
        SolidColorBrush brush = new(color);
        resources["ToggleSwitchFillOn"] = brush;
        resources["ToggleSwitchFillOnPointerOver"] = brush;
        resources["ToggleSwitchFillOnPressed"] = brush;
        resources["ToggleSwitchStrokeOn"] = brush;
        resources["ToggleSwitchStrokeOnPointerOver"] = brush;
        resources["ToggleSwitchStrokeOnPressed"] = brush;
        resources["CheckBoxCheckedHoverBrush"] = new SolidColorBrush(color) { Opacity = 0.9 };
        resources["CheckBoxCheckedPressedBrush"] = new SolidColorBrush(color) { Opacity = 0.8 };
    }

    private static void ApplySliderAccent(ResourceDictionary resources, Color color)
    {
        resources["SliderTrackValueFillBrush"] = new SolidColorBrush(color);
        resources["SliderTrackValueFillHoverBrush"] = new SolidColorBrush(color) { Opacity = 0.9 };
        resources["SliderTrackValueFillPressedBrush"] = new SolidColorBrush(color) { Opacity = 0.8 };
        resources["SliderThumbValueBrush"] = new SolidColorBrush(color);
        resources["SliderThumbValueHoverBrush"] = new SolidColorBrush(color) { Opacity = 0.9 };
        resources["SliderThumbValuePressedBrush"] = new SolidColorBrush(color) { Opacity = 0.8 };
    }

    private static void ApplyToggleTheme(ResourceDictionary resources, bool dark)
    {
        if (dark)
        {
            resources["ToggleSwitchFillOff"] = Brush("#FF323232");
            resources["ToggleSwitchFillOffPointerOver"] = Brush("#FF3E3E3E");
            resources["ToggleSwitchFillOffPressed"] = Brush("#FF3E3E3E");
            resources["ToggleSwitchFillOffDisabled"] = Brush("#FF525252");
            resources["ToggleSwitchFillOnDisabled"] = Brush("#FF525252");
            resources["ToggleSwitchStrokeOff"] = Brush("#FFA1A1A1");
            resources["ToggleSwitchStrokeOffPointerOver"] = Brush("#FFA1A1A1");
            resources["ToggleSwitchStrokeOffPressed"] = Brush("#FFA1A1A1");
            resources["ToggleSwitchStrokeOffDisabled"] = Brush("#FF323232");
            resources["ToggleSwitchKnobFillOff"] = Brush("#FFD0D0D0");
            resources["ToggleSwitchKnobFillOffPointerOver"] = Brush("#FFD0D0D0");
            resources["ToggleSwitchKnobFillOffPressed"] = Brush("#FFD0D0D0");
            resources["ToggleSwitchKnobFillOffDisabled"] = Brush("#FF323232");
            resources["ToggleSwitchKnobFillOn"] = Brush("#FF000000");
            resources["ToggleSwitchKnobFillOnPointerOver"] = Brush("#FF000000");
            resources["ToggleSwitchKnobFillOnPressed"] = Brush("#FF000000");
            resources["ToggleSwitchKnobFillOnDisabled"] = Brush("#FF323232");
            resources["ToggleSwitchContentForeground"] = Brush("#FFFFFFFF");
            resources["ToggleSwitchContentForegroundDisabled"] = Brush("#FF828282");
            resources["ToggleSwitchFocusBrush"] = Brush("#FFFFFFFF");
        }
        else
        {
            resources["ToggleSwitchFillOff"] = Brush("#FFFDFDFD");
            resources["ToggleSwitchFillOffPointerOver"] = Brush("#FFF0F0F0");
            resources["ToggleSwitchFillOffPressed"] = Brush("#FFF0F0F0");
            resources["ToggleSwitchFillOffDisabled"] = Brush("#FFE9E9E9");
            resources["ToggleSwitchFillOnDisabled"] = Brush("#FFE9E9E9");
            resources["ToggleSwitchStrokeOff"] = Brush("#FF8D8D8D");
            resources["ToggleSwitchStrokeOffPointerOver"] = Brush("#FF8D8D8D");
            resources["ToggleSwitchStrokeOffPressed"] = Brush("#FF8D8D8D");
            resources["ToggleSwitchStrokeOffDisabled"] = Brush("#FFC8C8C8");
            resources["ToggleSwitchKnobFillOff"] = Brush("#FF5D5D5D");
            resources["ToggleSwitchKnobFillOffPointerOver"] = Brush("#FF5D5D5D");
            resources["ToggleSwitchKnobFillOffPressed"] = Brush("#FF5D5D5D");
            resources["ToggleSwitchKnobFillOffDisabled"] = Brush("#FF969696");
            resources["ToggleSwitchKnobFillOn"] = Brush("#FFFFFFFF");
            resources["ToggleSwitchKnobFillOnPointerOver"] = Brush("#FFFFFFFF");
            resources["ToggleSwitchKnobFillOnPressed"] = Brush("#FFFFFFFF");
            resources["ToggleSwitchKnobFillOnDisabled"] = Brush("#FF969696");
            resources["ToggleSwitchContentForeground"] = Brush("#FF000000");
            resources["ToggleSwitchContentForegroundDisabled"] = Brush("#FFA1A1A1");
            resources["ToggleSwitchFocusBrush"] = Brush("#FF000000");
        }
    }

    private static void ApplyFormControlTheme(ResourceDictionary resources, bool dark)
    {
        if (dark)
        {
            resources["InputBoxBackgroundBrush"] = Brush("#0FFFFFFF");
            resources["InputBoxBackgroundHoverBrush"] = Brush("#15FFFFFF");
            resources["InputBoxBackgroundFocusBrush"] = Brush("#B31E1E1E");
            resources["InputBoxBackgroundDisabledBrush"] = Brush("#0BFFFFFF");
            resources["InputBoxBorderBrush"] = GradientBrush("#12FFFFFF", "#8BFFFFFF");
            resources["InputBoxBorderDisabledBrush"] = Brush("#12FFFFFF");
            resources["InputBoxForegroundBrush"] = Brush("#FFFFFFFF");
            resources["InputBoxForegroundDisabledBrush"] = Brush("#5DFEFEFE");
            resources["InputBrush"] = Brush("#FF3E3E3E");
            resources["CheckBoxBackgroundBrush"] = Brush("#19000000");
            resources["CheckBoxBackgroundHoverBrush"] = Brush("#0BFFFFFF");
            resources["CheckBoxBackgroundPressedBrush"] = Brush("#12FFFFFF");
            resources["CheckBoxDisabledBrush"] = Brush("#00FFFFFF");
            resources["CheckBoxCheckedDisabledBrush"] = Brush("#28FFFFFF");
            resources["CheckBoxBorderBrush"] = Brush("#8BFFFFFF");
            resources["CheckBoxBorderHoverBrush"] = Brush("#8BFFFFFF");
            resources["CheckBoxBorderPressedBrush"] = Brush("#28FFFFFF");
            resources["CheckBoxBorderDisabledBrush"] = Brush("#28FFFFFF");
            resources["CheckBoxMarkBrush"] = Brush("#FF000000");
            resources["CheckBoxMarkDisabledBrush"] = Brush("#87FFFFFF");
            resources["CheckBoxContentForegroundBrush"] = Brush("#FFFFFFFF");
            resources["CheckBoxContentForegroundDisabledBrush"] = Brush("#5DFFFFFF");
            resources["CheckBoxFocusBrush"] = Brush("#FFFFFFFF");
            resources["SliderTrackFillBrush"] = Brush("#8BFFFFFF");
            resources["SliderTrackFillDisabledBrush"] = Brush("#3FFFFFFF");
            resources["SliderTrackValueFillDisabledBrush"] = Brush("#28FFFFFF");
            resources["SliderThumbOuterBrush"] = Brush("#FF454545");
            resources["SliderThumbBorderBrush"] = Brush("#35FFFFFF");
            resources["SliderThumbValueDisabledBrush"] = Brush("#28FFFFFF");
        }
        else
        {
            resources["InputBoxBackgroundBrush"] = Brush("#B3FFFFFF");
            resources["InputBoxBackgroundHoverBrush"] = Brush("#80F9F9F9");
            resources["InputBoxBackgroundFocusBrush"] = Brush("#FFFFFFFF");
            resources["InputBoxBackgroundDisabledBrush"] = Brush("#4DF9F9F9");
            resources["InputBoxBorderBrush"] = GradientBrush("#0F000000", "#72000000");
            resources["InputBoxBorderDisabledBrush"] = Brush("#0F000000");
            resources["InputBoxForegroundBrush"] = Brush("#E4000000");
            resources["InputBoxForegroundDisabledBrush"] = Brush("#5C010101");
            resources["InputBrush"] = Brush("#FFFFFFFF");
            resources["CheckBoxBackgroundBrush"] = Brush("#06000000");
            resources["CheckBoxBackgroundHoverBrush"] = Brush("#0F000000");
            resources["CheckBoxBackgroundPressedBrush"] = Brush("#18000000");
            resources["CheckBoxDisabledBrush"] = Brush("#00FFFFFF");
            resources["CheckBoxCheckedDisabledBrush"] = Brush("#37000000");
            resources["CheckBoxBorderBrush"] = Brush("#72000000");
            resources["CheckBoxBorderHoverBrush"] = Brush("#72000000");
            resources["CheckBoxBorderPressedBrush"] = Brush("#51000000");
            resources["CheckBoxBorderDisabledBrush"] = Brush("#51000000");
            resources["CheckBoxMarkBrush"] = Brush("#FFFFFFFF");
            resources["CheckBoxMarkDisabledBrush"] = Brush("#FFFFFFFF");
            resources["CheckBoxContentForegroundBrush"] = Brush("#E4000000");
            resources["CheckBoxContentForegroundDisabledBrush"] = Brush("#5C000000");
            resources["CheckBoxFocusBrush"] = Brush("#FF000000");
            resources["SliderTrackFillBrush"] = Brush("#72000000");
            resources["SliderTrackFillDisabledBrush"] = Brush("#51000000");
            resources["SliderTrackValueFillDisabledBrush"] = Brush("#37000000");
            resources["SliderThumbOuterBrush"] = Brush("#FFFFFFFF");
            resources["SliderThumbBorderBrush"] = Brush("#35000000");
            resources["SliderThumbValueDisabledBrush"] = Brush("#37000000");
        }
    }

    internal static void SetIconMode(string mode)
    {
        AppConfig.Set("ui_icon_mode", mode is "custom" or "accent" ? mode : "default");
        AppConfig.Flush();
        Apply(IsDark);
    }

    internal static void SetIconColor(Color color)
    {
        AppConfig.Set("ui_icon_color", "#" + color.R.ToString("X2") + color.G.ToString("X2") + color.B.ToString("X2"));
        AppConfig.Flush();
        Apply(IsDark);
    }

    internal static void ApplyCardOpacity()
    {
        try
        {
            ResourceDictionary resources = Application.Current.Resources;
            int opacity = Math.Clamp(AppConfig.Get("ui_card_opacity", 40), 0, 100);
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

    private static LinearGradientBrush GradientBrush(string startHex, string endHex)
    {
        LinearGradientBrush brush = new()
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1)
        };
        brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(startHex), 0));
        brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(startHex), 0.88));
        brush.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString(endHex), 1));
        brush.Freeze();
        return brush;
    }

    private static BitmapImage LoadIcon(string fileName)
    {
        BitmapImage icon = new(new Uri($"pack://application:,,,/MROToolkit;component/Assets/Icons/{fileName}", UriKind.Absolute));
        icon.Freeze();
        return icon;
    }

    /// <summary>应用内标题栏图标：沿用应用图标的立体 M 形状，按当前强调色着色。</summary>
    internal static ImageSource BuildAccentIcon(Color accent)
    {
        DrawingGroup group = new();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null,
            new RectangleGeometry(new Rect(0, 0, 1024, 1024))));
        group.Children.Add(AccentFacet(
            Darken(accent, 0.40), Darken(accent, 0.20),
            239.75, 876.32, 239.75, 369.11,
            239.75, 369.11, 275.35, 369.11, 339.11, 492.67, 339.11, 876.32, 239.75, 876.32));
        group.Children.Add(AccentFacet(
            Darken(accent, 0.40), Darken(accent, 0.20),
            784.25, 876.32, 695.49, 515.33,
            695.49, 515.33, 716.15, 483.04, 784.25, 483.04, 784.25, 876.32, 695.49, 876.32));
        group.Children.Add(AccentFacet(
            Lighten(accent, 0.10), Lighten(accent, 0.45),
            239.75, 876.32, 76.80, 147.68,
            76.80, 147.68, 239.75, 147.68, 239.75, 876.32, 76.80, 876.32));
        group.Children.Add(AccentFacet(
            Lighten(accent, 0.10), Lighten(accent, 0.58),
            618.26, 700.31, 333.11, 147.68,
            239.75, 147.68, 333.11, 147.68, 618.26, 700.31, 446.25, 700.31, 275.35, 369.11, 239.75, 369.11));
        group.Children.Add(AccentFacet(
            Darken(accent, 0.12), Lighten(accent, 0.58),
            599.89, 664.70, 739.22, 147.68,
            739.22, 147.68, 784.25, 147.68, 784.25, 483.04, 716.15, 483.04, 599.89, 664.70, 514.38, 498.98));
        group.Children.Add(AccentFacet(
            Lighten(accent, 0.10), Lighten(accent, 0.45),
            947.20, 876.32, 784.25, 147.68,
            784.25, 147.68, 947.20, 147.68, 947.20, 876.32, 784.25, 876.32));
        group.Children.Add(AccentOverlay(255, 255, 255, 36,
            76.80, 147.68, 95.35, 147.68, 95.35, 876.32, 76.80, 876.32));
        group.Children.Add(AccentOverlay(115, 115, 117, 31,
            76.80, 147.68, 333.11, 147.68, 333.11, 160.93, 76.80, 160.93));
        group.Children.Add(AccentOverlay(115, 115, 117, 31,
            739.22, 147.68, 947.20, 147.68, 947.20, 160.93, 739.22, 160.93));
        group.Children.Add(AccentOverlay(115, 115, 117, 36,
            76.80, 876.32, 239.75, 876.32, 239.75, 863.07, 76.80, 863.07));
        group.Children.Add(AccentOverlay(115, 115, 117, 36,
            784.25, 876.32, 947.20, 876.32, 947.20, 863.07, 784.25, 863.07));
        DrawingImage image = new(group);
        image.Freeze();
        return image;
    }

    private static GeometryDrawing AccentFacet(Color start, Color end,
        double x1, double y1, double x2, double y2, params double[] points)
    {
        LinearGradientBrush brush = new(start, end, new Point(x1, y1), new Point(x2, y2))
        {
            MappingMode = BrushMappingMode.Absolute
        };
        brush.Freeze();
        return new GeometryDrawing(brush, null, Polygon(points));
    }

    private static GeometryDrawing AccentOverlay(byte r, byte g, byte b, byte a, params double[] points)
    {
        SolidColorBrush brush = new(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return new GeometryDrawing(brush, null, Polygon(points));
    }

    private static Geometry Polygon(params double[] coordinates)
    {
        StreamGeometry geometry = new();
        using (StreamGeometryContext context = geometry.Open())
        {
            context.BeginFigure(new Point(coordinates[0], coordinates[1]), isFilled: true, isClosed: true);
            for (int i = 2; i + 1 < coordinates.Length; i += 2)
            {
                context.LineTo(new Point(coordinates[i], coordinates[i + 1]), isStroked: false, isSmoothJoin: false);
            }
        }
        geometry.Freeze();
        return geometry;
    }

    private static Color Lighten(Color color, double amount) => Mix(color, Colors.White, amount);

    private static Color Darken(Color color, double amount) => Mix(color, Colors.Black, amount);

    private static Color Mix(Color from, Color to, double amount)
    {
        return Color.FromArgb(
            (byte)Math.Round(from.A + (to.A - from.A) * amount),
            (byte)Math.Round(from.R + (to.R - from.R) * amount),
            (byte)Math.Round(from.G + (to.G - from.G) * amount),
            (byte)Math.Round(from.B + (to.B - from.B) * amount));
    }
}
