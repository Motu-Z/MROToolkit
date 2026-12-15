using System;
using System.Collections.Generic;
using System.Globalization;

namespace MROToolkit.Mode;

public static class PerfModeApplyPlanner
{
	public const int FieldDelayMs = 120;

	internal const string BalancedPlanGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";

	public static IReadOnlyList<PerfApplyStep> Build(PerfModeDefinition mode, FirmwareSlotPlan? slotPlan, PerfModeCapabilities caps, bool includeSwitch = true, PerfModeRoute? routeOverride = null)
	{
		ArgumentNullException.ThrowIfNull(mode, "mode");
		ArgumentNullException.ThrowIfNull(caps, "caps");
		List<PerfApplyStep> list = new List<PerfApplyStep>(16);
		PerfModeSettings settings = mode.Settings;
		PerfModeRoute perfModeRoute = routeOverride ?? mode.Route;

		//      档位步 `SwitchFirmwareSlot` 会经 `MechrevoService.SwitchCustomProfile*` 的两道 `!IsGcuConnected` 闸

		//      电源计划/覆盖层/睿频/处理器最大频率）一起废掉 ❌。

		bool canWriteFirmwareSlot = perfModeRoute != PerfModeRoute.FirmwareSlot || caps.SupportsFirmwareSlot;
		if (perfModeRoute == PerfModeRoute.FirmwareSlot)
		{
			if ((object)slotPlan == null)
			{
				throw new ArgumentNullException("slotPlan", "走固件自定义档的模式必须先做档位决策");
			}
			if (canWriteFirmwareSlot && includeSwitch)
			{
				list.Add(new PerfApplyStep(PerfApplyStepKind.SwitchFirmwareSlot, null, null, slotPlan.SlotIndex, IsCpuCurve: false, null, PerfApplyVerify.ModeReadback));
			}
		}
		else if (includeSwitch && (!caps.WujieSmuLocalOnly || (caps.KeepBuiltInModeSwitch && !mode.IsCustom)))
		{
			list.Add(new PerfApplyStep(PerfApplyStepKind.SwitchBuiltIn, null, null, (int)mode.Kind, IsCpuCurve: false, null, PerfApplyVerify.ModeReadback));
			bool flag = caps.SupportsTurboSubMode;
			if (flag)
			{
				PerfModeKind kind = mode.Kind;
				bool flag2 = (uint)(kind - 2) <= 1u;
				flag = flag2;
			}
			if (flag)
			{
				list.Add(new PerfApplyStep(PerfApplyStepKind.SwitchTurboSubMode, null, null,
					(mode.Kind == PerfModeKind.SilentTurbo) ? 1 : 0));
			}
		}
		if (canWriteFirmwareSlot && perfModeRoute == PerfModeRoute.FirmwareSlot && (object)slotPlan != null && slotPlan.NeedsParameterWrite)
		{
			if (caps.SupportsTcc && settings.TccOn.HasValue)
			{
				list.Add(Field("CpuTccOffsetSwitch", settings.TccOn.Value ? 1 : 0));
			}
			if (!caps.UsesLinkedGpuPower && caps.SupportsDynamicBoost && settings.GpuDynamicBoostOn.HasValue)
			{
				list.Add(Field("GpuDynamicBoostSwitch", settings.GpuDynamicBoostOn.Value ? 1 : 0));
			}
			// GCU 自定义档：GPU 超频改走 ApplyGpuOverclock（后端直写并回读确认），
			// 不再逐字段写 GpuCoreClockOffsetOC/GpuMemoryClockOffsetOC —— 旧字段路径在
			// GCU 上只发 MQTT，OC 开关/偏移经常不生效。下面仍保留字段路径给非 GCU 后端。
			bool gcuGpuOverclockStep = !caps.SupportsGpuOverclock;
			if (settings.GpuOverclockOn.HasValue && gcuGpuOverclockStep)
			{
				list.Add(Field("OverClockingSwitch", settings.GpuOverclockOn.Value ? 1 : 0));
			}
			if (caps.SupportsFanSwitchSpeed && settings.FanSwitchSpeedOn.HasValue)
			{
				list.Add(Field("FanSwitchSpeedEnabled", settings.FanSwitchSpeedOn.Value ? 1 : 0));
			}

			if (!caps.SupportsWmiPowerFields && caps.SupportsPl1 && settings.Pl1.HasValue)
			{
				list.Add(Field("PL1", settings.Pl1.Value, PerfApplyVerify.CpuPackagePower));
			}
			if (!caps.SupportsWmiPowerFields && caps.SupportsPl2 && settings.Pl2.HasValue)
			{
				list.Add(Field("PL2", settings.Pl2.Value, PerfApplyVerify.CpuPackagePower));
			}
			if (caps.SupportsPl4 && settings.Pl4.HasValue)
			{
				list.Add(Field("PL4", settings.Pl4.Value, PerfApplyVerify.CpuPackagePower));
			}

			if (!caps.SupportsWmiPowerFields && caps.SupportsTcc && settings.TccTarget.HasValue)
			{
				list.Add(Field("CpuTccOffset", settings.TccTarget.Value));
			}
			if (!caps.UsesLinkedGpuPower && settings.GpuTgp.HasValue && caps.SupportsTgp)
			{
				list.Add(Field("GpuConfigurableTGPTarget", settings.GpuTgp.Value, PerfApplyVerify.GpuPowerLimit));
			}
			if (!caps.UsesLinkedGpuPower && caps.SupportsDynamicBoost && settings.GpuDynamicBoost.HasValue)
			{
				list.Add(Field("GpuDynamicBoost", settings.GpuDynamicBoost.Value, PerfApplyVerify.GpuPowerLimit));
			}
			if (settings.GpuCoreOffset.HasValue && gcuGpuOverclockStep)
			{
				list.Add(Field("GpuCoreClockOffsetOC", settings.GpuCoreOffset.Value, PerfApplyVerify.GpuClockOffset));
			}
			if (settings.GpuMemoryOffset.HasValue && gcuGpuOverclockStep)
			{
				list.Add(Field("GpuMemoryClockOffsetOC", settings.GpuMemoryOffset.Value, PerfApplyVerify.GpuClockOffset));
			}
			if (caps.SupportsFanSwitchSpeed && settings.FanSwitchSpeedMs.HasValue)
			{
				list.Add(Field("FanSwitchSpeed", settings.FanSwitchSpeedMs.Value));
			}
			int[] cpuFanDuty = settings.CpuFanDuty;
			int[] gpuFanDutyPre = settings.GpuFanDuty;
			// 风扇曲线下发开关（未设置 = true 兼容旧行为；false = 只保存不推送）
			if (settings.FanCurveOn == false)
			{
				cpuFanDuty = null;
				gpuFanDutyPre = null;
			}
			if ((caps.SupportsFanCurve || settings.CpuFanDuty != null) && cpuFanDuty != null && cpuFanDuty.Length == 16)
			{
				list.Add(new PerfApplyStep(PerfApplyStepKind.WriteFanCurve, null, null, 0, IsCpuCurve: true, settings.CpuFanDuty, PerfApplyVerify.FanDuty));
			}
			int[] gpuFanDuty = gpuFanDutyPre;
			if ((caps.SupportsFanCurve || settings.GpuFanDuty != null) && gpuFanDuty != null && gpuFanDuty.Length == 16)
			{
				list.Add(new PerfApplyStep(PerfApplyStepKind.WriteFanCurve, null, null, 0, IsCpuCurve: false, settings.GpuFanDuty, PerfApplyVerify.FanDuty));
			}
		}
		else if (perfModeRoute == PerfModeRoute.BuiltIn)
		{
			if (caps.SupportsTcc && settings.TccOn.HasValue)
			{
				list.Add(Field("CpuTccOffsetSwitch", settings.TccOn.Value ? 1 : 0));
			}
			if (caps.SupportsFanSwitchSpeed && settings.FanSwitchSpeedOn.HasValue)
			{
				list.Add(Field("FanSwitchSpeedEnabled", settings.FanSwitchSpeedOn.Value ? 1 : 0));
			}
			if (caps.SupportsTcc && settings.TccTarget.HasValue)
			{
				list.Add(Field("CpuTccOffset", settings.TccTarget.Value));
			}
			if (caps.SupportsFanSwitchSpeed && settings.FanSwitchSpeedMs.HasValue)
			{
				list.Add(Field("FanSwitchSpeed", settings.FanSwitchSpeedMs.Value));
			}
			if (caps.SupportsGpuOverclock && (settings.GpuOverclockOn.HasValue || settings.GpuCoreOffset.HasValue || settings.GpuMemoryOffset.HasValue))
			{
				bool flag3 = settings.GpuOverclockOn ?? true;
				list.Add(new PerfApplyStep(PerfApplyStepKind.ApplyGpuOverclock, null, null, flag3 ? 1 : 0, IsCpuCurve: false, null, PerfApplyVerify.GpuClockOffset, flag3 ? (settings.GpuCoreOffset.GetValueOrDefault(), settings.GpuMemoryOffset.GetValueOrDefault()) : (0, 0)));
			}
		}

		if (caps.SupportsWmiPowerFields && perfModeRoute == PerfModeRoute.FirmwareSlot && slotPlan != null && slotPlan.NeedsParameterWrite)
		{
			if (caps.SupportsPl1 && settings.Pl1.HasValue)
			{
				list.Add(Field("PL1", settings.Pl1.Value, PerfApplyVerify.CpuPackagePower));
			}
			if (caps.SupportsPl2 && settings.Pl2.HasValue)
			{
				list.Add(Field("PL2", settings.Pl2.Value, PerfApplyVerify.CpuPackagePower));
			}
			// 步骤顺序与 UI 行顺序一致（日志/执行顺序一眼可对照）
			if (caps.SupportsSmuPowerControls && settings.StapmTimeSeconds.HasValue)
			{
				list.Add(Field("SmuStapmTimeSeconds", settings.StapmTimeSeconds.Value));
			}
			if (caps.SupportsSmuPowerControls && !caps.WujieSmuLocalOnly)
			{
				if (settings.SmuSlowLimit.HasValue)
				{
					list.Add(Field("SmuSlowLimit", settings.SmuSlowLimit.Value, PerfApplyVerify.CpuPackagePower));
				}
				if (settings.SmuSlowTimeSeconds.HasValue)
				{
					list.Add(Field("SmuSlowTimeSeconds", settings.SmuSlowTimeSeconds.Value));
				}
				if (settings.SmuFastTimeSeconds.HasValue)
				{
					list.Add(Field("SmuFastTimeSeconds", settings.SmuFastTimeSeconds.Value));
				}
			}
			if (caps.SupportsTcc && settings.TccTarget.HasValue)
			{
				list.Add(Field("CpuTccOffset", settings.TccTarget.Value));
			}
		}

		if (!caps.WujieSmuLocalOnly && caps.SupportsWmiPowerFields && perfModeRoute == PerfModeRoute.FirmwareSlot && slotPlan != null && slotPlan.NeedsParameterWrite)
		{
			bool fanCurveOn = settings.FanCurveOn != false;
			if (fanCurveOn && (caps.SupportsFanCurve || settings.CpuFanDuty != null) && settings.CpuFanDuty != null && settings.CpuFanDuty.Length == 16)
			{
				list.Add(new PerfApplyStep(PerfApplyStepKind.WriteFanCurve, null, null, 0, IsCpuCurve: true, settings.CpuFanDuty, PerfApplyVerify.FanDuty));
			}
			if (fanCurveOn && (caps.SupportsFanCurve || settings.GpuFanDuty != null) && settings.GpuFanDuty != null && settings.GpuFanDuty.Length == 16)
			{
				list.Add(new PerfApplyStep(PerfApplyStepKind.WriteFanCurve, null, null, 0, IsCpuCurve: false, settings.GpuFanDuty, PerfApplyVerify.FanDuty));
			}
		}

		if (!caps.WujieSmuLocalOnly && caps.SupportsWmiPowerFields && perfModeRoute == PerfModeRoute.FirmwareSlot && slotPlan != null && slotPlan.NeedsParameterWrite && settings.GpuPowerLimitW.HasValue)
		{
			list.Add(new PerfApplyStep(PerfApplyStepKind.ApplyGpuPowerLimit, null, null, settings.GpuPowerLimitW.Value, IsCpuCurve: false, null, PerfApplyVerify.ServiceEcho));
		}
		// 规划结果（生成/未生成 + 原因）由 **PerfModeService**（唯一有 route/slotPlan/日志上下文的地方）
		if (caps.SupportsDirectGpuOverclock && perfModeRoute == PerfModeRoute.FirmwareSlot && slotPlan != null && slotPlan.NeedsParameterWrite
			&& (settings.GpuOverclockOn.HasValue || settings.GpuCoreOffset.HasValue || settings.GpuMemoryOffset.HasValue))
		{
			bool gpuOcOn = settings.GpuOverclockOn ?? true;
			list.Add(new PerfApplyStep(
				PerfApplyStepKind.ApplyGpuOverclock,
				WireKey: null,
				Value: null,
				Number: gpuOcOn ? 1 : 0,
				IsCpuCurve: false,
				Curve: null,
				Verify: PerfApplyVerify.GpuClockOffset,
				GpuOffsets: gpuOcOn
					? (settings.GpuCoreOffset.GetValueOrDefault(), settings.GpuMemoryOffset.GetValueOrDefault())
					: (0, 0)));
		}
		// GCU 自定义档：走专用 ApplyGpuOverclock 步骤（MechrevoService.ApplyGcuGpuOverclock）。
		// 原字段路径只在 BuiltIn 分支生成该步，FirmwareSlot 自定义档因此“保存了但不下发”。
		if (perfModeRoute == PerfModeRoute.FirmwareSlot && canWriteFirmwareSlot
			&& slotPlan != null && slotPlan.NeedsParameterWrite
			&& caps.SupportsGpuOverclock
			&& (settings.GpuOverclockOn.HasValue || settings.GpuCoreOffset.HasValue || settings.GpuMemoryOffset.HasValue))
		{
			bool gpuOcOn = settings.GpuOverclockOn ?? true;
			list.Add(new PerfApplyStep(
				PerfApplyStepKind.ApplyGpuOverclock,
				WireKey: null,
				Value: null,
				Number: gpuOcOn ? 1 : 0,
				IsCpuCurve: false,
				Curve: null,
				Verify: PerfApplyVerify.GpuClockOffset,
				GpuOffsets: gpuOcOn
					? (settings.GpuCoreOffset.GetValueOrDefault(), settings.GpuMemoryOffset.GetValueOrDefault())
					: (0, 0)));
		}
		// 功耗额度是当前生效值，切档会覆盖它，即使固件槽的签名没有变化。
		if (caps.UsesLinkedGpuPower && perfModeRoute == PerfModeRoute.FirmwareSlot
			&& (includeSwitch || slotPlan?.NeedsParameterWrite == true) && LinkedGpuPowerStep(settings) is { } powerStep)
		{
			list.Add(powerStep);
		}

		if (caps.SupportsFanBoost && settings.FanBoost.HasValue
			&& !MROToolkit.Hardware.DeclarationRuntime.FeatureBlocked("fanBoost", "ec", "gcu", "wmi-mailbox"))
		{
			list.Add(new PerfApplyStep(PerfApplyStepKind.ApplyFanBoost, null, null, settings.FanBoost.Value ? 1 : 0));
		}
		// 「高性能电源」开关开着时，非自定义档的 Windows 电源模式由开关按档位决定 ⇒
		// 本档不再下发（也不生成步骤，所以不会被判失败）。
		bool overlayHeldBySwitch = !mode.IsCustom && AppConfig.Get("bd_power_overlay", 0) != 0;
		list.AddRange(BuildSystemSettings(settings, overlayHeldBySwitch,
			() => Logger.WriteLineIfChanged("overlay-held-" + mode.Id,
				"[power] 高性能电源开关已开 ⇒ " + mode.Id + " 的 Windows 电源模式不下发（由开关按档位决定）")));
		return list;
	}

