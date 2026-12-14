namespace MROToolkit.Hardware;

internal enum CpuVendorKind
{
	/// <summary>读不到或认不出（注册表缺失 / 权限失败 / 未知厂商串）。下游一律按"不成立"处理。</summary>
	Unknown,
	/// <summary><c>VendorIdentifier=AuthenticAMD</c>。</summary>
	Amd,
	/// <summary><c>VendorIdentifier=GenuineIntel</c>。</summary>
	Intel
}
