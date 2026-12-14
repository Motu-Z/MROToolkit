namespace MROToolkit.Mode;

public enum PerfApplyResult
{
	Confirmed,
	Sent,
	Failed,

	// 仍是"读得到却对不上" ⇒ 记 Stale（界面文案「可能没生效」）。

	Stale
}
