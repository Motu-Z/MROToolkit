using System;
using System.Drawing;

namespace MROToolkit.Hardware;

/// <summary>键盘闪存里存档的一套固件灯效：退出程序与开机时由键盘自己播放。</summary>
public sealed class FirmwareArchive
{
	public int Mode { get; init; }

	public int Speed { get; init; } = 5;

	public int Brightness { get; init; } = 50;

	/// <summary>方向字节：波浪/跑马 1..4，按键类 0/1；其余按模式归一为 0。</summary>
	public int Direction { get; init; }

	public Color[] Colors { get; init; } = DefaultColors;

	public static readonly Color[] DefaultColors =
	{
		Color.Red, Color.FromArgb(255, 128, 0), Color.Yellow, Color.Lime, Color.Cyan, Color.Blue, Color.Magenta
	};

	/// <summary>校验并归一行参数；模式不可用返回 null。自定义画面（1051）不写进存档。</summary>
	internal static FirmwareArchive? Resolve(FirmwareArchive? archive, bool? perKeyHid = null)
	{
		if (archive == null) return null;
		if (FirmwareProtocol.IsCustomFrameMode(archive.Mode)) return null;
		if (!HidStreamerEffects.IsFirmwareAllowed(archive.Mode, perKeyHid)) return null;
		Color[] colors = archive.Colors is { Length: > 0 } source
			? (Color[])source.Clone()
			: (Color[])DefaultColors.Clone();
		if (colors.Length < DefaultColors.Length)
		{
			var padded = new Color[DefaultColors.Length];
			for (int i = 0; i < padded.Length; i++)
				padded[i] = i < colors.Length ? colors[i] : DefaultColors[i];
			colors = padded;
		}
		return new FirmwareArchive
		{
			Mode = archive.Mode,
			Speed = Math.Clamp(archive.Speed, 1, 10),
			Brightness = Math.Clamp(archive.Brightness, 1, 100),
			Direction = HidStreamerEffects.NormalizeDirection(archive.Mode, archive.Direction),
			Colors = colors
		};
	}
}
