using System;
using System.Collections.Generic;

namespace MROToolkit.Hardware.Architecture;

/// <summary>
/// 无界 16 Pro 后端声明：OEM WMI 三档性能模式，CPU 自定义功耗由本机 MSR 承担，
/// 其余厂商控制（风扇曲线 / 强冷 / 限充 / 灯光 / 显卡切换）都未接入。
/// </summary>
internal sealed class Wujie16ProBackend : IBackendModule
{
	public BackendKind Kind => BackendKind.Wujie16ProWmi;

	public string DisplayName => "Wujie 16 Pro OEM WMI";

	public BackendFeatureDeclaration Declare(MachineFacts facts, FeatureProbe probe)
	{
		bool ready = facts.Backend == Kind && probe.TurboModeCapability;
		Dictionary<FeatureId, FeatureDeclaration> features = new Dictionary<FeatureId, FeatureDeclaration>();
		foreach (FeatureId feature in Enum.GetValues<FeatureId>())
		{
			features[feature] = new FeatureDeclaration(FeatureAvailability.Unsupported, BackendChannel.None,
				"无界 16 Pro 未提供此控制通道", new[] { "wmi:SetOemPowerSwitch" });
		}
		foreach (FeatureId feature in new[] { FeatureId.PerformanceMode, FeatureId.TurboMode })
		{
			features[feature] = ready
				? new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.AcpiWmi,
					"OEM WMI 三档性能模式（SetOemPowerSwitch）", new[] { "wmi:SetOemPowerSwitch" })
				: new FeatureDeclaration(FeatureAvailability.Unknown, BackendChannel.None,
					"OEM WMI 性能档通道未就绪", new[] { "wmi:SetOemPowerSwitch" });
		}
		foreach (FeatureId feature in new[]
		{
			FeatureId.PerformanceProfile,
			FeatureId.PerfTuning,
			FeatureId.DisplayEffect,
			FeatureId.ColorCalibration,
			FeatureId.RefreshRate
		})
		{
			features[feature] = new FeatureDeclaration(FeatureAvailability.Supported, BackendChannel.Local,
				"Windows 本地配置", new[] { "windows:local" });
		}
		return DeclarationGate.Wrap(new BackendFeatureDeclaration(Kind, features));
	}
}
