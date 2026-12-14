using System;
using System.IO;
using System.Linq;
using System.Text;

namespace MROToolkit.Hardware.KeyboardWelcome;

// 写入目标仅由本次固件读取构造，基线文件只参与显示对比。
internal sealed class WelcomeVariable
{
    internal const string Name = "OemMagicVariable";
    internal const string UniWillName = "UniWillVariable";
    internal string VariableName { get; }
    internal const int Size = 180;
    internal const uint Attributes = 7;
    internal static readonly byte[] Lights = { 0, 8, 22, 36, 50 };
    private readonly byte[] original;
    internal bool Empty => original[0x17] == 0xFF;
    internal bool Enabled => original[0x11] == 1;
    internal byte Effect => Empty ? (byte)5 : original[0x19];
    internal byte Speed => Empty ? (byte)5 : original[0x1A];
    internal byte Light => Empty ? (byte)36 : original[0x1B];
    internal byte Direction => Empty ? (byte)0 : original[0x1D];
    internal byte ColorIndex => Empty ? (byte)8 : original[0x1C];

    private WelcomeVariable(byte[] bytes, string name)
    {
        original = (byte[])bytes.Clone();
        VariableName = name;
    }

    internal static WelcomeVariable Validate(byte[] data, uint attributes, int otherVariableError, string name = Name)
    {
        if (name is not (Name or UniWillName))
            throw new InvalidDataException("欢迎模式变量名称无效。");
        if (otherVariableError != 203)
            throw new InvalidDataException("需确认仅有一个可用的欢迎模式变量，另一变量返回未找到。");
        if (data.Length != Size || attributes != Attributes)
            throw new InvalidDataException($"需要 180 B、属性 0x07。当前 {data.Length} B、属性 0x{attributes:X2}。");
        if (data[0x0F] != 0x1A || !ValidTimerEffect(data[0x10]) || data[0x11] > 1 || data[0x12] != data[0x11] * 4
            || data.Skip(0x13).Take(4).Any(b => b != 0))
            throw new InvalidDataException("键盘欢迎模式计时字段与已验证布局不符。");
        if (data[0x17] == 0xFF)
        {
            if (data.Skip(0x17).Take(8).Any(b => b != 0xFF))
                throw new InvalidDataException("键盘欢迎模式效果字段不是完整的空槽。");
        }
        else if (data[0x17] != 8 || data[0x18] != 3 || data[0x1C] is not (8 or 9)
            || !ValidStored(data[0x19], data[0x1A], data[0x1B], data[0x1D]) || data[0x1E] > 100)
            throw new InvalidDataException("键盘欢迎模式效果字段或数值超出已验证范围。");
        return new WelcomeVariable(data, name);
    }

    private static bool ValidTimerEffect(byte value) => value == 0 || KeyboardWelcomeProtocol.Effects.Contains(value);

    // 键盘里已有厂商写入的效果码不一定在本程序的效果表里（例如星光 0x11）。只读校验不做白名单，
    // 否则整块欢迎模式设置被判只读、连开关都改不了；写入仍走 ValidSettings 的严格校验。
    private static bool ValidStored(byte effect, byte speed, byte light, byte direction) =>
        (effect is >= 1 and <= 52 || effect is 0xA3 or 0xA4 or 0xA5)
        && KeyboardWelcomeProtocol.Speeds.Contains(speed) && Lights.Contains(light) && direction <= 4;

    private static bool ValidSettings(byte effect, byte speed, byte light, byte direction) =>
        KeyboardWelcomeProtocol.Effects.Contains(effect) && KeyboardWelcomeProtocol.Speeds.Contains(speed) && Lights.Contains(light) && direction <= 4;

    internal sealed class Change
    {
        private readonly WelcomeVariable source;
        private readonly byte[] proposed;
        internal string VariableName => source.VariableName;
        internal string Preview { get; }
        internal bool HasChanges => Preview.Length > 0;
        internal bool Enabled => proposed[0x11] == 1;
        internal byte Effect { get; }
        internal byte StoredEffect => proposed[0x19];
        internal byte Speed => proposed[0x1A];
        internal byte Light => proposed[0x1B];
        internal byte Direction => proposed[0x1D];
        internal byte ColorIndex => proposed[0x1C];
        internal byte? SourceFirmware { get; }