	internal static IReadOnlyList<PerfApplyStep> BuildSystemSettings(PerfModeSettings settings) =>
		BuildSystemSettings(settings, overlayHeldBySwitch: false, logOverlayHeld: null);

	private static IReadOnlyList<PerfApplyStep> BuildSystemSettings(
		PerfModeSettings settings, bool overlayHeldBySwitch, Action? logOverlayHeld)
	{
		List<PerfApplyStep> steps = new(4);
		bool hasPlan = !string.IsNullOrEmpty(settings.PowerPlanGuid);
		if (hasPlan)
			steps.Add(new PerfApplyStep(PerfApplyStepKind.ApplyPowerPlan, null, settings.PowerPlanGuid, 0,
				IsCpuCurve: false, null, PerfApplyVerify.PowerPlan));

		if (settings.WindowsPowerMode.HasValue && overlayHeldBySwitch)
			logOverlayHeld?.Invoke();
		if (settings.WindowsPowerMode.HasValue && (!hasPlan || IsBalancedPlan(settings.PowerPlanGuid)) && !overlayHeldBySwitch)
			steps.Add(new PerfApplyStep(PerfApplyStepKind.ApplyPowerOverlay, null, null, settings.WindowsPowerMode.Value,
				IsCpuCurve: false, null, PerfApplyVerify.PowerOverlay));
		if (settings.CpuBoost.HasValue && !ModeSystemSnapshot.ApuGuardOwnsBoost())
			steps.Add(new PerfApplyStep(PerfApplyStepKind.ApplyCpuBoost, null, null, settings.CpuBoost.Value,
				IsCpuCurve: false, new[] { settings.CpuBoost.Value }, PerfApplyVerify.CpuBoost));
		else if (settings.CpuBoost.HasValue)
			Logger.WriteLineIfChanged("apuboost-held-cpuboost", "[power] AMD APU 防缩缸已开启 ⇒ 跳过自定义档 CPU 睿频设置");
		if (settings.ProcessorMaxFreqAc.HasValue || settings.ProcessorMaxFreqDc.HasValue)
		{
			int acFreq = settings.ProcessorMaxFreqAc ?? -1;
			int dcFreq = settings.ProcessorMaxFreqDc ?? -1;
			steps.Add(new PerfApplyStep(PerfApplyStepKind.ApplyProcessorMaxFreq, null, null, acFreq,
				IsCpuCurve: false, new[] { dcFreq }, PerfApplyVerify.ProcessorMaxFreq));
		}
		return steps;
	}

