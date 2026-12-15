using System;

namespace MROToolkit.Hardware;

/// <summary>Logo 灯的硬件形态。</summary>
internal enum LogoLightKind
{
	/// <summary>判不出来（非同方模具 / 没有 7001 设备 / 能力字节读不到）。调用方回退旧判据。</summary>
	Unknown = 0,

	/// <summary>字母形（USB lettering 流灯 Logo）。</summary>
	Lettering = 1,

	/// <summary>图标形（原 Logo 通道）。</summary>
	Icon = 2
}

internal static class LogoLightDetector
{
	internal static LogoLightKind Detect(MechrevoHw? hw)
	{
		try
		{
			// 已有能力字节就直接判：这条路不采机型事实，界面刷新时不会反复跑 WMI/注册表采集。
			IteLightingCapability? capability = hw?.IteCapability;
			if (capability != null)
			{
				LogoLightKind kind = capability.Value.LetteringLogo ? LogoLightKind.Lettering : LogoLightKind.Icon;
				Logger.WriteLineIfChanged("logo-kind", "[logo] 形态判定：" + Describe(kind) + " · " + capability.Value.Describe());
				return kind;
			}

			MachineIdentity identity = MachineIdentity.Collect();
			if (!identity.TongfangFamily)
			{
				Logger.WriteLineIfChanged("logo-kind", "[logo] 形态判定跳过：非同方模具，灯光按声明固定处理");
				return LogoLightKind.Unknown;
			}

			LogoLightKind hint = HintByGeneration(identity.GpuGeneration);
			Logger.WriteLineIfChanged("logo-kind",
				hint == LogoLightKind.Unknown
					? "[logo] 形态判定：无 7001 能力字节、代际未知 ⇒ 未知（沿用旧判据）"
					: "[logo] 形态判定：无 7001 能力字节 ⇒ 未知（代际 " + identity.GpuGeneration
						+ " 参考为" + Describe(hint) + "，不作判据；沿用旧判据）");
			return LogoLightKind.Unknown;
		}
		catch (Exception ex)
		{
			Logger.WriteLineIfChanged("logo-kind", "[logo] 形态判定失败：" + ex.GetType().Name + " ⇒ 未知（沿用旧判据）");
			return LogoLightKind.Unknown;
		}
	}

	internal static LogoLightKind HintByGeneration(string? generation)
	{
		if (string.IsNullOrWhiteSpace(generation))
		{
			return LogoLightKind.Unknown;
		}
		string text = generation.Trim();
		if (text.StartsWith("Gen", StringComparison.OrdinalIgnoreCase))
		{
			text = text.Substring(3);
		}
		if (!int.TryParse(text, out int series))
		{
			return LogoLightKind.Unknown;
		}
		if (series >= 50)
		{
			return LogoLightKind.Icon;
		}
		return series >= 30 ? LogoLightKind.Lettering : LogoLightKind.Unknown;
	}

	internal static string Describe(LogoLightKind kind)
	{
		return kind switch
		{
			LogoLightKind.Lettering => "字母形（lettering）",
			LogoLightKind.Icon => "图标形（原通道）",
			_ => "未知"
		};
	}
}
