// 「宝龙达平台」的**单一事实表** —— 身份 / 数值范围 / 通道语义 / 温度来源顺序 / 百分比分母。
//

//   现状是 **同一件事在几十处各判一遍** —— `UsesBaolongda` 77 处 / `IsGcuConnected` 74 处 /
//   `UsesLegacyMifs` 17 处 ⇒ 改一处漏一处。本仓已经踩过三次同类事故：
//     · 功能号 22 被当成"整机是否接管"的判据 ⇒ 30 系整机退回 legacy

//     · 亮度档位 3/4 按代数分叉，散在换算函数里
//   ⇒ 第 1 步先把**事实**收拢到一处；**行为**（端口 I/O、延时、重试、回读校验）仍留在各自实现里。
//

//      ⇒ 这里**只引用，不抄一份**（抄一份就又多一处要同步的事实）；

//

using System;
using MROToolkit.Gpu;

namespace MROToolkit.Hardware;

internal static class BaolongdaProfile
{
	// ══════════════════════════════════════════════════════════════════

	// ══════════════════════════════════════════════════════════════════

	internal static bool MatchesBoard(string baseBoardProduct)
	{
		return BoardWhitelist.Matches(baseBoardProduct);
	}

	// ══════════════════════════════════════════════════════════════════
	// ② 风扇（功能号 13 读 · 20/21 写）
	// ══════════════════════════════════════════════════════════════════

	internal const int FanPercentDenominatorRpm = 6000;

	internal static int FanPercentDenominatorRpmFor(DgpuGenerationKind generation)
	{
		return (generation == DgpuGenerationKind.Gen30) ? FanTrueMaxUnits30Series * 100 : FanPercentDenominatorRpm;
	}

	internal const int FanManualMaxUnits100Rpm = 68;

	internal const int FanCurveRampUpRpmPerSec = 800;

	internal const int FanCurveRampDownRpmPerSec = 150;

	internal const int FanTrueMaxUnits30Series = 49;

	internal const int FanTrueMaxUnits40Series = 60;

	internal const int FanTypeLarge = 0;

	internal const int FanTypeSmall = 1;

	// ══════════════════════════════════════════════════════════════════

	// ══════════════════════════════════════════════════════════════════

	internal const int PlMinWatts = 5;

	internal const int Pl1MaxWatts = 120;

	internal const int Pl2MaxWatts = 150;

	internal const int TccMinCelsius = 60;

	internal const int TccMaxCelsius = 105;

	internal const int Unset = 0;
	// 该上限只约束**界面/校验**，不在服务层夹取（服务层原样下发、由调用方负责取值合理）。
	internal const int StapmTimeMinSeconds = 1;

	internal const int StapmTimeMaxSeconds = 600;

	// ══════════════════════════════════════════════════════════════════
	// ④ 键盘灯（功能号 16/17/18）
	// ══════════════════════════════════════════════════════════════════

	internal static int BrightnessMax(DgpuGenerationKind generation)
	{

		return 3;
	}

	internal static bool IsKeyboardModeWritable(byte mode)
	{
		return mode == 1 || mode == 2;
	}

	internal static readonly string[] KeyboardEffectIds = { "Off", "Single", "Rainbow" };

	internal static string NormalizeKeyboardEffect(string effect)
	{
		if (!string.IsNullOrWhiteSpace(effect))
		{
			foreach (string id in KeyboardEffectIds)
			{
				if (string.Equals(id, effect, StringComparison.OrdinalIgnoreCase))
				{
					return id;
				}
			}
		}
		return "Single";
	}

	// ══════════════════════════════════════════════════════════════════

	// ══════════════════════════════════════════════════════════════════

	internal enum TempSource
	{

		Vendor,

		Lhm,

		Nvml,

		Acpi
	}

	internal static readonly TempSource[] CpuTempSources =
	{
		TempSource.Vendor,
		TempSource.Lhm,
		TempSource.Acpi
	};

	internal static readonly TempSource[] GpuTempSources =
	{
		TempSource.Vendor,
		TempSource.Lhm,
		TempSource.Nvml
	};

	internal static string DescribeTemperatureSources()
	{
		return "CPU=[" + Join(CpuTempSources) + "] · GPU=[" + Join(GpuTempSources) + "]";

		static string Join(TempSource[] sources)
		{
			string[] names = new string[sources.Length];
			for (int i = 0; i < sources.Length; i++)
			{
				names[i] = sources[i] switch
				{
					TempSource.Vendor => "厂商",
					TempSource.Lhm => "LHM",
					TempSource.Nvml => "NVML",
					TempSource.Acpi => "ACPI热区",
					_ => sources[i].ToString()
				};
			}
			return string.Join("→", names);
		}
	}
}
