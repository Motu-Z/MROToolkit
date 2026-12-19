using System.Linq;
using MROToolkit.Mode;
using Xunit;

namespace MROToolkit.Tests;

public class EmdoorModePolicyTests
{
    [Fact]
    public void EmdoorCapabilitiesDisableAllHardwareControls()
    {
        PerfModeCapabilities caps = PerfModeCapabilities.EmdoorEwmiOnly;

        Assert.True(caps.SoftwareCustomOnly);
        Assert.False(caps.SupportsFirmwareSlot);
        Assert.False(caps.SupportsSmuPowerControls);
        Assert.False(caps.WujieSmuLocalOnly);
        Assert.False(caps.SupportsPl1);
        Assert.False(caps.SupportsPl2);
        Assert.False(caps.SupportsPl4);
        Assert.False(caps.SupportsTcc);
        Assert.False(caps.SupportsTgp);
        Assert.False(caps.SupportsDynamicBoost);
        Assert.False(caps.UsesLinkedGpuPower);
        Assert.False(caps.SupportsGpuOverclock);
        Assert.False(caps.SupportsFanCurve);
        Assert.False(caps.SupportsFanBoost);
        Assert.False(caps.SupportsFanSwitchSpeed);
        Assert.False(caps.SupportsTurboSubMode);
        Assert.False(caps.SupportsWmiPowerFields);
        Assert.False(caps.SupportsDirectGpuOverclock);
    }

    [Fact]
    public void EmdoorSoftwareCustomPlansOnlyWindowsSystemSteps()
    {
        var mode = new PerfModeDefinition("custom1", PerfModeKind.Custom, null, new PerfModeSettings
        {
            Pl1 = 65,
            Pl2 = 65,
            Pl4 = 100,
            TccOn = true,
            TccTarget = 95,
            GpuTgp = 100,
            GpuDynamicBoost = 10,
            GpuDynamicBoostOn = true,
            CpuFanDuty = Enumerable.Repeat(50, 16).ToArray(),
            GpuFanDuty = Enumerable.Repeat(50, 16).ToArray(),
            FanBoost = true,
            WindowsPowerMode = 1,
            PowerPlanGuid = "381b4222-f694-41f0-9685-ff5bb260df2e",
            CpuBoost = 2,
            ProcessorMaxFreqAc = 4000,
            ProcessorMaxFreqDc = 3000
        });

        var steps = PerfModeApplyPlanner.Build(
            mode,
            new FirmwareSlotPlan(0, NeedsParameterWrite: true, "test"),
            PerfModeCapabilities.EmdoorEwmiOnly,
            includeSwitch: true,
            routeOverride: PerfModeRoute.FirmwareSlot);

        Assert.DoesNotContain(steps, step => step.Kind is
            PerfApplyStepKind.SwitchFirmwareSlot
            or PerfApplyStepKind.WriteFirmwareField
            or PerfApplyStepKind.WriteFanCurve
            or PerfApplyStepKind.ApplyFanBoost
            or PerfApplyStepKind.ApplyGpuOverclock);
        Assert.Contains(steps, step => step.Kind == PerfApplyStepKind.ApplyPowerPlan);
        Assert.Contains(steps, step => step.Kind == PerfApplyStepKind.ApplyPowerOverlay);
        if (!ModeSystemSnapshot.ApuGuardOwnsBoost())
        {
            Assert.Contains(steps, step => step.Kind == PerfApplyStepKind.ApplyCpuBoost);
        }
        Assert.Contains(steps, step => step.Kind == PerfApplyStepKind.ApplyProcessorMaxFreq);
    }

    [Fact]
    public void EmdoorBuiltInModesUseTwoModeFirmwareMapping()
    {
        var balanced = new PerfModeDefinition("balanced", PerfModeKind.Balanced, null, PerfModeSettings.Default);
        var turbo = new PerfModeDefinition("turbo", PerfModeKind.Turbo, null, PerfModeSettings.Default);

        Assert.Equal(1, PerfModeMapping.ToFirmwareOperatingMode(balanced.Kind));
        Assert.Equal(2, PerfModeMapping.ToFirmwareOperatingMode(turbo.Kind));
        Assert.Equal(PerfModeKind.Balanced, PerfModeMapping.FromFirmware(1, silentTurbo: false));
        Assert.Equal(PerfModeKind.Turbo, PerfModeMapping.FromFirmware(2, silentTurbo: false));

        var balancedSteps = PerfModeApplyPlanner.Build(balanced, null, PerfModeCapabilities.EmdoorEwmiOnly);
        Assert.Contains(balancedSteps, step => step.Kind == PerfApplyStepKind.SwitchBuiltIn
            && step.Number == (int)PerfModeKind.Balanced);
        Assert.DoesNotContain(balancedSteps, step => step.Kind == PerfApplyStepKind.SwitchTurboSubMode);

        var turboSteps = PerfModeApplyPlanner.Build(turbo, null, PerfModeCapabilities.EmdoorEwmiOnly);
        Assert.Contains(turboSteps, step => step.Kind == PerfApplyStepKind.SwitchBuiltIn
            && step.Number == (int)PerfModeKind.Turbo);
        Assert.DoesNotContain(turboSteps, step => step.Kind == PerfApplyStepKind.SwitchTurboSubMode);
    }

    [Fact]
    public void LocalApplyOutcomeCountsSystemOnlySuccessButNotFailure()
    {
        var plan = new PerfApplyStep(PerfApplyStepKind.ApplyPowerPlan, Value: "381b4222-f694-41f0-9685-ff5bb260df2e");
        var boost = new PerfApplyStep(PerfApplyStepKind.ApplyCpuBoost, Number: 2, Curve: new[] { 2 });

        var ok = new PerfApplyOutcome("custom1", new[]
        {
            new PerfApplyStepOutcome(plan, PerfApplyResult.Confirmed),
            new PerfApplyStepOutcome(boost, PerfApplyResult.Confirmed)
        })
        {
            LocalApply = true
        };
        Assert.True(ok.ModeSwitched);

        var failed = new PerfApplyOutcome("custom1", new[]
        {
            new PerfApplyStepOutcome(plan, PerfApplyResult.Failed, "write rejected")
        })
        {
            LocalApply = true
        };
        Assert.False(failed.ModeSwitched);
    }
}
