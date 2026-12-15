using System;

namespace MROToolkit.Mode;

internal static class ModeProfileConfig
{

	internal static int Count
	{
		get
		{
			try
			{
				int slotCount = PerfModeService.SlotCount;
				return (slotCount > 0) ? slotCount : 1;
			}
			catch
			{
				return 1;
			}
		}
	}

	/// <summary>该**视觉模式**是否适用「模式 × 配置」绑定（排除自定义模式 3）。</summary>
	internal static bool IsBindable(int visualMode)
	{
		return visualMode == 0 || visualMode == 1 || visualMode == 2;
	}

	internal static string? KeyFor(int visualMode)
	{
		return visualMode switch
		{
			2 => "mode_cfg_office",
			0 => "mode_cfg_gaming",
			1 => "mode_cfg_turbo",
			_ => null,
		};
	}

	/// <summary>读取该模式绑定的配置号（0 起）。未设置时返回 0 —— 即保持 LM 原有行为。</summary>
	internal static int Get(int visualMode)
	{
		string? text = KeyFor(visualMode);
		if (text == null)
		{
			return 0;
		}
		// 0.293.5.1 基线：未设置时下发 ProfileIndex=0。
		return Math.Clamp(AppConfig.Get(text, 0), 0, Count - 1);
	}

	/// <summary>设置该模式绑定的配置号。下次切到该模式时随 Action 一起下发。</summary>
	internal static void Set(int visualMode, int profileIndex)
	{
		string? text = KeyFor(visualMode);
		if (text == null)
		{
			return;
		}
		int num = Math.Clamp(profileIndex, 0, Count - 1);
		AppConfig.Set(text, num);
		Logger.WriteLine($"ModeProfileConfig: visualMode={visualMode} profile={num} count={Count}");
	}

	internal static PerfModeKind BuiltInKind(int visualMode) => visualMode switch
	{
		2 => PerfModeKind.Silent,
		1 => PerfModeKind.Turbo,
		_ => PerfModeKind.Balanced
	};

	internal static string? GetSharedCustomModeId(int visualMode)
	{
		if (!IsBindable(visualMode))
		{
			return null;
		}
		string? id = AppConfig.GetString("mode_shared_custom_" + visualMode);
		return id != null && PerfModeCollection.TryParseCustomOrdinal(id, out _) ? id : null;
	}

	internal static string? PendingLegacyProfile(int visualMode)
	{
		if (AppConfig.Exists("mode_shared_custom_" + visualMode))
			return null;

		string id = $"fw{visualMode}p{Get(visualMode)}";
		return PerfModeStore.LoadSettings(id).IsUntouched ? null : id;
	}

	internal static void MigrateSelectedProfile(int visualMode)
	{
		if (AppConfig.Exists("mode_shared_custom_" + visualMode))
		{
			return;
		}
		string? oldId = PendingLegacyProfile(visualMode);
		if (oldId == null)
		{
			SetSharedCustomModeId(visualMode, null);
			return;
		}
		if (PerfModeStore.AddCustom(oldId) is { } custom)
		{
			PerfModeStore.SaveName(custom.Id, GetName(visualMode, Get(visualMode)));
			SetSharedCustomModeId(visualMode, custom.Id);
		}
	}

	internal static void ClearSharedCustomBindings(string modeId)
	{
		foreach (int visualMode in new[] { 0, 1, 2 })
		{
			if (string.Equals(GetSharedCustomModeId(visualMode), modeId, StringComparison.Ordinal))
			{
				SetSharedCustomModeId(visualMode, null);
			}
		}
	}

	internal static void SetSharedCustomModeId(int visualMode, string? modeId)
	{
		if (!IsBindable(visualMode))
		{
			return;
		}
		string key = "mode_shared_custom_" + visualMode;
		if (string.IsNullOrWhiteSpace(modeId))
		{
			AppConfig.Set(key, "default");
		}
		else
		{
			AppConfig.Set(key, modeId);
		}
		AppConfig.Flush();
		Logger.WriteLine($"ModeProfileConfig: visualMode={visualMode} sharedCustom={modeId ?? "(none)"}");
	}

	internal static string? GetName(int visualMode, int profileIndex)
	{
		string? text = NameKeyFor(visualMode, profileIndex);
		if (text == null)
		{
			return null;
		}
		string? text2 = AppConfig.GetString(text, null);
		return string.IsNullOrWhiteSpace(text2) ? null : text2;
	}

	/// <summary>Save the custom name for this config; null/blank clears it.</summary>
	internal static void SetName(int visualMode, int profileIndex, string? name)
	{
		string? text = NameKeyFor(visualMode, profileIndex);
		if (text == null)
		{
			return;
		}
		string text2 = (name ?? "").Trim();
		AppConfig.Set(text, text2);
		Logger.WriteLine($"ModeProfileConfig: name visualMode={visualMode} profile={profileIndex} name={text2}");
	}

	private static string? NameKeyFor(int visualMode, int profileIndex)
	{
		string? text = KeyFor(visualMode);
		if (text == null)
		{
			return null;
		}
		return text.Replace("mode_cfg_", "mode_name_") + "_" + Math.Clamp(profileIndex, 0, Count - 1);
	}
}
