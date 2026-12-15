using MROToolkit.Hardware;
using Xunit;

// 键心坐标/平滑/线性光与参考实现 BetterRGB-ITE8291-Adaptive 对齐。
namespace MROToolkit.Tests;

public class EffectMathTests
{
    [Theory]
    [InlineData("Esc", 0, 0, 0.0)]
    [InlineData("T", 2, 5, 5.25)]
    [InlineData("G", 3, 5, 5.375)]
    [InlineData("B", 4, 5, 5.25)]
    [InlineData("Space", 5, 7, 6.25)]
    [InlineData("AltL", 5, 2, 3.25)]
    [InlineData("AltGr", 5, 12, 9.5)]
    [InlineData("CopilotKey", 5, 12, 10.75)]
    [InlineData("CtrlL", 5, 0, 0.125)]
    [InlineData("ShiftR", 4, 18, 13.375)]
    [InlineData("Backspace", 1, 13, 13.5)]
    [InlineData("Enter", 3, 12, 13.5)]
    [InlineData("ArrowUp", 5, 7, 12.75)]
    [InlineData("ArrowLeft", 5, 6, 12.25)]
    [InlineData("ArrowRight", 5, 9, 13.25)]
    [InlineData("Numpad1", 4, 14, 15.5)]
    [InlineData("Numpad2", 5, 14, 16.5)]
    [InlineData("Numpad0", 5, 8, 16.0)]
    [InlineData("NumpadDecimal", 5, 15, 17.5)]
    [InlineData("NumpadEnter", 4, 16, 18.5)]
    public void KeyGeometryMatchesSpec(string name, int row, int col, double x) =>
        Assert.Equal(x, KeyboardRgb.ComputeKeyX(name, row, col), 6);

    [Theory]
    [InlineData("Enter", 3, 2.5)]
    [InlineData("NumpadPlus", 3, 2.5)]
    [InlineData("NumpadEnter", 4, 4.5)]
    [InlineData("ArrowUp", 5, 4.75)]
    [InlineData("ArrowLeft", 5, 5.25)]
    [InlineData("Q", 2, 2.0)]
    public void KeyHeightMatchesSpec(string name, int row, double y) =>
        Assert.Equal(y, KeyboardRgb.ComputeKeyY(name, row), 6);

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(0.25, 0.15625)]
    [InlineData(0.5, 0.5)]
    [InlineData(1.0, 1.0)]
    public void SmoothUnitMatchesSpec(double input, double expected) =>
        Assert.Equal(expected, KeyboardRgb.SmoothUnit(input), 6);

    [Theory]
    [InlineData((byte)0, 0.0)]
    [InlineData((byte)255, 1.0)]
    [InlineData((byte)128, 0.2158605)]
    [InlineData((byte)10, 0.00303527)]
    public void SrgbLinearConversionMatchesSpec(byte srgb, double expected)
    {
        Assert.Equal(expected, KeyboardRgb.SrgbToLinear(srgb), 5);
        Assert.Equal(srgb, KeyboardRgb.LinearToSrgb(KeyboardRgb.SrgbToLinear(srgb)));
    }

    [Fact]
    public void SamplePaletteLinearInterpolatesInLinearLight()
    {
        var colors = new[] { System.Drawing.Color.Red, System.Drawing.Color.Lime, System.Drawing.Color.Blue };
        KeyboardRgb.SamplePaletteLinear(colors, 0.0, out double r, out double g, out double b);
        Assert.Equal(1.0, r, 6);
        Assert.Equal(0.0, g, 6);
        Assert.Equal(0.0, b, 6);

        // 相位 1/3 对应调色板第 1 段起点，CSS wrap_unit(1/3)*3 = 1。
        KeyboardRgb.SamplePaletteLinear(colors, 1.0 / 3.0, out r, out g, out b);
        Assert.Equal(0.0, r, 6);
        Assert.Equal(1.0, g, 6);
        Assert.Equal(0.0, b, 6);

        // 半程混合：linear red → linear green 在 smooth(0.5)=0.5 处各半。
        KeyboardRgb.SamplePaletteLinear(colors, 1.0 / 6.0, out r, out g, out b);
        Assert.Equal(0.5, r, 5);
        Assert.Equal(0.5, g, 5);
        Assert.Equal(0.0, b, 6);
    }
}
