using MROToolkit.Hardware;
using MROToolkit.Hardware.FanCurve;

namespace MROToolkit.Desktop.Services;

/// <summary>曲线后端种类（界面判据，不引硬件类型）。</summary>
internal enum FanCurveMold
{
	None = 0,
	Gcu,
	Baolongda,
	NucUmi,
	Wujie,
	Ec,
	Xingyao,
	Ip3
}

/// <summary>曲线窗口需要的机型事实与后端种类：由这里统一取值，界面不碰硬件类型。</summary>
internal static class FanCurveTarget
{
	internal static MechrevoHw? Hw => WpfBackend.HwOrProgram;

	internal static bool Available => Hw != null;

	internal static FanCurveBackendKind Kind => FanCurveBackendFactory.Resolve(Hw);

	internal static FanCurveMold Mold => Kind switch
	{
		FanCurveBackendKind.Gcu => FanCurveMold.Gcu,
		FanCurveBackendKind.Baolongda => FanCurveMold.Baolongda,
		FanCurveBackendKind.NucUmi => FanCurveMold.NucUmi,
		FanCurveBackendKind.Wujie => FanCurveMold.Wujie,
		FanCurveBackendKind.Ec => FanCurveMold.Ec,
		FanCurveBackendKind.Xingyao => FanCurveMold.Xingyao,
		FanCurveBackendKind.Ip3 => FanCurveMold.Ip3,
		_ => FanCurveMold.None
	};

	internal static bool IsWujieSmuApu => Hw?.WujieSmuApu == true;

	internal static bool IsGcuConnected => Hw?.IsGcuConnected == true;
	internal static bool UsesSoftwareCurve => Mold is FanCurveMold.Xingyao or FanCurveMold.Ip3;
	internal static bool SoftwareCurveEnabled(string modeId) => Mold == FanCurveMold.Ip3
		? Ip3FanProfile.Load(modeId).Enabled : XingyaoFanCurve.Load(modeId).Enabled;

	internal static int SoftwareCurveMinimumPercent => Mold == FanCurveMold.Ip3 ? Ip3FanProfile.MinimumPercent : 0;
	internal static (int Main, int Secondary) XingyaoMaxRpm =>
		(XingyaoFanProfile.Current?.MainMaxRpm ?? 0, XingyaoFanProfile.Current?.SecondaryMaxRpm ?? 0);

	internal static bool ShowGpuCurve => UsesSoftwareCurve || FanCurveReader.ShowGpuCurve(Hw);
	internal static int? CpuDisplaySlotLimit => FanCurveReader.CpuCurveSlotLimit(Kind);
	internal static int? GpuDisplaySlotLimit => FanCurveReader.GpuCurveSlotLimit(Kind);
	internal static bool UsesFixedPoints => Mold != FanCurveMold.Ip3 && EcFanFivePoint.InUse;
	internal static bool TryReadFixedPoints(out int[] duties, out int count) => FanCurveReader.TryReadFixedPoints(out duties, out count);
	internal static bool TryReadFixedPoints(string modeId, bool preferSaved, out int[] duties, out int count) =>
		FanCurveReader.TryReadFixedPoints(modeId, preferSaved, out duties, out count);
	internal static (bool Available, bool On, bool Connected, bool Reported) ReadRespective() => FanCurveReader.ReadRespective(Kind, Hw);
	internal static bool CanSetRespective => Hw != null && WpfBackend.Service != null;
	internal static bool RespectiveOn => Hw?.FanRespective == true;
	internal static Task<bool> SetRespectiveAsync(bool on) => WpfBackend.Service?.SwitchFanRespective(on) ?? Task.FromResult(false);

	/// <summary>该机是否有任何可用的曲线后端（固件/EC/当前设备闭环）。</summary>
	internal static bool LegacyFanCurve => Hw is { } hw && (hw.IsIp3Mold
		? hw.Ip3FanControlAvailable
		: UsesSoftwareCurve || hw.IsGcuConnected || hw.UsesBaolongda || hw.WujieSmuApu || hw.IsNucUmiFamily
			|| WpfBackend.LocalFanCurve());
}
