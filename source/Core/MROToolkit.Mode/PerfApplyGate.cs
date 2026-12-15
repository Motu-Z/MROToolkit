// **"应用"是否走硬件下发的纯判据**（ 不依赖硬件，便于 selftest 覆盖）。
namespace MROToolkit.Mode;

internal static class PerfApplyGate
{

	internal static bool ShouldApplyLocalCustom(bool usesBaolongda, bool isCustom, bool isActive, bool wujieApu = false)
	{

		return ((usesBaolongda || wujieApu) && isCustom) || isActive;
	}
}
