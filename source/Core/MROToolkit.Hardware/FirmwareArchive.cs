using System;
using System.Collections.Generic;
using System.Drawing;
using MROToolkit.Contracts;
using MROToolkit.Hardware.KeyboardWelcome;

namespace MROToolkit.Hardware;

/// <summary>键盘闪存里存档的一套固件灯效：退出程序与开机时由键盘自己播放。</summary>
public sealed class FirmwareArchive
{
	public int Mode { get; init; }

	public int Speed { get; init; } = 5;

	public int Brightness { get; init; } = 50;

	public bool Reverse { get; init; }

	public Color[] Colors { get; init; } = DefaultColors;

	public static readonly Color[] DefaultColors =
	{
		Color.Red, Color.FromArgb(255, 128, 0), Color.Yellow, Color.Lime, Color.Cyan, Color.Blue, Color.Magenta
	};

	/// <summary>清 08H 通道 → 色槽 → 效果帧；persist=true 时末字节为保存位，写进键盘闪存。</summary>
	internal static byte[][] BuildFrames(FirmwareArchive archive, byte? firmware, bool persist)
	{
		if (archive == null || archive.Colors.Length == 0) throw new ArgumentException("存档至少要有一个颜色", nameof(archive));
		var frames = new List<byte[]> { new byte[] { 0, 8, 5, 0, 0, 0, 0, 0, 0 } };
		byte save = (byte)(persist ? 1 : 0);
		int slots = HidStreamerEffects.IsPalette(archive.Mode) ? 7 : HidStreamerEffects.HasColor(archive.Mode) ? 1 : 0;
		for (int slot = 0; slot < slots; slot++)
		{
			Color item = KeyboardWelcomeProtocol.DeviceColor(archive.Colors[Math.Min(slot, archive.Colors.Length - 1)], firmware);
			frames.Add(new byte[] { 0, 0x14, 0, (byte)(slot + 1), item.R, item.G, item.B, 0, save });
		}
		frames.Add(HidStreamerEffects.FirmwareFrame(archive.Mode, firmware, archive.Brightness, archive.Speed, archive.Reverse, persist: persist));
		return frames.ToArray();
	}
}
