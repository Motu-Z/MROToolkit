using System;
using System.Collections.Generic;

namespace MROToolkit.Hardware.Architecture;

internal sealed class Ip3WmiBackend : IBackendModule
{
    public BackendKind Kind => BackendKind.Ip3Wmi;
    public string DisplayName => "IP3 WMI";

    public BackendFeatureDeclaration Declare(MachineFacts facts, FeatureProbe probe)
    {
        var features = new Dictionary<FeatureId, FeatureDeclaration>
        {
            [FeatureId.PerformanceMode] = Wmi(facts.Backend == Kind && probe.TurboModeCapability, "PowerSwitchInterface"),
            [FeatureId.TurboMode] = Wmi(facts.Backend == Kind && probe.TurboModeCapability, "PowerSwitchInterface"),
            [FeatureId.KeyboardLight] = Wmi(facts.Backend == Kind && probe.KeyboardCapability, "SuRwECRegInterface"),
            [FeatureId.PerformanceProfile] = Wmi(false, ""),
            [FeatureId.PerfTuning] = Wmi(false, ""),
            [FeatureId.FanCurve] = Wmi(facts.Backend == Kind && probe.Ip3FanControlAvailable, "SuRwECRegInterface"),
            [FeatureId.FanBoost] = Wmi(facts.Backend == Kind && probe.Ip3FanControlAvailable, "SuRwECRegInterface"),
            [FeatureId.ChargeLimit] = Wmi(false, ""),
            [FeatureId.ControlModeSwitch] = Wmi(false, "")
        };
        return DeclarationGate.Wrap(new BackendFeatureDeclaration(Kind, features));
    }

    private static FeatureDeclaration Wmi(bool available, string className) => available
        ? new(FeatureAvailability.Supported, BackendChannel.AcpiWmi, className, new[] { "wmi:" + className })
        : new(FeatureAvailability.Unsupported, BackendChannel.None, "未发现可用的 IP3 控制通道", Array.Empty<string>());
}
