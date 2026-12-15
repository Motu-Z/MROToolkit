using MROToolkit.Hardware;
using System.Drawing;
using Xunit;

namespace MROToolkit.Tests;

public class ReactiveEffectTests
{
    [Fact]
    public void VirtualKeyFor_MapsKeyNames()
    {
        var cases = new (string Name, int Vk)[]
        {
            ("A", 65),
            ("Q", 81),
            ("0", 48),
            ("F1", 112),
            ("F12", 123),
            ("Esc", 27),
            ("Space", 32),
            ("ArrowLeft", 37),
            ("ISO_Backslash", 226),
            ("NumLock", 144),
            ("NumpadEnter", 232),
            ("Numpad9", 105),
            ("CopilotKey", 233),
            ("Fn", 0),
            ("FnLockCam", 0)
        };
        TestTable.Run("VirtualKeyFor", cases,
            c => Assert.Equal(c.Vk, KeyboardRgb.VirtualKeyFor(c.Name)));
    }

    [Fact]
    public void HueToColor_ReturnsFullSaturationHues()
    {
        var cases = new (double Hue, int R, int G, int B)[]
        {
            (0.0, 255, 0, 0),
            (60.0, 255, 255, 0),
            (90.0, 127, 255, 0),
            (120.0, 0, 255, 0),
            (180.0, 0, 255, 255),
            (240.0, 0, 0, 255),
            (300.0, 255, 0, 255),
            (360.0, 255, 0, 0),
            (-120.0, 0, 0, 255)
        };
        TestTable.Run("HueToColor", cases, c =>
        {
            Color color = KeyboardRgb.HueToColor(c.Hue);

            Assert.Equal((byte)c.R, color.R);
            Assert.Equal((byte)c.G, color.G);
            Assert.Equal((byte)c.B, color.B);
        });
    }
}
