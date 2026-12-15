using System.IO;
using MROToolkit.Hardware;
using MROToolkit.Mode;
using Xunit;

namespace MROToolkit.Tests;

public class CorePolicyTests
{
    [Fact]
    public void EmbeddedRegistryContainsExpectedPlatforms()
    {
        using var stream = typeof(ModelRegistryData).Assembly.GetManifestResourceStream(ModelRegistryData.ResourceName);
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        var registry = ModelRegistryData.Parse(reader.ReadToEnd());
        Assert.True(registry.PlatformCodes.Count >= ModelRegistryData.PlatformCodeCount);
        Assert.Contains("PF", registry.PlatformCodeSet);
        Assert.Contains(50, registry.DgpuGenerations);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{}")]
    public void InvalidRegistryIsRejected(string json) =>
        Assert.Throws<ModelRegistryDataException>(() => ModelRegistryData.Parse(json));

    [Theory]
    [InlineData(30, 1500)]
    [InlineData(50, 2500)]
    [InlineData(80, 3500)]
    public void FanCurveInterpolatesWithinHardwareLimits(int temperature, int expected)
    {
        FanCurvePoint[] points = [new(40, 1000), new(60, 4000)];
        Assert.Equal(expected, FanCurveEngine.InterpolateRpm(points, temperature, 1500, 3500));
    }

    [Fact]
    public void RaisingPl1RespectsPl2Ceiling()
    {
        var range = new PowerLimitOrder.Range(5, 120);
        Assert.True(PowerLimitOrder.TryLink(PowerLimitOrder.Field.Pl1, 100, 50, 110,
            range, new(5, 80), range, out var pl1, out var pl2, out var pl4, out _, out _));
        Assert.Equal(80, pl1);
        Assert.Equal(80, pl2);
        Assert.Equal(110, pl4);
    }

    [Theory]
    [InlineData(0, false, "DGPU_DIRECT_CONNECT_TOGGLE_IGPU")]
    [InlineData(1, true, "DGPU_DIRECT_CONNECT_TOGGLE_OFF")]
    [InlineData(2, true, "DGPU_DIRECT_CONNECT_TOGGLE_ON")]
    public void RestartSelectsOneDisplayRoute(int mode, bool direct, string expected)
    {
        var payload = Assert.Single(MechrevoService.CreateGpuRestartTargetPayloads(mode, direct));
        Assert.Equal(expected, payload["Action"]);
    }
}
