using System;
using System.Collections.Generic;
using System.Drawing;
using MROToolkit.Contracts;

namespace MROToolkit.Hardware;

internal readonly record struct FirmwareWrite(bool Output, byte[] Data);

/// <summary>固件效果的一套完整写序列：初始化 → 色槽 → 效果帧；纯帧构造，不碰设备。</summary>
internal sealed class FirmwareFrameSet
{
    private static readonly byte[] InitFeature = { 0, 0x12, 0, 3, 0, 0, 0, 0, 0 };
    private static readonly byte[] FrameFeature = { 0, 0x12, 0, 0, 8, 0, 0, 0, 0 };

    private readonly List<FirmwareWrite> _writes;
    private readonly byte[] _effectFrame;

    internal int Mode { get; }
    internal bool Persist { get; }
    internal IReadOnlyList<FirmwareWrite> Writes => _writes;
    internal byte[] EffectFrame => _effectFrame;

    private FirmwareFrameSet(int mode, bool persist, List<FirmwareWrite> writes, byte[] effectFrame)
    {
        Mode = mode;
        Persist = persist;
        _writes = writes;
        _effectFrame = effectFrame;
    }

    internal static FirmwareFrameSet Build(int mode, byte? firmware, int brightness, int speed, int direction,
        Color[]? colors, bool persist, bool? perKeyHid = null)
    {
        if (FirmwareProtocol.IsCustomFrameMode(mode))
            throw new ArgumentException("自定义画面请使用 BuildCustom", nameof(mode));
        if (!HidStreamerEffects.IsFirmwareAllowed(mode, perKeyHid))
            throw new ArgumentException("灯效不可用或未通过验证", nameof(mode));
        var writes = new List<FirmwareWrite>
        {
            new(false, (byte[])InitFeature.Clone()),
            new(true, new byte[65])
        };
        byte save = (byte)(persist ? 1 : 0);
        EffectColorBehavior behavior = EffectRegistry.ColorOf(mode);
        if (colors == null || colors.Length == 0) colors = FirmwareArchive.DefaultColors;
        if (behavior != EffectColorBehavior.None)
        {
            for (int slot = 7; slot >= 1; slot--)
            {
                Color item = behavior == EffectColorBehavior.Single
                    ? colors[0]
                    : colors[Math.Min(slot - 1, colors.Length - 1)];
                item = KeyboardWelcome.KeyboardWelcomeProtocol.DeviceColor(item, firmware);
                writes.Add(new FirmwareWrite(false, new byte[] { 0, 0x14, 0, (byte)slot, item.R, item.G, item.B, 0, save }));
            }
        }
        byte[] effect = HidStreamerEffects.FirmwareFrame(mode, brightness, speed, direction, persist);
        writes.Add(new FirmwareWrite(false, effect));
        return new FirmwareFrameSet(mode, persist, writes, effect);
    }

    /// <summary>自定义逐键画面（eff=51）：初始化 → 零 OUT → 启用帧 → 帧特征 → 8×64B 帧分块。</summary>
    internal static FirmwareFrameSet BuildCustom(byte[] frame, int brightness, bool persist)
    {
        if (frame == null || frame.Length != 512)
            throw new ArgumentException("自定义画面帧长度必须为 512", nameof(frame));
        byte[] effect = HidStreamerEffects.FirmwareFrame(FirmwareProtocol.CustomFrameMode, brightness, 0, 0, persist);
        var writes = new List<FirmwareWrite>
        {
            new(false, (byte[])InitFeature.Clone()),
            new(true, new byte[65]),
            new(false, effect),
            new(false, (byte[])FrameFeature.Clone())
        };
        for (int i = 0; i < 8; i++)
        {
            var chunk = new byte[65];
            Buffer.BlockCopy(frame, i * 64, chunk, 1, 64);
            writes.Add(new FirmwareWrite(true, chunk));
        }
        return new FirmwareFrameSet(FirmwareProtocol.CustomFrameMode, persist, writes, effect);
    }

    internal static FirmwareFrameSet FromArchive(FirmwareArchive archive, byte? firmware, bool persist,
        bool? perKeyHid = null)
    {
        FirmwareArchive? valid = FirmwareArchive.Resolve(archive, perKeyHid)
            ?? throw new ArgumentException("灯效不可用或参数无效", nameof(archive));
        return Build(valid.Mode, firmware, valid.Brightness, valid.Speed, valid.Direction, valid.Colors, persist, perKeyHid);
    }

    /// <summary>按序写出；首次失败即停。返回已成功写出的条数。</summary>
    internal int WriteTo(Func<byte[], bool> setFeature, Func<byte[], bool> writeOutput, Action<string> log)
    {
        for (int i = 0; i < _writes.Count; i++)
        {
            FirmwareWrite item = _writes[i];
            bool ok = item.Output ? writeOutput(item.Data) : setFeature(item.Data);
            if (ok) continue;
            log($"第 {i + 1}/{_writes.Count} 帧写入失败 {BitConverter.ToString(item.Data)}");
            return i;
        }
        return _writes.Count;
    }
}
