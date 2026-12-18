using System.IO;
using System.Linq;
using MROToolkit.Hardware;
using MROToolkit.Display;
using MROToolkit.Helpers;
using MROToolkit.Mode;
using Xunit;

namespace MROToolkit.Tests;

public class CorePolicyTests
{
    [Fact]
    public void ScreenBlankWaitsForNewInputWithoutADurationLimit()
    {
        Assert.False(VirtualDisplayBlank.ShouldRestoreForInput(100, 100));
        Assert.True(VirtualDisplayBlank.ShouldRestoreForInput(100, 101));
        Assert.True(VirtualDisplayBlank.ShouldRestoreForInput(uint.MaxValue, 0));
    }

    [Fact]
    public void ScreenBlankDistinguishesEmbeddedVirtualAndExternalOutputs()
    {
        var internalOutputs = new[]
        {
            DisplayNative.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL,
            DisplayNative.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_LVDS,
            DisplayNative.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED,
            DisplayNative.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INDIRECT_VIRTUAL
        };
        foreach (var output in internalOutputs) Assert.False(DisplayNative.IsActiveExternalOutput(output));
        Assert.True(DisplayNative.IsActiveExternalOutput(DisplayNative.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_HDMI));
        Assert.True(DisplayNative.IsActiveExternalOutput(DisplayNative.DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EXTERNAL));
    }

    [Fact]
    public void CpuFrequencySamplerRejectsValuesAboveKnownOrFallbackLimit()
    {
        var cases = new (double Mhz, int BaseMhz, int ReportedMaxMhz, bool Expected)[]
        {
            (5400, 2880, 0, true),
            (5760, 2880, 0, true),
            (6000, 2880, 0, false),
            (5940, 2880, 5400, true),
            (5941, 2880, 5400, false)
        };
        TestTable.Run("IsWithinPlausibleRange", cases,
            c => Assert.Equal(c.Expected, CpuFrequencySampler.IsWithinPlausibleRange(c.Mhz, c.BaseMhz, c.ReportedMaxMhz)));
    }

    [Theory]
    [InlineData(0x00, 0x00, 1)]
    [InlineData(0x40, 0x00, 1)]
    [InlineData(0xA0, 0x00, 0)]
    [InlineData(0xE0, 0x00, 0)]
    [InlineData(0x10, 0x00, 2)]
    [InlineData(0x50, 0x00, 2)]
    [InlineData(0x00, 0x40, 3)]
    [InlineData(0x90, 0x00, -1)]
    [InlineData(0xFF, 0x00, -1)]
    [InlineData(0x00, 0xFF, -1)]
    public void WujieLnlModeReadbackPreservesBoostAndRejectsInvalidValues(int mode, int flags, int expected)
    {
        Assert.Equal(expected, WujieLnlTelemetry.DecodeOperatingMode((byte)mode, (byte)flags));
        Assert.Equal(-1, WujieLnlTelemetry.PowerValue(0));
        Assert.Equal(-1, WujieLnlTelemetry.PowerValue(255));
        Assert.Equal(30, WujieLnlTelemetry.PowerValue(30));
    }

    [Theory]
    [InlineData(true, 2, true, true)]
    [InlineData(true, 2, false, false)]
    [InlineData(false, 2, true, false)]
    [InlineData(true, 1, true, false)]
    public void WujieLnlCandidateRequiresWujieAndLunarLake(bool wujieProduct, int vendor,
        bool lunarLakeCpu, bool expected)
    {
        Assert.Equal(expected, MachineIdentity.IsWujieLnlCandidate(wujieProduct, (CpuVendorKind)vendor, lunarLakeCpu));
    }

    [Fact]
    public void EmdoorPlatformMatchesOnlyWujieLnlBoardOrBios()
    {
        Assert.True(MachineIdentity.IsEmdoorWujieLnlPlatform(
            "WUJIE Series", "WUJIE Series-Lark4-LNL", "EM_LNL326_V1.0.21"));
        Assert.True(MachineIdentity.IsEmdoorWujieLnlPlatform(
            "无界 14 2026", "Other", "EM_LNL326_V1.0.19"));
        Assert.False(MachineIdentity.IsEmdoorWujieLnlPlatform(
            "Other", "GM5HG0A", "EM_LNL326_V1.0.21"));
        Assert.False(MachineIdentity.IsEmdoorWujieLnlPlatform(
            "WUJIE 14X", "WUJIE 14X", "N.1.04"));
    }

