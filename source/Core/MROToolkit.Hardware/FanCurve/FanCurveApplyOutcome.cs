// 风扇曲线保存/应用结果（后端统一判据）：状态 + 技术明细。

namespace MROToolkit.Hardware
{
	internal enum FanCurveApplyStatus
	{
		Applied,
		SavedNotPushed,
		SavedInactiveProfile,
		RefusedBoostActive,
		SaveFailed
	}

	internal readonly record struct FanCurveApplyOutcome(FanCurveApplyStatus Status, string Detail = "", bool PreserveDirty = false)
	{
		internal bool Ok
			=> Status == FanCurveApplyStatus.Applied
			|| Status == FanCurveApplyStatus.SavedNotPushed
			|| Status == FanCurveApplyStatus.SavedInactiveProfile;
	}
}
