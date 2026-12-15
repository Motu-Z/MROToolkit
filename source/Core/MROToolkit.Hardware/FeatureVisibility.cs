using MROToolkit.Hardware.Architecture;

namespace MROToolkit.Hardware;

/// <summary>
/// 入口与行的显示判据：只读声明表、硬件能力位与供电状态，界面只负责显示。
/// 换界面时从这里取结论，不会因为界面重写而丢。
/// </summary>
public static class FeatureVisibility
{
	internal static bool IsDeclaredAbsent(string feature)
	{
		try
		{
			return string.Equals(DeclarationRuntime.ChannelOf(feature), "none", System.StringComparison.OrdinalIgnoreCase);
		}
		catch
		{
			return false;
		}
	}

	internal static bool ControlModeCard(MechrevoHw? hw) =>
		hw?.SupportsControlModeSwitch ?? FeatureGate.ResolveSupportOrLegacy(
			FeatureId.ControlModeSwitch, null, MachineIdentity.Collect().TongfangFamily);

	internal static bool ChargeLimitCard => XingyaoPmc2.IsXingyaoPlatform()
		? !DeclarationRuntime.FeatureBlocked("chargeLimit", "pmc2")
		: !DeclarationRuntime.FeatureBlocked("chargeLimit", "ec");

	internal static bool ChargeLimitSliderAllowed => !ChargeGatePin.IsWujieLike();

	internal static bool HideIp3FanCurvePage(MechrevoHw? hw) =>
		(hw?.IsIp3Mold == true || BackendRouter.CurrentIdentity.WujieIp3)
		&& hw?.Ip3FanControlAvailable != true;

	internal static bool ChargeLimitUsesSteppedLevels
	{
		get
		{
			try
			{
				return EcChargeLimit.UsesSteppedLevels;
			}
			catch
			{
				return false;
			}
		}
	}

	internal static bool SyncEcModeVisual => !DeclarationRuntime.Flag("modeSpy", "noVisualSync");

	internal static bool LogoLightAvailable(MechrevoHw? hw) => hw == null
		|| Architecture.FeatureGate.Get(Architecture.FeatureId.LogoLight, hw).Channel != Architecture.BackendChannel.None;

	/// <summary>自定义档的功耗设定值是否可写（声明表给出可写地址）。</summary>
	public static bool CustomPowerSettings
	{
		get
		{
			try
			{
				return PlCustomService.IsSupported;
			}
			catch
			{
				return false;
			}
		}
	}

	internal static bool TurboGpuOverclock(MechrevoHw? hw, bool supported) =>
		supported && hw is { IsGenericTongfang30: false, DgpuGeneration: not Gpu.DgpuGenerationKind.NoDgpu };

	internal static bool HasActiveOcGpu(MechrevoHw? hw) =>
		hw != null && hw.DgpuGeneration != Gpu.DgpuGenerationKind.NoDgpu
		&& Gpu.GpuRouteProbe.ReadPresence() == Gpu.DgpuPresence.Present;

	/// <summary>顶部模式卡片的「自定义」入口。</summary>
	public static bool CustomMode(MechrevoHw hw, bool ecModeActive, bool gcuConnected)
	{
		if (hw == null)
		{
			return false;
		}

		try
		{
			if (CustomModeRoute.DeclaredNone) return false;
			if (gcuConnected && hw.CustomProfileIndex >= 0) return true;

			if (hw.IsIp3Mold)
			{
				return hw.Ip3SmuCandidate;
			}

			// 声明表给出了可写的功耗设定值。
			if (PlCustomService.IsSupported)
			{
				return true;
			}

			if (hw.IsNucUmiFamily || hw.SmuCustomApu || hw.UsesBaolongda)
			{
				return true;
			}

			if (hw.Pl1Adjustable || hw.Pl2Adjustable || hw.Pl4Adjustable || hw.TccAdjustable || hw.GpuTgpAdjustable)
			{
				return true;
			}

			// EC 本地自定义档：看有没有可写的功耗通道，不看有没有独显。
			if (ecModeActive && !gcuConnected
				&& (PlCustomService.IsSupported || hw.DgpuGeneration != Gpu.DgpuGenerationKind.NoDgpu))
			{
				return true;
			}

			return AppConfig.Is("perf_allow_on_battery");
		}
		catch
		{
			return false;
		}
	}

	public static bool Pl4Row(MechrevoHw hw)
	{
		if (hw == null)
		{
			return false;
		}

		try
		{
			// 只开放 PL1/PL2 的平台不出这一行。
			if (IsOnlyPl12Platform(hw))
			{
				return false;
			}

			// 再挂一行 fPPT 只是把同一条判据做成两个滑块（同值不同步）。
			if (hw.WujieSmuApu)
			{
				return false;
			}

			if (hw.Pl4Adjustable)
			{
				return true;
			}

			// 声明表给出了 PL4 地址。
			if (PlCustomService.HasPl4)
			{
				return true;
			}

			// EC 直连判据的功耗配置：同方 EC 的 PL4 是独立一路，与有没有独显无关。
			if (GcuEcExperimental.LocalPowerConfig
				&& !hw.UsesBaolongda
				&& !hw.IsNucUmiFamily
				&& !hw.SmuCustomApu)
			{
				return true;
			}

			return hw.IsGcuConnected && hw.IsTongfangFamily;
		}
		catch
		{
			return false;
		}
	}

	public static bool DgpuRows(MechrevoHw hw)
	{
		if (hw == null)
		{
			return false;
		}

		try
		{
			if (IsOnlyPl12Platform(hw))
			{
				return false;
			}

			return hw.DgpuGeneration != Gpu.DgpuGenerationKind.NoDgpu;
		}
		catch
		{
			return false;
		}
	}

	public static bool FanBoost(MechrevoHw hw)
	{
		if (hw == null)
		{
			return false;
		}

		try
		{
			if (hw.IsIp3Mold)
				return hw.SupportsFanBoost;
			if (IsOnlyPl12Platform(hw))
			{
				return false;
			}

			return !DeclarationRuntime.FeatureBlocked("fanBoost", "ec");
		}
		catch
		{
			return false;
		}
	}

	/// <summary>风扇卡片：强冷、风扇曲线、风扇分数各自成行，卡片本身只要有一路就显示。</summary>
	public static bool FanCard(MechrevoHw hw)
	{
		if (hw == null)
		{
			return false;
		}

		try
		{
			if (hw.IsIp3Mold)
				return hw.Ip3FanControlAvailable;
			if (IsOnlyPl12Platform(hw))
			{
				return false;
			}

			if (!DeclarationRuntime.FeatureBlocked("fanCurve", "ec"))
			{
				return true;
			}
		}
		catch
		{
		}

		return FanBoost(hw) || hw.SupportsFanRespective;
	}

	// 只开 PL1/PL2 的平台（Intel 星耀本地判据）。
	private static bool IsOnlyPl12Platform(MechrevoHw hw)
	{
		try
		{
			return hw != null && !hw.IsNucUmiFamily && CpuVendor.IsIntel && XingyaoPmc2.IsXingyaoPlatform();
		}
		catch
		{
			return false;
		}
	}
}
