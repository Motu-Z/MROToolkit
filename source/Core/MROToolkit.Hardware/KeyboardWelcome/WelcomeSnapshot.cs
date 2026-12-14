using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace MROToolkit.Hardware.KeyboardWelcome;

internal sealed class WelcomeSnapshot
{
    internal static readonly string[] Variables = { WelcomeVariable.UniWillName, WelcomeVariable.Name };
    private const int FirstOffset = 0x0F;
    private const int FieldSize = 8;
    private static readonly string[] Fields = { "RGBKeyboard1A", "RGBKeyboard08", "SmartLightbar1A", "SmartLightbar08" };
    private readonly Dictionary<string, (int Length, byte[] Data)> samples = new();
    internal Dictionary<string, string> Errors { get; } = new();
    internal DateTimeOffset Captured { get; private set; } = DateTimeOffset.Now;
    internal WelcomeVariable? Target { get; private set; }
    internal string ReadOnlyReason { get; private set; } = "需要读取有效的 UniWillVariable 或 OemMagicVariable。";

    internal void CheckTarget(byte[] data, uint attributes, int otherVariableError, string name = WelcomeVariable.Name)
    {
        Target = null;
        try { Target = WelcomeVariable.Validate(data, attributes, otherVariableError, name); }
        catch (InvalidDataException ex) { ReadOnlyReason = ex.Message; }
    }

    internal bool HasData => samples.Count > 0;

    internal void Add(string name, byte[] buffer, int length)
    {
        if (length <= FirstOffset || length > buffer.Length)
        {
            Errors[name] = $"变量长度 {length} B，未覆盖欢迎模式字段";
            return;
        }
        samples.Add(name, (length, buffer.Skip(FirstOffset).Take(Math.Min(length - FirstOffset, Fields.Length * FieldSize)).ToArray()));
    }

    internal string Describe(WelcomeSnapshot? baseline)
    {
        var text = new StringBuilder();
        foreach (string name in Variables)
        {
            if (!samples.TryGetValue(name, out var sample))
            {
                text.AppendLine(name + "  ·  " + (Errors.TryGetValue(name, out var error) ? error : "无样本"));
                text.AppendLine();
                continue;
            }
            text.AppendLine($"{name}  ·  {sample.Length} B");
            if (baseline != null)
            {
                if (!baseline.samples.TryGetValue(name, out var previous)) text.AppendLine("基线中没有此变量");
                else if (sample.Length != previous.Length) text.AppendLine($"基线长度为 {previous.Length} B，布局可能有变，跳过对比");
                else AppendChanges(text, previous.Data, sample.Data);
            }
            for (int i = 0; i < Fields.Length; i++)
            {
                int offset = i * FieldSize;
                int available = Math.Min(FieldSize, sample.Data.Length - offset);
                string raw = available > 0 ? BitConverter.ToString(sample.Data, offset, available).Replace('-', ' ') : "—";
                text.AppendLine($"0x{FirstOffset + offset:X2}  {Fields[i],-15}  {raw}");
                text.AppendLine(available < FieldSize ? "  数据不足" : "  " + Decode(sample.Data, offset, i));
            }
            text.AppendLine();
        }
        return text.ToString().TrimEnd();
    }

    private static void AppendChanges(StringBuilder text, byte[] before, byte[] after)
    {
        var changes = new List<string>();
        for (int i = 0; i < after.Length; i++)
        {
            if (after[i] != before[i])
                changes.Add($"0x{FirstOffset + i:X2} {before[i]:X2}→{after[i]:X2}");
        }
        text.AppendLine(changes.Count == 0 ? $"已读取的 {after.Length} 字节与基线相同" : $"与基线相比有 {changes.Count} 字节变化");
        if (changes.Count > 0) text.AppendLine(string.Join("   ", changes));
    }

