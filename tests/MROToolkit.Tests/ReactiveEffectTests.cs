using MROToolkit.Hardware;
using System.Drawing;
using Xunit;

namespace MROToolkit.Tests;

public class ReactiveEffectTests
{
    [Theory]
    [InlineData("A", 65)]
    [InlineData("Q", 81)]
    [InlineData("0", 48)]
    [InlineData("F1", 112)]
    [InlineData("F12", 123)]
    [InlineData("Esc", 27)]
    [InlineData("Space", 32)]
    [InlineData("ArrowLeft", 37)]
    [InlineData("ISO_Backslash", 226)]
    [InlineData("NumLock", 144)]
    [InlineData("NumpadEnter", 232)]
    [InlineData("Numpad9", 105)]
    [InlineData("CopilotKey", 233)]
    [InlineData("Fn", 0)]
    [InlineData("FnLockCam", 0)]
    public void VirtualKeyFor_MapsKeyNames(string name, int vk) =>
        Assert.Equal(vk, KeyboardRgb.VirtualKeyFor(name));

    [Theory]
    [InlineData(0.0, 255, 0, 0)]
    [InlineData(60.0, 255, 255, 0)]
    [InlineData(90.0, 127, 255, 0)]
    [InlineData(120.0, 0, 255, 0)]
    [InlineData(180.0, 0, 255, 255)]
    [InlineData(240.0, 0, 0, 255)]
    [InlineData(300.0, 255, 0, 255)]
    [InlineData(360.0, 255, 0, 0)]
    [InlineData(-120.0, 0, 0, 255)]
    public void HueToColor_ReturnsFullSaturationHues(double hue, int r, int g, int b)
    {
        Color color = KeyboardRgb.HueToColor(hue);

        Assert.Equal((byte)r, color.R);
        Assert.Equal((byte)g, color.G);
        Assert.Equal((byte)b, color.B);
    }
}
