using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text;

namespace MROToolkit.Hardware;

internal sealed record WujieLnlTelemetry(long TakenAt, IReadOnlyDictionary<int, byte> Registers)
{
    private static readonly int[] Addresses =
    {
        0x740, 0x726, 0x727, 0x74E, 0x751, 0x767, 0x768,
        0x783, 0x784, 0x785, 0x786, 0x78B, 0x78C,
        0x730, 0x731, 0x732, 0x733, 0x734, 0x735, 0x736, 0x737,
        0x7A7, 0x7A8, 0x7A9, 0x7AA, 0x7D8, 0x7D9, 0x7DA
    };

    internal int OperatingMode => DecodeOperatingMode(Registers[0x751], Registers[0x727]);
    internal int Pl1 => PowerValue(Registers[0x783]);
    internal int Pl2 => PowerValue(Registers[0x784]);
    internal int Pl4 => PowerValue(Registers[0x785]);
    internal int TccOffset => Registers[0x786] == byte.MaxValue ? -1 : Registers[0x786] & 0x7F;
    internal bool TccEnabled => Registers[0x786] != byte.MaxValue && (Registers[0x786] & 0x80) != 0;

    internal static int DecodeOperatingMode(byte fanMode, byte flags)
    {
        if (fanMode == byte.MaxValue || flags == byte.MaxValue) return -1;
        if ((flags & 0x40) != 0) return 3;
        return (fanMode & 0x90) switch { 0 => 1, 0x80 => 0, 0x10 => 2, _ => -1 };
    }

    internal static int PowerValue(byte value) => value is 0 or byte.MaxValue ? -1 : value;

    internal static WujieLnlTelemetry? Read()
    {
        if (!AcpiDriverEc.TryReadMany(Addresses, out byte[] values)) return null;
        var registers = new Dictionary<int, byte>(Addresses.Length);
        for (int index = 0; index < Addresses.Length; index++) registers.Add(Addresses[index], values[index]);
        return new WujieLnlTelemetry(Environment.TickCount64, new ReadOnlyDictionary<int, byte>(registers));
    }

    internal string Describe()
    {
        var text = new StringBuilder();
        text.AppendLine("[无界 LNL EC 只读状态]");
        text.AppendLine($"快照年龄={Math.Max(0, Environment.TickCount64 - TakenAt)}ms · 固件档位={OperatingMode}（0=Office，1=Gaming，2=Turbo，3=Custom，-1=未知）");
        text.AppendLine($"PL1 设置={Pl1}W · PL2 设置={Pl2}W · PL4 原始设置={Pl4} · TCC offset={TccOffset} · TCC 使能={TccEnabled}");
        text.AppendLine("功耗 -1 表示未设置或无有效值；默认值和当前设置分别记录，TCC offset 不代表绝对温度。");
        text.AppendLine($"Fn 锁={Bit(0x74E, 0x10)} · Win 锁={Bit(0x768, 0x01)} · 摄像头断电位={Bit(0x727, 0x08)} · 关机 USB 给电={Bit(0x767, 0x10)} · 来电自启={Bit(0x726, 0x08)} · 强冷={Bit(0x751, 0x40)} · PL4 倍率位={Bit(0x727, 0x80)}");
        foreach (var register in Registers) text.AppendLine($"EC 0x{register.Key:X3}=0x{register.Value:X2}");
        text.AppendLine("内置默认值：Gaming PL1/PL2/PL4/DState=0x730–0x733，Office=0x734–0x737，Turbo=0x7A7–0x7AA；默认 TCC=0x7D8/0x7D9/0x7DA。");
        return text.ToString();
    }

    private string Bit(int address, int mask) => Registers[address] == byte.MaxValue
        ? "未知" : (Registers[address] & mask) != 0 ? "1" : "0";
}
