using System;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Media;

namespace MROToolkit.Desktop;

/// <summary>宽屏与小窗共用的 BandBattery 电量图标映射。</summary>
internal static class BatteryGlyph
{
    private static readonly Lazy<bool> SegoeFluentIconsAvailable = new(DetectSegoeFluentIcons);

    internal static void Apply(TextBlock glyph, int percent)
    {
        glyph.FontFamily = new FontFamily(SegoeFluentIconsAvailable.Value ? "Segoe Fluent Icons" : "Segoe MDL2 Assets");
        int level = percent is < 0 or > 100 ? 0 : Math.Clamp((percent * 6 + 50) / 100, 0, 6);
        int codePoint = (SegoeFluentIconsAvailable.Value ? 0xECB9 : 0xE850) + level;
        string text = char.ConvertFromUtf32(codePoint);
        if (!string.Equals(glyph.Text, text, StringComparison.Ordinal))
        {
            glyph.Text = text;
        }
    }

    private static bool DetectSegoeFluentIcons()
    {
        try
        {
            return Fonts.SystemFontFamilies.Any(family =>
                string.Equals(family.Source, "Segoe Fluent Icons", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }
}
