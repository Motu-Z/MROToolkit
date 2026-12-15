using MROToolkit.Hardware;
using System;
using Xunit;

namespace MROToolkit.Tests;

public class ColorfulRippleTests
{
    [Theory]
    [InlineData(5, 1.0, 0.315)]
    [InlineData(1, 1.0, 0.135)]
    [InlineData(20, 1.0, 0.99)]
    [InlineData(100, 1.0, 0.99)]
    [InlineData(5, 0.5, 0.1575)]
    public void RippleExpansion_ScalesWithSpeedAndProgress(int speed, double progress, double expected) =>
        Assert.Equal(expected, KeyboardRgb.RippleExpansion(speed, progress), 6);

    [Theory]
    [InlineData(0.0, 1.0)]
    [InlineData(20.0, 1.0)]
    [InlineData(23.0, 0.5)]
    [InlineData(26.0, 0.0)]
    [InlineData(40.0, 0.0)]
    public void RippleOpacity_FullWithinRadiusThenFades(double radius, double expected) =>
        Assert.Equal(expected, KeyboardRgb.RippleOpacity(radius), 6);

    [Fact]
    public void RippleIntensity_PeaksAtRingEdgeAndUsesGamma()
    {
        Assert.Equal(1.0, KeyboardRgb.RippleIntensity(10.0, 10.0, 1.0), 6);
        Assert.Equal(0.0, KeyboardRgb.RippleIntensity(12.2, 10.0, 1.0), 6);
        Assert.Equal(Math.Pow(0.5, 0.65), KeyboardRgb.RippleIntensity(11.1, 10.0, 1.0), 6);
        Assert.Equal(Math.Pow(0.5, 0.65), KeyboardRgb.RippleIntensity(10.0, 10.0, 0.5), 6);
    }
}
