using MROToolkit.Hardware;
using MROToolkit.Hardware.Architecture;
using Xunit;

namespace MROToolkit.Tests;

public class EmdoorIntegrationTests
{
    [Fact]
    public void EmdoorRoutePrecedesResidualGcuAndLocalEc()
    {
        MachineIdentity identity = MachineIdentity.ForTest(board: "WUJIE Series-Lark4-LNL",
            model: "WUJIE Series", processorVendor: CpuVendorKind.Intel, gcuInstalled: true) with
        {
            WujieLnlFamily = true, EmdoorEwmiFamily = true, EmdoorEwmiAvailable = true
        };
        var available = new BackendRouter.RouteAvailability(true, false, false, true);
        Assert.Equal(MechrevoBackendKind.EmdoorEwmi, BackendRouter.Decide(identity, available).Backend);
        Assert.False(identity.TongfangFamily);
        Assert.False(GcuEcMode.UsesDirectControlByDefault(identity));
        Assert.False(FeatureVisibility.AllowsGcuModeSelection(identity));
        Assert.Single(MechrevoBackendOrder.CandidatesFor(MechrevoBackendKind.EmdoorEwmi));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, -1)]
    [InlineData(3, -1)]
    [InlineData(4, -1)]
    public void FirmwareMappingRejectsUnsupportedTiers(int visual, int firmware)
    {
        Assert.Equal(firmware, MechrevoHw.VisualToEmdoorMode(visual));
        if (firmware > 0) Assert.Equal(visual, MechrevoHw.FirmwareToVisualMode(firmware));
        Assert.Equal(-1, MechrevoHw.FirmwareToVisualMode(3));
        Assert.Equal(-1, MechrevoHw.FirmwareToVisualMode(255));
    }

    [Fact]
    public void EmdoorCapabilitiesKeepUnverifiedWritesUnavailable()
    {
        MachineIdentity identity = MachineIdentity.ForTest() with
        {
            WujieLnlFamily = true, EmdoorEwmiFamily = true
        };
        var facts = new MachineFacts(identity, BackendKind.EmdoorEwmi, BackendKind.EmdoorEwmi);
        var probe = new FeatureProbe(false, false, false, null, false, TurboModeCapability: true);
        BackendFeatureDeclaration declaration = new EmdoorEwmiBackend().Declare(facts, probe);
        Assert.Equal(FeatureAvailability.Supported, declaration.Features[FeatureId.PerformanceMode].State);
        Assert.Equal(FeatureAvailability.Supported, declaration.Features[FeatureId.PerformanceProfile].State);
        foreach (FeatureId feature in new[] { FeatureId.FanCurve, FeatureId.FanBoost, FeatureId.ChargeLimit,
                     FeatureId.GpuModeSwitch, FeatureId.ControlModeSwitch, FeatureId.SilentTurbo,
                     FeatureId.PerfTuning })
            Assert.Equal(FeatureAvailability.Unsupported, declaration.Features[feature].State);
    }
}
