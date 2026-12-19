using System;
using MROToolkit.Hardware;
using MROToolkit.Hardware.Architecture;
using Xunit;

namespace MROToolkit.Tests;

public class FeatureGateSelfTestTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WujieLnlUsesReadOnlyTongfangEcWhenNotEmdoor(bool gcuInstalled)
    {
        MachineIdentity identity = MachineIdentity.ForTest(board: "WJ", gcuInstalled: gcuInstalled) with
        {
            TongfangFamily = true,
            WujieLnlFamily = true,
            TongfangEcProjectId = 1
        };

        BackendRouteDecision route = BackendRouter.Decide(identity);
        Assert.Equal(MechrevoBackendKind.TongfangEc, route.Backend);
        Assert.False(identity.Tongfang1020Family);

        ModelRegistryData registry = ModelRegistryData.Load();
        var manifest = registry.MatchManifest(identity, out _);
        Assert.NotNull(manifest);
        Assert.Equal("wujie-lnl", manifest.Id);
        Assert.Equal(ChannelDecisionKind.Absent, manifest.Decide("fanRpm", "ec").Kind);
        Assert.Equal(ChannelDecisionKind.Absent, manifest.Decide("fanCurve", "ec").Kind);
        Assert.NotEqual("wujie-lnl", registry.MatchManifest(identity with { WujieLnlFamily = false }, out _)?.Id);

        var facts = new MachineFacts(identity, BackendKind.TongfangEc, BackendKind.TongfangEc);
        var probe = new FeatureProbe(false, false, false, null, false);
        foreach (FeatureId feature in new[] { FeatureId.ControlModeSwitch, FeatureId.PerformanceMode,
                     FeatureId.FanBoost, FeatureId.FanCurve, FeatureId.KeyboardLight, FeatureId.ChargeLimit })
        {
            Assert.False(FeatureGate.Resolve(FeatureGate.Get(feature, facts, probe), legacySupport: true));
        }
    }

    [Fact]
    public void EmdoorWujieLnlDoesNotRouteToTongfangEc()
    {
        MachineIdentity identity = MachineIdentity.ForTest(
            board: "WUJIE Series-Lark4-LNL",
            model: "WUJIE Series",
            gcuInstalled: true) with
        {
            TongfangFamily = false,
            WujieLnlFamily = true,
            EmdoorEwmiFamily = true,
            EmdoorEwmiAvailable = true,
            EmdoorEwmiSource = "board:Lark4-LNL"
        };

        BackendRouteDecision route = BackendRouter.Decide(identity);
        Assert.Equal(MechrevoBackendKind.EmdoorEwmi, route.Backend);
    }

    [Fact]
    public void SelfTestIgnoresAndRestoresRuntimeLocalEvidenceProvider()
    {
        Func<FeatureId, bool?> runtime = _ => true;
        var saved = FeatureGate.LocalChannelEvidenceProvider;
        FeatureGate.LocalChannelEvidenceProvider = runtime;
        try
        {
            string report = FeatureGate.RunSelfTest();
            Assert.Contains("[功能门控自测] PASS=", report);
            Assert.Contains("PASS mifs-keyboard-no-evidence", report);
            Assert.Contains("PASS gcu-keyboard-no-evidence", report);
            Assert.Contains("PASS undeclared-feature", report);
            Assert.Same(runtime, FeatureGate.LocalChannelEvidenceProvider);
        }
        finally
        {
            FeatureGate.LocalChannelEvidenceProvider = saved;
        }
    }
}