    [Theory]
    [InlineData(true, 0, 1)]
    [InlineData(true, 1, 2)]
    [InlineData(true, 2, -1)]
    [InlineData(false, 0, 2)]
    [InlineData(false, 1, 3)]
    [InlineData(false, 2, 1)]
    public void XingyaoPerformanceMappingUsesThePlatformModeCount(bool twoModes, int visualMode, int firmwareMode)
    {
        Assert.Equal(firmwareMode, XingyaoPerformanceMode.ToFirmwareMode(visualMode, twoModes));
        if (firmwareMode >= 0)
            Assert.Equal(visualMode, XingyaoPerformanceMode.FromFirmwareMode(firmwareMode, twoModes));
        Assert.Equal(-1, XingyaoPerformanceMode.FromFirmwareMode(0, twoModes));
        if (twoModes)
            Assert.Equal(-1, XingyaoPerformanceMode.FromFirmwareMode(3, twoModes));
    }


    [Fact]
    public void AperfMperfRatioHandlesCounterWrapAndRangeChecks()
    {
        Assert.True(IntelAperfFrequencyReader.TryComputeMhz(
            2880, 5760,
            uint.MaxValue - 50, uint.MaxValue - 100,
            100, 200, out double wrapped));
        Assert.InRange(wrapped, 5700, 5850);

        Assert.False(IntelAperfFrequencyReader.TryComputeMhz(
            2880, 5760,
            1000, 1000,
            3000, 5600, out _));
    }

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

    [Fact]
    public void InvalidRegistryIsRejected()
    {
        TestTable.Run("Parse", new[] { "{", "{}" },
            json => Assert.Throws<ModelRegistryDataException>(() => ModelRegistryData.Parse(json)));
    }

    [Fact]
    public void Tongfang1020ProfileAndRouteAreWired()
    {
        var identity = MachineIdentity.ForTest(board: "GK5CN6Z", ecProjectId: 0x06);
        Assert.True(identity.TongfangFamily);
        Assert.True(identity.Tongfang1020Family);
        Assert.True(identity.Tongfang1020EcReady);

        var manifest = ModelRegistryData.Load().MatchManifest(identity, out string reason);
        Assert.Equal("tongfang-1020-ec", manifest?.Id);
        Assert.Equal("ecProject=0x06", reason);
        Assert.Equal(ChannelDecisionKind.Supported, manifest!.Decide("fanRpm", "ec").Kind);
        Assert.True(manifest.TryGetChannel("performanceMode", out ChannelBinding performance));
        Assert.Equal("ec", performance.Channel);
        Assert.Equal("fanctl-1020", performance.Param("protocol"));
        Assert.False(manifest.IsNone("customMode"));
        Assert.True(manifest.TryGetChannel("customMode", out ChannelBinding customMode));
        Assert.Equal("local", customMode.Channel);
        Assert.True(manifest.TryGetChannel("fanCurve", out ChannelBinding fanCurve));
        Assert.Equal("1", fanCurve.Param("fivePoint"));
        Assert.Equal("0x743", fanCurve.Param("base"));

        var decision = BackendRouter.Decide(identity);
        Assert.Equal(MechrevoBackendKind.TongfangEc, decision.Backend);
        Assert.Equal(11, decision.RuleIndex);
    }

    [Fact]
    public void UnrecognizedWujie16ModelWithoutTongfangEvidenceRemainsUnclassified()
    {
        var identity = MachineIdentity.ForTest(
            board: "WUJIE16 Pro",
            model: "WUJIE16 Pro",
            generation: "Gen30",
            processorVendor: CpuVendorKind.Intel);

        Assert.False(identity.TongfangFamily);
    }

