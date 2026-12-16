using MROToolkit.Hardware;
using Xunit;

// 键心坐标/平滑/线性光与参考实现 BetterRGB-ITE8291-Adaptive 对齐。
namespace MROToolkit.Tests;

public class EffectMathTests
{
    [Fact]
    public void KeyGeometryMatchesSpec()
    {
        var xCases = new (string Name, int Row, int Col, double X)[]
        {
            ("Esc", 0, 0, 0.0),
            ("T", 2, 5, 5.25),
            ("G", 3, 5, 5.375),
            ("B", 4, 5, 5.25),
            ("Space", 5, 7, 6.25),
            ("AltL", 5, 2, 3.25),
            ("AltGr", 5, 12, 9.5),
            ("CopilotKey", 5, 12, 10.75),
            ("CtrlL", 5, 0, 0.125),
            ("ShiftR", 4, 18, 13.375),
            ("Backspace", 1, 13, 13.5),
            ("Enter", 3, 12, 13.5),
            ("ArrowUp", 5, 7, 12.75),
            ("ArrowLeft", 5, 6, 12.25),
            ("ArrowRight", 5, 9, 13.25),
            ("Numpad1", 4, 14, 15.5),
            ("Numpad2", 5, 14, 16.5),
            ("Numpad0", 5, 8, 16.0),
            ("NumpadDecimal", 5, 15, 17.5),
            ("NumpadEnter", 4, 16, 18.5)
        };
        TestTable.Run("ComputeKeyX", xCases,
            c => Assert.Equal(c.X, KeyboardRgb.ComputeKeyX(c.Name, c.Row, c.Col), 6));

        var yCases = new (string Name, int Row, double Y)[]
        {
            ("Enter", 3, 2.5),
            ("NumpadPlus", 3, 2.5),
            ("NumpadEnter", 4, 4.5),
            ("ArrowUp", 5, 4.75),
            ("ArrowLeft", 5, 5.25),
            ("Q", 2, 2.0)
        };
        TestTable.Run("ComputeKeyY", yCases,
            c => Assert.Equal(c.Y, KeyboardRgb.ComputeKeyY(c.Name, c.Row), 6));
    }

    [Fact]
    public void SmoothAndSrgbConversionsMatchSpec()
    {
        var smoothCases = new (double Input, double Expected)[]
        {
            (0.0, 0.0),
            (0.25, 0.15625),
            (0.5, 0.5),
            (1.0, 1.0)
        };
        TestTable.Run("SmoothUnit", smoothCases,
            c => Assert.Equal(c.Expected, KeyboardRgb.SmoothUnit(c.Input), 6));

        var srgbCases = new (byte Srgb, double Expected)[]
        {
            ((byte)0, 0.0),
            ((byte)255, 1.0),
            ((byte)128, 0.2158605),
            ((byte)10, 0.00303527)
        };
        TestTable.Run("SrgbToLinear", srgbCases, c =>
        {
            Assert.Equal(c.Expected, KeyboardRgb.SrgbToLinear(c.Srgb), 5);
            Assert.Equal(c.Srgb, KeyboardRgb.LinearToSrgb(KeyboardRgb.SrgbToLinear(c.Srgb)));
        });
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
