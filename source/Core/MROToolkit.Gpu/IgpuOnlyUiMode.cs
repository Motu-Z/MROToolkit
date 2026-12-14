using System;
using MROToolkit.Helpers;

namespace MROToolkit.Gpu;

internal static class IgpuOnlyUiMode
{

	internal const string Key = "igpu_only_ui";

	internal const string MarkerKey = "igpu_only_ui_v2";

	internal const string Auto = "auto";

	internal const string Show = "show";

	internal const string Hide = "hide";

	private static bool _legacyChecked;

	/// <summary>当前判据（已含老值迁移解读）：只会返回 <c>auto</c> / <c>show</c> / <c>hide</c>。</summary>
	internal static string Current()
	{
		EnsureLegacyMigrated();
		return Normalize(AppConfig.GetString(Key) ?? string.Empty);
	}

	internal static bool IsForcedShow => string.Equals(Current(), Show, StringComparison.OrdinalIgnoreCase);

	internal static bool IsForcedHide => string.Equals(Current(), Hide, StringComparison.OrdinalIgnoreCase);

	internal static void Set(string mode)
	{
		AppConfig.Set(Key, NormalizeForWrite(mode));
		AppConfig.Set(MarkerKey, 1);
		AppConfig.Flush();
	}

	private static string NormalizeForWrite(string mode)
	{
		if (string.Equals(mode, Show, StringComparison.OrdinalIgnoreCase))
		{
			return Show;
		}
		if (string.Equals(mode, Hide, StringComparison.OrdinalIgnoreCase))
		{
			return Hide;
		}
		return Auto;
	}

	private static string Normalize(string raw)
	{
		string value = (raw ?? string.Empty).Trim();
		if (string.Equals(value, Hide, StringComparison.OrdinalIgnoreCase))
		{
			return Hide;
		}
		if (string.Equals(value, Auto, StringComparison.OrdinalIgnoreCase))
		{
			return Auto;
		}
		if (string.Equals(value, Show, StringComparison.OrdinalIgnoreCase))
		{
			// 标记已落盘 ⇒ 新值域，show 就是"强制显示"；标记缺失 ⇒ 老装机，show 是放行值 ⇒ 按 auto 解读。
			return (AppConfig.Get(MarkerKey, 0) == 1) ? Show : Auto;
		}
		// 空值 / 未知值（老装机只可能是 show/hide）：一律 auto（新默认，交给硬件判据）。
		return Auto;
	}

	private static void EnsureLegacyMigrated()
	{
		if (_legacyChecked)
		{
			return;
		}
		_legacyChecked = true;
		if (AppConfig.Get(MarkerKey, 0) == 1 || Program.UiAuditMode)
		{
			return;
		}
		string raw = AppConfig.GetString(Key) ?? string.Empty;
		bool migrated = string.Equals(raw.Trim(), Show, StringComparison.OrdinalIgnoreCase);
		if (migrated)
		{
			AppConfig.Set(Key, Auto);
		}
		AppConfig.Set(MarkerKey, 1);
		AppConfig.Flush();
		if (migrated)
		{
			Logger.WriteLine($"[igpu-ui] igpu_only_ui 迁移：show -> auto（机型={AppConfig.GetModel()}；旧的 show 是「放行值」，auto 才按硬件判据；hide 保持不变）");
		}
	}
}
