namespace MROToolkit.Mode;

public sealed record PerfModeCapabilities
{
	public bool UsesAmdPowerFields { get; init; }

	public bool SupportsPl1 { get; init; } = true;

	public bool SupportsPl2 { get; init; } = true;

	public bool SupportsPl4 { get; init; } = true;

	public bool SupportsTcc { get; init; } = true;

	public bool SupportsTgp { get; init; } = true;

	public bool SupportsDynamicBoost { get; init; } = true;

	internal bool UsesLinkedGpuPower { get; init; }

	public bool SupportsGpuOverclock { get; init; } = true;

	public bool SupportsFanCurve { get; init; } = true;

	public bool SupportsFanBoost { get; init; } = true;

	public bool SupportsFanSwitchSpeed { get; init; } = true;

	public bool SupportsTurboSubMode { get; init; } = true;

	public bool SupportsFirmwareSlot { get; init; } = true;

	public bool SupportsWmiPowerFields { get; init; }
	// 且与真实下发分支**同源**）。</para>
	public bool SupportsSmuPowerControls { get; init; }

	internal static bool UsesSmuForCustomPower(bool usesBaolongda, bool isBaolongda30Series, bool smuReady, bool wujieApu = false)
	{
		// 无界 APU / 星耀 AMD 都只在「SMU 自定义」链路开放；星耀走独立窄判据，
		// 不改 WujieSmuApu 语义（无界专属风扇EC/限充/键盘不会因此打开）。
		bool xingyaoApu = !wujieApu && !usesBaolongda && MROToolkit.Hardware.WujieSmuGate.IsXingyaoAmdApu();
		bool declaredSmu = MROToolkit.Hardware.CustomModeRoute.DeclaredSmu;
return (usesBaolongda && (isBaolongda30Series || declaredSmu) && smuReady) || (wujieApu && smuReady) || (xingyaoApu && smuReady);
	}
	// ⇒ 厂商 MQTT）**必然失败**；而它其实有另一条可用通路
	public bool SupportsDirectGpuOverclock { get; init; }

	public bool WujieSmuLocalOnly { get; init; }
	internal bool KeepBuiltInModeSwitch { get; init; }
	public static readonly PerfModeCapabilities All = new PerfModeCapabilities();
}
