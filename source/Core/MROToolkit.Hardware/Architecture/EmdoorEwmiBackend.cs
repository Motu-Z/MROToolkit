using System;
using System.Collections.Generic;

namespace MROToolkit.Hardware.Architecture;

internal sealed class EmdoorEwmiBackend : IBackendModule
{
    public BackendKind Kind => BackendKind.EmdoorEwmi;
    public string DisplayName => "Emdoor EWMI";

    public BackendFeatureDeclaration Declare(MachineFacts facts, FeatureProbe probe)
    {
        bool ready = facts.Backend == Kind && probe.TurboModeCapability;
        var features = new Dictionary<FeatureId, FeatureDeclaration>();
        foreach (FeatureId feature in Enum.GetValues<FeatureId>())
            features[feature] = new(FeatureAvailability.Unsupported, BackendChannel.None,
                "当前 EWMI 协议未提供此控制", new[] { "wmi:EWMI" });
        foreach (FeatureId feature in new[] { FeatureId.PerformanceMode, FeatureId.TurboMode })
            features[feature] = new(ready ? FeatureAvailability.Supported : FeatureAvailability.Unknown,
                BackendChannel.AcpiWmi, ready ? "EWMI 两档性能模式" : "EWMI 通道未就绪",
                new[] { "wmi:OemWMIMethod" });
        foreach (FeatureId feature in new[] { FeatureId.PerformanceProfile,
                     FeatureId.DisplayEffect, FeatureId.ColorCalibration, FeatureId.RefreshRate })
            features[feature] = new(FeatureAvailability.Supported, BackendChannel.Local,
                "Windows 本地配置", new[] { "windows:local" });
        return DeclarationGate.Wrap(new BackendFeatureDeclaration(Kind, features));
    }
}
