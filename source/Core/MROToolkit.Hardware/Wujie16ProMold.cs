using System;

namespace MROToolkit.Hardware;

/// <summary>
/// 无界 16 Pro 的只读判据。
/// <para>这支机型不属于同方家族：性能档走 OEM WMI（SetOemPowerSwitch），
/// 需要从机型事实里单独认出来，不能落到同方 GCU / EC 路由。</para>
/// <para>只读字符串（板号 / 型号 / BIOS 版本），不碰硬件。</para>
/// </summary>
internal static class Wujie16ProMold
{
	internal const string BiosPrefix = "Q3ANWJ";

	/// <summary>板号 / 型号里的 <c>WUJIE16 Pro</c>（空格、下划线忽略），或 BIOS 前缀 <c>Q3ANWJ</c>。</summary>
	internal static bool IsMold(string board, string model, string bios, out string note)
	{
		string boardText = Normalize(board);
		string modelText = Normalize(model);
		if (boardText.Contains("WUJIE16PRO", StringComparison.Ordinal)
			|| modelText.Contains("WUJIE16PRO", StringComparison.Ordinal))
		{
			note = "wujie16pro-name";
			return true;
		}
		if (!string.IsNullOrEmpty(bios)
			&& bios.Trim().StartsWith(BiosPrefix, StringComparison.OrdinalIgnoreCase))
		{
			note = "wujie16pro-bios";
			return true;
		}
		note = "none";
		return false;
	}

	private static string Normalize(string text)
	{
		return (text ?? string.Empty).Replace(" ", string.Empty).Replace("_", string.Empty).ToUpperInvariant();
	}
}
