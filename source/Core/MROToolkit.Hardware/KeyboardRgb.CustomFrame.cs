using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;

namespace MROToolkit.Hardware;

/// <summary>
/// 固件自定义逐键画面（1051）：键位表、512B 帧构造/还原、当前设备存档（custom-frame.json）、最近本地帧快照。
/// <para>1051 是一次性画面：不进 kbHidMode / 通道存档 / 固件存档，重启回落由调用方决定。</para>
/// </summary>
public partial class KeyboardRgb
{
	private readonly object _localFrameLock = new();
	private readonly byte[] _localFrameSnapshot = new byte[BufSize];
	private bool _localFrameValid;

	internal string CustomFramePath
	{
		get
		{
			if (_configPathOverride != null)
			{
				string full = Path.GetFullPath(_configPathOverride);
				string? directory = Path.GetDirectoryName(full);
				return Path.Combine(string.IsNullOrEmpty(directory) ? "." : directory, CustomFrameStore.FileName);
			}
			return CustomFrameStore.DefaultPath();
		}
	}

	/// <summary>按键名表（Keymap 顺序）；画布按这个顺序组织颜色数组。</summary>
	public IReadOnlyList<string> CustomKeyNames
	{
		get
		{
			var names = new string[Keymap.Length];
			for (int i = 0; i < Keymap.Length; i++) names[i] = Keymap[i].Name;
			return names;
		}
	}

	/// <summary>102 键物理中心坐标（键距单位，x 0..19、y 0..5；方向键与主键区同处底行）。</summary>
	public IReadOnlyList<(string Name, double X, double Y)> CustomKeyCenters()
	{
		var list = new (string, double, double)[Keymap.Length];
		for (int i = 0; i < Keymap.Length; i++)
		{
			list[i] = (Keymap[i].Name, Keymap[i].X, Keymap[i].Y);
		}
		return list;
	}

	/// <summary>按键颜色数组（Keymap 顺序）→ 512 字节逐键画面帧；未着色键为黑。</summary>
	public static byte[] BuildCustomFrame(IReadOnlyList<Color> colors)
	{
		var frame = new byte[BufSize];
		if (colors == null) return frame;
		int count = Math.Min(colors.Count, Keymap.Length);
		for (int i = 0; i < count; i++)
		{
			Color color = colors[i];
			if (color.R == 0 && color.G == 0 && color.B == 0) continue;
			SetKey(frame, Keymap[i].Offset, color.R, color.G, color.B);
		}
		return frame;
	}

	/// <summary>512 字节逐键画面帧 → 按键颜色数组（Keymap 顺序）。</summary>
	public static Color[] ColorsFromCustomFrame(byte[] frame)
	{
		var colors = new Color[Keymap.Length];
		for (int i = 0; i < colors.Length; i++)
		{
			int offset = Keymap[i].Offset;
			colors[i] = frame != null && frame.Length >= BufSize && offset >= 0 && offset + 2 < BufSize
				? Color.FromArgb(255, frame[offset], frame[offset + 1], frame[offset + 2])
				: Color.FromArgb(255, 0, 0, 0);
		}
		return colors;
	}

	/// <summary>当前设备是否存过可用的自定义画面（文件存在且结构有效）。</summary>
	public bool HasSavedCustomFrame
	{
		get
		{
			CustomFrameStore.LoadResult result = CustomFrameStore.Load(CustomFramePath);
			return result.Ok;
		}
	}

	/// <summary>读取当前设备存档画面 → 按键颜色数组（Keymap 顺序）；没存过或损坏返回 null。</summary>
	public Color[]? LoadSavedCustomFrame(out string error)
	{
		CustomFrameStore.LoadResult result = CustomFrameStore.Load(CustomFramePath);
		error = result.Error;
		if (!result.Ok) return null;
		var colors = new Color[Keymap.Length];
		for (int i = 0; i < colors.Length; i++)
		{
			colors[i] = result.Keys.TryGetValue(Keymap[i].Name, out Color color)
				? color
				: Color.FromArgb(255, 0, 0, 0);
		}
		return colors;
	}

	/// <summary>保存按键颜色到当前设备 custom-frame.json（只写非黑键）。</summary>
	public bool SaveCustomFrame(IReadOnlyList<Color> colors, out string error)
	{
		if (colors == null || colors.Count < Keymap.Length)
		{
			error = "按键颜色数量不足";
			return false;
		}
		var keys = new Dictionary<string, Color>(StringComparer.Ordinal);
		for (int i = 0; i < Keymap.Length; i++)
		{
			Color color = colors[i];
			if (color.R == 0 && color.G == 0 && color.B == 0) continue;
			keys[Keymap[i].Name] = Color.FromArgb(255, color.R, color.G, color.B);
		}
		return CustomFrameStore.Save(CustomFramePath, keys, out error);
	}

	/// <summary>用按键颜色数组下发 1051 自定义画面；persist=true 写键盘闪存（断电保持）。</summary>
	public bool PlayFirmwareCustomFrame(IReadOnlyList<Color> colors, bool persist = false) =>
		PlayFirmwareCustomFrame(BuildCustomFrame(colors), persist);

	/// <summary>取最近一次本地渲染帧（512B 原始颜色，未乘亮度）；当前不是本地画面时返回 false。</summary>
	public bool TryCaptureLocalFrame(out Color[] colors)
	{
		var snapshot = new byte[BufSize];
		lock (_localFrameLock)
		{
			if (!_localFrameValid)
			{
				colors = Array.Empty<Color>();
				return false;
			}
			Buffer.BlockCopy(_localFrameSnapshot, 0, snapshot, 0, BufSize);
		}
		colors = ColorsFromCustomFrame(snapshot);
		return true;
	}

	private void SnapshotLocalFrame(byte[] frame)
	{
		if (IsLayerEngine) return;
		lock (_localFrameLock)
		{
			Buffer.BlockCopy(frame, 0, _localFrameSnapshot, 0, BufSize);
			_localFrameValid = true;
		}
	}

	private void InvalidateLocalFrame()
	{
		lock (_localFrameLock)
		{
			_localFrameValid = false;
		}
	}
}
