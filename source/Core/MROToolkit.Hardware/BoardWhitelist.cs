// 从 `BaolongdaBackend.IsBaolongdaModelWhitelisted` 里**抽出来的单一条判据**。
//

//

using System;
using System.Diagnostics;
using System.Management;

namespace MROToolkit.Hardware;

internal static class BoardWhitelist
{

	internal static bool Matches(string board)
	{
		string text = (board ?? string.Empty).Trim();
		if (text.Length == 0)
		{
			return false;
		}

		if (string.Equals(text, "MRID6-23", StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}

		if (string.Equals(text, "MRID6", StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}

		if (text.StartsWith("MRID6-", StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		return false;
	}

	internal static bool MatchesT14(string boardOrModel)
	{
		string text = (boardOrModel ?? string.Empty).Trim();
		if (text.Length == 0)
		{
			return false;
		}
		// 空格与下划线都去掉再比：T140_PHX / T140 PHX / T140PHX 是同一块板。
		string compact = text.Replace(" ", string.Empty).Replace("_", string.Empty).ToUpperInvariant();
		if (compact.StartsWith("T140") || compact.StartsWith("T141"))
		{
			return true;
		}
		// 无界 14 Pro 宝龙达板的型号字样；无界 14X/15X 不带 PRO，不会被这条命中。
		return compact.Contains("WUJIE14PRO");
	}

	internal readonly record struct BoardProductEvidence(string RegBaseBoard, string WmiBaseBoard, string RegSystemProduct, string WmiModel, string Product, string Source);

	private static BoardProductEvidence _cachedEvidence;

	private static bool _cached;

	private static readonly object _cacheLock = new object();

	internal static BoardProductEvidence GetBoardProductEvidence()
	{
		lock (_cacheLock)
		{
			if (_cached)
			{
				return _cachedEvidence;
			}
			string regBase = ReadRegistryValue("BaseBoardProduct");
			string wmiBase = ReadWmiValue("Win32_BaseBoard", "Product");
			string regSystem = ReadRegistryValue("SystemProductName");
			string wmiModel = ReadWmiValue("Win32_ComputerSystem", "Model");
			string product = string.Empty;
			string source = string.Empty;
			// ①②：按顺序找首个**白名单命中**（这样 reg 是 Standard、WMI 是 MRID6 时也能认对）
			if (Matches(regBase))
			{
				product = regBase;
				source = "reg.BaseBoardProduct";
			}
			else if (Matches(wmiBase))
			{
				product = wmiBase;
				source = "wmi.BaseBoard.Product";
			}
			else if (regBase.Length == 0 && wmiBase.Length == 0)
			{

				string fallback = regSystem.Length > 0 ? regSystem : wmiModel;
				if (fallback.IndexOf("MRID6", StringComparison.OrdinalIgnoreCase) >= 0)
				{
					product = fallback;
					source = regSystem.Length > 0 ? "reg.SystemProductName" : "wmi.ComputerSystem.Model";
				}
			}
			if (product.Length == 0)
			{
				if (regBase.Length > 0)
				{
					product = regBase;
					source = "reg.BaseBoardProduct";
				}
				else if (wmiBase.Length > 0)
				{
					product = wmiBase;
					source = "wmi.BaseBoard.Product";
				}
			}
			_cachedEvidence = new BoardProductEvidence(regBase, wmiBase, regSystem, wmiModel, product, source);
			_cached = true;
			return _cachedEvidence;
		}
	}

	internal static string ReadBoardProduct()
	{
		return GetBoardProductEvidence().Product;
	}

	internal static void LogEvidence(BoardProductEvidence evidence, bool isBaolongda)
	{
		try
		{
			Logger.WriteLineIfChanged("board-evidence",
				"[机型] 板号取证：reg.BaseBoardProduct=" + Show(evidence.RegBaseBoard)
				+ " · wmi.BaseBoard.Product=" + Show(evidence.WmiBaseBoard)
				+ " · SystemProductName=" + Show(evidence.RegSystemProduct)
				+ " · Model=" + Show(evidence.WmiModel));
			Logger.WriteLineIfChanged("board-decision",
				"[机型] 判定：命中来源=" + (evidence.Source.Length == 0 ? "(无)" : evidence.Source)
				+ "(" + Show(evidence.Product) + ") ⇒ 宝龙达=" + isBaolongda);
		}
		catch
		{
		}
	}

	private static string Show(string value)
	{
		return value.Length == 0 ? "(空)" : "「" + value + "」";
	}

	private static string ReadRegistryValue(string name)
	{
		try
		{
			using Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.LocalMachine
				.OpenSubKey("HARDWARE\\DESCRIPTION\\System\\BIOS", writable: false);
			return (key?.GetValue(name) as string ?? string.Empty).Trim();
		}
		catch
		{
			return string.Empty;
		}
	}

	private static string ReadWmiValue(string className, string property)
	{
		try
		{
			using ManagementObjectSearcher searcher = new ManagementObjectSearcher("SELECT " + property + " FROM " + className);
			foreach (ManagementObject item in searcher.Get())
			{
				object value = item[property];
				if (value != null)
				{
					return value.ToString().Trim();
				}
			}
		}
		catch
		{
			// WMI 不可用（服务损坏/权限）⇒ 空值 ⇒ 安全方向
		}
		return string.Empty;
	}
}