    [Fact]
    public void X10TiSUsesLocalEcRouteWhileWaitingForItsDriver()
    {
        var identity = MachineIdentity.ForTest(board: "GM7MPHS", model: "X10Ti-S Series GM7MPHS", gcuInstalled: true);
        var availability = BackendRouter.RouteAvailability.None with { GcuReachable = true };

        Assert.False(identity.Tongfang1020EcReady);
        Assert.True(GcuEcMode.UsesDirectControlByDefault(identity));
        Assert.True(OfficialConsoleIsolation.SupportsDirectTakeover(identity));
        Assert.False(FeatureVisibility.AllowsGcuModeSelection(identity));
        Assert.Equal(MechrevoBackendKind.TongfangEc, BackendRouter.Decide(identity, availability).Backend);
        var manifest = ModelRegistryData.Load().MatchManifest(identity, out string reason);
        Assert.Equal("tongfang-1020-ec", manifest?.Id);
        Assert.Equal("model=X10Ti-S", reason);
        Assert.Equal(ChannelDecisionKind.Supported, manifest!.Decide("performanceMode", "ec").Kind);
        Assert.True(manifest.TryGetChannel("fanCurve", out ChannelBinding fanCurve));
        Assert.Equal("1", fanCurve.Param("fivePoint"));

        var ready = identity with { TongfangEcProjectId = 0x06 };
        Assert.True(ready.Tongfang1020EcReady);
        Assert.Equal(MechrevoBackendKind.TongfangEc, BackendRouter.Decide(ready, availability).Backend);
        Assert.False((identity with { Model = "Other" }).Tongfang1020Family);
    }

    [Theory]
    [InlineData("LAPKC71F", "NUC X15", false)]
    [InlineData("LAPKC71F", "NUC X15", true)]
    [InlineData("Other", "UMI 30", false)]
    [InlineData("Other", "UMI 30", true)]
    public void NucUmiUsesDirectEcWithOfficialConsoleTakeover(string board, string model, bool gcuInstalled)
    {
        var identity = MachineIdentity.ForTest(board: board, model: model,
            processorVendor: CpuVendorKind.Intel, gcuInstalled: gcuInstalled);
        Assert.True(identity.IsIntelNuc || identity.IsUmi);
        var availability = BackendRouter.RouteAvailability.None with { NucLocalReady = true, GcuReachable = true };
        Assert.Equal(MechrevoBackendKind.NucUmiLocal, BackendRouter.Decide(identity, availability).Backend);
        Assert.True(GcuEcMode.UsesDirectControlByDefault(identity));
        Assert.True(OfficialConsoleIsolation.SupportsDirectTakeover(identity));
        Assert.False(FeatureVisibility.AllowsGcuModeSelection(identity));

        var facts = new MROToolkit.Hardware.Architecture.MachineFacts(identity,
            MROToolkit.Hardware.Architecture.BackendKind.NucUmiLocal,
            MROToolkit.Hardware.Architecture.BackendKind.NucUmiLocal);
        var probe = new MROToolkit.Hardware.Architecture.FeatureProbe(false, false, false, null, false);
        var curve = MROToolkit.Hardware.Architecture.FeatureGate.Get(
            MROToolkit.Hardware.Architecture.FeatureId.FanCurve, facts, probe);
        Assert.Equal(MROToolkit.Hardware.FeatureAvailability.Supported, curve.State);
        Assert.Equal(MROToolkit.Hardware.Architecture.BackendChannel.Local, curve.Channel);
        var controlMode = MROToolkit.Hardware.Architecture.FeatureGate.Get(
            MROToolkit.Hardware.Architecture.FeatureId.ControlModeSwitch, facts, probe);
        Assert.Equal(MROToolkit.Hardware.FeatureAvailability.Unsupported, controlMode.State);
    }

