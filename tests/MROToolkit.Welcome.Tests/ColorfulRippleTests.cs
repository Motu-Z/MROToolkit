using MROToolkit.Hardware;
using System;
using Xunit;

namespace MROToolkit.Tests;

public class ColorfulRippleTests
{
    [Fact]
    public void RippleExpansionScalesWithSpeedAndProgress()
    {
        var cases = new (int Speed, double Progress, double Expected)[]
        {
            (5, 1.0, 0.315),
            (1, 1.0, 0.135),
            (20, 1.0, 0.99),
            (100, 1.0, 0.99),
            (5, 0.5, 0.1575)
        };
        TestTable.Run("RippleExpansion", cases,
            c => Assert.Equal(c.Expected, KeyboardRgb.RippleExpansion(c.Speed, c.Progress), 6));
    }

    [Fact]
    public void RippleOpacityIsFullWithinRadiusThenFades()
    {
        var cases = new (double Radius, double Expected)[]
        {
            (0.0, 1.0),
            (20.0, 1.0),
            (23.0, 0.5),
            (26.0, 0.0),
            (40.0, 0.0)
        };
        TestTable.Run("RippleOpacity", cases,
            c => Assert.Equal(c.Expected, KeyboardRgb.RippleOpacity(c.Radius), 6));
    }

    [Fact]
    public void RippleIntensity_PeaksAtRingEdgeAndUsesGamma()
    {
        Assert.Equal(1.0, KeyboardRgb.RippleIntensity(10.0, 10.0, 1.0), 6);
        Assert.Equal(0.0, KeyboardRgb.RippleIntensity(12.2, 10.0, 1.0), 6);
        Assert.Equal(Math.Pow(0.5, 0.65), KeyboardRgb.RippleIntensity(11.1, 10.0, 1.0), 6);
        Assert.Equal(Math.Pow(0.5, 0.65), KeyboardRgb.RippleIntensity(10.0, 10.0, 0.5), 6);
    }
}