        internal Change(WelcomeVariable source, bool enabled, byte effect, byte speed, byte light, byte direction, byte colorIndex, byte? firmware = null)
        {
            this.source = source;
            Effect = effect;
            SourceFirmware = firmware;
            if (!ValidSettings(effect, speed, light, direction) || colorIndex is not (0 or 8 or 9))
                throw new ArgumentException("请选择有效的欢迎模式参数。");
            var before = source.original;
            proposed = (byte[])before.Clone();
            proposed[0x11] = (byte)(enabled ? 1 : 0);
            proposed[0x12] = (byte)(enabled ? 4 : 0);
            if (enabled)
            {
                if (source.Empty)
                {
                    proposed[0x17] = 0x08;
                    proposed[0x18] = 0x03;
                    proposed[0x1C] = 0x08;
                    proposed[0x1E] = 0;
                }
                proposed[0x19] = (firmware is null or 0x12) && effect == 1 ? (byte)3 : effect;
                proposed[0x1A] = KeyboardWelcomeProtocol.HasSpeed(effect) ? speed : source.Speed;
                proposed[0x1B] = light;
                proposed[0x1D] = KeyboardWelcomeProtocol.HasDirection(effect) ? direction : source.Direction;
                // 厂商 Set_Welcome_Effect：0x17 记录固定索引 8（七色槽 9–15），末字节是保存位；
                // 0x0F 计时记录的第二个字节必须是这个效果码，否则固件开机不认。
                proposed[0x1C] = 8;
                proposed[0x1E] = 1;
                proposed[0x10] = proposed[0x19];
            }
            var changes = new StringBuilder();
            for (int i = 0; i < Size; i++)
            {
                if (before[i] == proposed[i]) continue;
                bool timer = i is 0x10 or 0x11 or 0x12;
                bool parameter = i is 0x19 or 0x1A or 0x1B or 0x1C or 0x1D or 0x1E;
                bool initialize = source.Empty && i >= 0x17 && i <= 0x1E;
                if (!timer && !(enabled && (parameter || initialize)))
                    throw new InvalidOperationException($"偏移 0x{i:X2} 超出键盘欢迎模式写入范围。");
                changes.AppendLine($"0x{i:X2}    {before[i]:X2} → {proposed[i]:X2}");
            }
            if (source.Empty && changes.Length > 0) changes.Insert(0, "首次初始化键盘欢迎模式效果区\n");
            Preview = changes.ToString();
        }

        internal WelcomeSnapshot Apply(Func<WelcomeSnapshot> read, Action<byte[]> write, string backupPath, Action<string> log)
        {
            if (!HasChanges) throw new InvalidOperationException("与当前配置相同，无需写入。");
            var before = source.original;
            log($"备份原值 · {VariableName} · {Path.GetFileName(backupPath)}");
            using (var file = new FileStream(backupPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(before, 0, before.Length);
                file.Flush(true);
            }
            if (!File.ReadAllBytes(backupPath).SequenceEqual(before)) throw new IOException("原始变量备份校验失败。");
            log("备份校验通过，开始写前复核");
            VerifyOriginal(read());
            log("写前复核一致，调用 SetFirmwareEnvironmentVariableExW");
            write((byte[])proposed.Clone());
            log("写入接口返回成功，开始回读");
            var verified = read();
            VerifyResult(verified);
            log("回读通过，180 字节及属性一致");
            return verified;
        }

        internal void VerifyResult(WelcomeSnapshot snapshot)
        {
            if (snapshot.Target == null || snapshot.Target.VariableName != VariableName)
                throw new IOException("写后变量名称或布局校验失败。");
            if (!snapshot.Target.original.SequenceEqual(proposed))
                throw new IOException("写后回读与预期不符。" + Differences(proposed, snapshot.Target.original));
        }

        internal void VerifyOriginal(WelcomeSnapshot snapshot)
        {
            var fresh = snapshot.Target;
            if (fresh == null || fresh.VariableName != VariableName)
                throw new InvalidOperationException("写前变量名称或布局校验失败，已取消写入。");
            if (!fresh.original.SequenceEqual(source.original))
                throw new InvalidOperationException("写前变量已变化，已取消写入。" + Differences(source.original, fresh.original));
        }

        private static string Differences(byte[] expected, byte[] actual)
        {
            var changes = new StringBuilder();
            for (int i = 0; i < Size; i++)
            {
                if (expected[i] == actual[i]) continue;
                changes.Append($" 0x{i:X2}");
                if (i >= 0x0F && i <= 0x1E) changes.Append($" 预期 {expected[i]:X2} 实际 {actual[i]:X2}");
            }
            return changes.ToString();
        }
    }
}