    [Fact]
    public void Tongfang1020LocalProfilePlansEcWrites()
    {
        var settings = new PerfModeSettings
        {
            Pl1 = 55,
            Pl2 = 65,
            Pl4 = 85,
            CpuFanDuty = Enumerable.Repeat(60, 16).ToArray()
        };
        var mode = new PerfModeDefinition("custom1", PerfModeKind.Custom, null, settings);
        var caps = new PerfModeCapabilities
        {
            SupportsFirmwareSlot = false,
            SupportsWmiPowerFields = true,
            SupportsLocalEcPowerLimits = true,
            SupportsFivePointFanCurve = true,
            SupportsPl1 = true,
            SupportsPl2 = true,
            SupportsPl4 = true,
            SupportsFanCurve = true
        };

        var steps = PerfModeApplyPlanner.Build(mode, new FirmwareSlotPlan(0, true, "test"), caps);
        Assert.DoesNotContain(steps, step => step.Kind == PerfApplyStepKind.SwitchFirmwareSlot);
        Assert.Equal(new[] { "PL1", "PL2", "PL4" },
            steps.Where(step => step.WireKey is "PL1" or "PL2" or "PL4").Select(step => step.WireKey));
        var curve = Assert.Single(steps, step => step.Kind == PerfApplyStepKind.WriteFanCurve);
        Assert.True(curve.IsCpuCurve);
        Assert.DoesNotContain(steps, step => step.Kind == PerfApplyStepKind.ApplyGpuOverclock);

        var shared = PerfModeApplyPlanner.BuildSharedBuiltIn(
            new PerfModeDefinition("turbo", PerfModeKind.Turbo, null, settings), caps);
        Assert.Equal(PerfApplyStepKind.SwitchBuiltIn, shared[0].Kind);
        Assert.Equal(3, shared.Count(step => step.WireKey is "PL1" or "PL2" or "PL4"));
        Assert.Single(shared, step => step.Kind == PerfApplyStepKind.WriteFanCurve);

        var defaultBuiltIn = new PerfModeDefinition("balanced", PerfModeKind.Balanced, null, settings);
        var defaultSteps = PerfModeApplyPlanner.Build(defaultBuiltIn, null, caps);
        Assert.DoesNotContain(defaultSteps, step => step.WireKey is "PL1" or "PL2" or "PL4");
        Assert.DoesNotContain(defaultSteps, step => step.Kind == PerfApplyStepKind.WriteFanCurve);
    }

    [Fact]
    public void Tongfang1020PerformanceModeUsesFirmwareDefaults()
    {
        Assert.True(TongfangEcLegacyPerformanceMode.TryDecodeMode(0x00, out int balanced));
        Assert.True(TongfangEcLegacyPerformanceMode.TryDecodeMode(0x40, out int balancedBoost));
        Assert.True(TongfangEcLegacyPerformanceMode.TryDecodeMode(0x10, out int turbo));
        Assert.True(TongfangEcLegacyPerformanceMode.TryDecodeMode(0x50, out int turboBoost));
        Assert.True(TongfangEcLegacyPerformanceMode.TryDecodeMode(0xA0, out int silent));
        Assert.True(TongfangEcLegacyPerformanceMode.TryDecodeMode(0xE0, out int silentBoost));
        Assert.False(TongfangEcLegacyPerformanceMode.TryDecodeMode(0x90, out _));
        Assert.Equal(new[] { 0, 0, 1, 1, 2, 2 }, new[] { balanced, balancedBoost, turbo, turboBoost, silent, silentBoost });
        Assert.Equal(0x40, TongfangEcLegacyPerformanceMode.MergeModeBits(0x40, 0x00));
        Assert.Equal(0x50, TongfangEcLegacyPerformanceMode.MergeModeBits(0xE0, 0x10));
        Assert.Equal(0xE0, TongfangEcLegacyPerformanceMode.MergeModeBits(0x50, 0xA0));

        byte[] gaming = [45, 54, 60];
        byte[] office = [25, 30, 40];
        Assert.True(TongfangEcLegacyPerformanceMode.TryBuildPlan(0, ac: true, gaming, office,
            out byte balancedMode, out byte[] balancedPl, out _));
        Assert.Equal(0x00, balancedMode);
        Assert.Equal(gaming, balancedPl);

        Assert.True(TongfangEcLegacyPerformanceMode.TryBuildPlan(2, ac: true, gaming, office,
            out byte silentMode, out byte[] silentPl, out _));
        Assert.Equal(0xA0, silentMode);
        Assert.Equal(office, silentPl);

        Assert.True(TongfangEcLegacyPerformanceMode.TryBuildPlan(1, ac: true, gaming, office,
            out byte turboMode, out byte[] turboPl, out _));
        Assert.Equal(0x10, turboMode);
        Assert.Equal(new byte[3], turboPl);

        Assert.True(TongfangEcLegacyPerformanceMode.TryBuildPlan(0, ac: false, gaming, office,
            out _, out byte[] dcPl, out _));
        Assert.Equal(new byte[3], dcPl);
        Assert.False(TongfangEcLegacyPerformanceMode.TryBuildPlan(3, ac: true, gaming, office,
            out _, out _, out _));
    }