    private static string Decode(byte[] bytes, int offset, int field)
    {
        var data = bytes.Skip(offset).Take(FieldSize).ToArray();
        if (data.All(b => b == 0) || data.All(b => b == 255)) return "空值或未初始化";
        bool timer = field % 2 == 0;
        bool lightbar = field >= 2;
        if (timer)
        {
            if (data[0] != 0x1A || data[2] > 1) return "计时字段格式不匹配，仅显示原始值";
            string state = data[2] == 1 ? "启用" : "关闭";
            return $"{state}  ·  效果 {Effect(data[1], lightbar)}  ·  超时值 {data[3]}";
        }
        if (data[0] != 0x08 || data[1] != 3) return "欢迎模式字段格式不匹配，仅显示原始值";
        string direction = data[6] switch
        {
            0 => "默认", 1 => "左→右", 2 => "右→左", 3 => "下→上", 4 => "上→下", _ => "未知"
        };
        string color = data[5] switch { 0 => "内置配色", 8 => "七色循环", 9 => "单色", _ => $"颜色索引 {data[5]}" };
        return $"{Effect(data[2], lightbar)}  ·  速度 {data[3]}  ·  亮度 {data[4]}  ·  {color}"
            + $"{Environment.NewLine}  方向 {direction} ({data[6]})  ·  末字节 0x{data[7]:X2}";
    }

    internal static string Effect(byte code, bool lightbar)
    {
        string? label = lightbar ? code switch
        {
            3 or 32 => "彩色波浪", _ => null
        } : KeyboardWelcomeProtocol.Name(code);
        return label == null ? $"0x{code:X2}" : $"{label} (0x{code:X2})";
    }

    internal string Export(WelcomeSnapshot? baseline)
    {
        var report = new StringBuilder();
        report.AppendLine("MRT · NVRAM 欢迎模式读取报告");
        report.AppendLine($"变量 GUID  {FirmwareReader.VendorGuid}");
        report.AppendLine("范围  变量绝对偏移 0x0F–0x2E，每变量最多 32 字节");
        report.AppendLine("按 50GCU 候选布局解析。速度、亮度、超时为原始值，方向按写入布局解释，实际播放需观察。");
        report.AppendLine();
        if (baseline != null)
        {
            report.AppendLine($"基线  {baseline.Captured:yyyy-MM-dd HH:mm:ss zzz}");
            report.AppendLine(baseline.Describe(null));
            report.AppendLine();
        }
        report.AppendLine($"本次采集  {Captured:yyyy-MM-dd HH:mm:ss zzz}");
        report.AppendLine(Describe(baseline));
        return report.ToString();
    }

    internal void Save(string path)
    {
        if (!HasData) throw new InvalidOperationException("当前没有可保存的欢迎模式字段。");
        var lines = new List<string> { Captured.ToString("O", CultureInfo.InvariantCulture) };
        foreach (var item in samples)
            lines.Add($"{item.Key}|{item.Value.Length}|{Convert.ToBase64String(item.Value.Data)}");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllLines(temp, lines);
        if (File.Exists(path)) File.Replace(temp, path, null);
        else File.Move(temp, path);
    }

    internal static WelcomeSnapshot Load(string path)
    {
        string[] lines = File.ReadAllLines(path);
        if (lines.Length < 2 || lines.Length > Variables.Length + 1) throw new InvalidDataException();
        var result = new WelcomeSnapshot { Captured = DateTimeOffset.ParseExact(lines[0], "O", CultureInfo.InvariantCulture) };
        foreach (string row in lines.Skip(1))
        {
            string[] parts = row.Split('|');
            if (parts.Length != 3 || !Variables.Contains(parts[0]) || !int.TryParse(parts[1], out int length)
                || length <= FirstOffset || length > 4096) throw new InvalidDataException();
            byte[] data = Convert.FromBase64String(parts[2]);
            if (data.Length != Math.Min(Fields.Length * FieldSize, length - FirstOffset)) throw new InvalidDataException();
            result.samples.Add(parts[0], (length, data));
        }
        return result;
    }
}