	internal static PerfApplyStep? LinkedGpuPowerStep(PerfModeSettings settings) =>
		settings.GpuTgp.HasValue || settings.GpuDynamicBoost.HasValue || settings.GpuDynamicBoostOn.HasValue
			? new PerfApplyStep(PerfApplyStepKind.ApplyLinkedGpuPower)
			{
				LinkedGpuPower = (settings.GpuTgp, settings.GpuDynamicBoost, settings.GpuDynamicBoostOn == true)
			}
			: null;

	internal static IReadOnlyList<PerfApplyStep> BuildSharedBuiltIn(PerfModeDefinition mode, PerfModeCapabilities caps)
	{
		// 当前生效字段与内置档位分开下发。共享配置无需分配或切换固件自定义槽。
		var parameters = Build(mode, new FirmwareSlotPlan(0, true, "shared profile"),
			caps, includeSwitch: false, PerfModeRoute.FirmwareSlot);
		var steps = new List<PerfApplyStep>(parameters.Count + 2)
		{
			new(PerfApplyStepKind.SwitchBuiltIn, Number: (int)mode.Kind, Verify: PerfApplyVerify.ModeReadback)
		};
		if (caps.SupportsTurboSubMode && mode.Kind is PerfModeKind.Turbo or PerfModeKind.SilentTurbo)
		{
			steps.Add(new PerfApplyStep(PerfApplyStepKind.SwitchTurboSubMode,
				Number: mode.Kind == PerfModeKind.SilentTurbo ? 1 : 0));
		}
		steps.AddRange(parameters);
		return steps;
	}

	internal static bool IsBalancedPlan(string? guid)
	{
		if (Guid.TryParse(guid, out var result))
		{
			return result == new Guid("381b4222-f694-41f0-9685-ff5bb260df2e");
		}
		return false;
	}

	private static PerfApplyStep Field(string wireKey, int value, PerfApplyVerify verify = PerfApplyVerify.ServiceEcho)
	{
		return new PerfApplyStep(PerfApplyStepKind.WriteFirmwareField, wireKey, value.ToString(CultureInfo.InvariantCulture), value, IsCpuCurve: false, null, verify);
	}

	internal static bool IsGateField(string? wireKey)
	{
		switch (wireKey)
		{
		case "CpuTccOffsetSwitch":
		case "GpuDynamicBoostSwitch":
		case "OverClockingSwitch":
		case "FanSwitchSpeedEnabled":
			return true;
		default:
			return false;
		}
	}
}