    [Fact]
    public void FanCurveInterpolatesWithinHardwareLimits()
    {
        var cases = new (int Temperature, int Expected)[]
        {
            (30, 1500),
            (50, 2500),
            (80, 3500)
        };
        TestTable.Run("InterpolateRpm", cases, c =>
        {
            FanCurvePoint[] points = [new(40, 1000), new(60, 4000)];
            Assert.Equal(c.Expected, FanCurveEngine.InterpolateRpm(points, c.Temperature, 1500, 3500));
        });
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

    [Fact]
    public void RestartSelectsOneDisplayRoute()
    {
        var cases = new (int Mode, bool Direct, string Expected)[]
        {
            (0, false, "DGPU_DIRECT_CONNECT_TOGGLE_IGPU"),
            (1, true, "DGPU_DIRECT_CONNECT_TOGGLE_OFF"),
            (2, true, "DGPU_DIRECT_CONNECT_TOGGLE_ON")
        };
        TestTable.Run("GpuRestart", cases, c =>
        {
            var payload = Assert.Single(MechrevoService.CreateGpuRestartTargetPayloads(c.Mode, c.Direct));
            Assert.Equal(c.Expected, payload["Action"]);
        });
    }

    [Fact]
    public void CopilotKeySwitchOnlyAppearsOnSupportedTongfangModels()
    {
        Assert.True(TongfangCopilotKey.IsSupported(
            MachineIdentity.ForTest(board: "GM5HG0A", model: "Yilong 15 Pro", generation: "Gen50")));
        Assert.False(TongfangCopilotKey.IsSupported(
            MachineIdentity.ForTest(board: "GM5HG0A", model: "Yilong 15 Pro", generation: "Gen40")));
        Assert.False(TongfangCopilotKey.IsSupported(
            MachineIdentity.ForTest(board: "GM5HG0A", model: "Yilong 15 Pro", generation: "Gen30")));

        Assert.False(TongfangCopilotKey.IsSupported(
            MachineIdentity.ForTest(board: "LAPKC71F", model: "NUC X15",
                processorVendor: CpuVendorKind.Intel, gcuInstalled: true)));
        Assert.False(TongfangCopilotKey.IsSupported(
            MachineIdentity.ForTest(board: "Other", model: "UMI 30",
                processorVendor: CpuVendorKind.Intel, gcuInstalled: true)));

        var wujieX = MachineIdentity.ForTest(
            board: "WUJIE14-GX6HRXL", model: "WUJIE 14X Pro",
            processorVendor: CpuVendorKind.Amd, generation: "NoDgpu") with
        {
            WujieBoard = WujieBoardKind.XSeries
        };
        Assert.False(TongfangCopilotKey.IsSupported(wujieX, "AMD Ryzen 7 7840HS with Radeon Graphics"));
        Assert.False(TongfangCopilotKey.IsSupported(wujieX, "AMD Ryzen 7 8845HS with Radeon Graphics"));
        Assert.True(TongfangCopilotKey.IsSupported(wujieX, "AMD Ryzen AI 9 365 w/ Radeon 880M"));

        Assert.False(TongfangCopilotKey.IsSupported(
            MachineIdentity.ForTest(board: "P916F", model: "XINGYAO 14", generation: "Gen50")));
    }
}
