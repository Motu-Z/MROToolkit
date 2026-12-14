using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using Microsoft.Win32;

namespace MROToolkit.Hardware.KeyboardWelcome;

internal sealed class KeyboardCache
{
    private const string Root = @"SOFTWARE\OEM\GamingCenter2";
    private readonly RegistryView view;
    private readonly string type;
    private readonly int project;
    private readonly string original;
    private readonly string? daily;
    private string ValueName => $"{project}_LastWelcomeEffect";
    private string KeyPath => $@"{Root}\RGBKeyboard\{type}";
    internal string Label => $@"{view}\{type}\{ValueName}";

    internal KeyboardCache(RegistryView view, string type, int project, string original, string? daily)
    {
        this.view = view;
        this.type = type;
        this.project = project;
        this.original = original;
        this.daily = daily;
    }

    [DataContract]
    private sealed class Settings : IExtensibleDataObject
    {
        public ExtensionDataObject? ExtensionData { get; set; }
        [DataMember(Name = "save_mode")] public int Mode { get; set; }
        [DataMember(Name = "save_effect", IsRequired = true)] public byte Effect { get; set; }
        [DataMember(Name = "save_light")] public byte Light { get; set; }
        [DataMember(Name = "save_speed")] public byte Speed { get; set; }
        [DataMember(Name = "save_direction")] public byte Direction { get; set; }
        [DataMember(Name = "save_layout_color")] public Palette? Color { get; set; }
    }

    [DataContract]
    private sealed class Palette
    {
        [DataMember] public bool isCircular { get; set; }
        [DataMember] public int ColorBlocks { get; set; }
        [DataMember] public Rgb[]? ColorBuffer { get; set; }
    }

    [DataContract]
    private sealed class Rgb
    {
        [DataMember] public int ID { get; set; }
        [DataMember] public byte R { get; set; }
        [DataMember] public byte G { get; set; }
        [DataMember] public byte B { get; set; }
    }

    private static Settings Parse(string json)
    {
        if (json.Length == 0 || json.Length > 131072) throw new InvalidDataException("配置缓存长度异常。");
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        var serializer = new DataContractJsonSerializer(typeof(Settings));
        return serializer.ReadObject(stream) as Settings ?? throw new InvalidDataException();
    }

    internal static string Describe(string json)
    {
        var item = Parse(json);
        var colors = item.Color?.ColorBuffer;
        string swatch = "";
        if (colors?.Length > 0 && colors[0] != null)
            swatch = $" · 首色 #{colors[0].R:X2}{colors[0].G:X2}{colors[0].B:X2}";
        return $"{WelcomeSnapshot.Effect(item.Effect, false)} · 速度 {item.Speed} · 亮度 {item.Light} · 方向 {item.Direction}{swatch}";
    }

    private static bool MatchesFirmware(string type, byte? firmware) => firmware switch
    {
        0x12 => type is "MEZone_2nd_101" or "MEZone_2nd_102",
        0x13 or 0x16 => type is "MEZone_2p1nd_85" or "MEZone_2p1nd_86" or "MEZone_2p1nd_87" or "MEZone_2p1nd_88",
        0x14 => type is "MEZone_2p2nd_97" or "MEZone_2p2nd_98" or "MEZone_2p2nd_99" or "MEZone_2p2nd_100",
        0x20 => type is "MEZone_3nd_98" or "MEZone_3nd_99",
        0x22 => type is "MEZone_3p1nd_101" or "MEZone_3p1nd_102" or "MEZone_3p1nd_103" or "MEZone_3p1nd_104",
        _ => false
    };

    internal static KeyboardCache? Find(byte? firmware, Action<string> log)
    {
        KeyboardCache? match = null;
        if (firmware == null) return null;
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var root = machine.OpenSubKey(Root);
            if (root?.GetValue("ProjectID") is not int id || id < 1 || id > 255) continue;
            using var keyboards = root.OpenSubKey("RGBKeyboard");
            if (keyboards == null) continue;
            foreach (string type in keyboards.GetSubKeyNames().Where(t => MatchesFirmware(t, firmware)))
            {
                using var key = keyboards.OpenSubKey(type);
                string name = $"{id}_LastWelcomeEffect";
                if (key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string json
                    || key.GetValueKind(name) != RegistryValueKind.String) continue;
                if (match != null)
                {
                    log("存在多条匹配的欢迎模式缓存，跳过缓存同步。");
                    return null;
                }
                try
                {
                    if (Parse(json).Mode != 2) return null;
                }
                catch (Exception ex) when (ex is SerializationException or InvalidDataException or FormatException)
                {
                    log($"欢迎模式缓存格式无法确认，跳过缓存同步 · {ex.GetType().Name}");
                    return null;
                }
                var daily = key.GetValue($"{id}_LastEffect", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                match = new KeyboardCache(view, type, id, json, daily);
            }
        }
        return match;
    }

    internal Color[] DailyColors(byte[] frame, Action<string> log)
    {
        if (daily == null || frame[2] != 2 || frame[6] is not (1 or 8)) return Array.Empty<Color>();
        try
        {
            var settings = Parse(daily);
            var palette = settings.Color;
            int count = frame[6] == 8 ? 7 : 1;
            if (settings.Mode != 1 || settings.Effect != frame[3] || settings.Speed != frame[4]
                || settings.Direction != frame[7] || palette?.ColorBuffer == null || palette.isCircular != (count == 7)
                || palette.ColorBlocks < count || palette.ColorBuffer.Length < count) return Array.Empty<Color>();
            return palette.ColorBuffer.Take(count).Select(c => Color.FromArgb(c.R, c.G, c.B)).ToArray();
        }
        catch (Exception ex)
        {
            log($"日常缓存无法解析 · {ex.GetType().Name}");
            return Array.Empty<Color>();
        }
    }

    internal static string UpdateJson(string json, WelcomeVariable.Change change, Color[] colors, bool circular)
    {
        var settings = Parse(json);
        if (settings.Mode != 2 || !change.Enabled) throw new InvalidDataException("欢迎模式缓存配置不匹配。");
        settings.Effect = change.Effect;
        settings.Light = change.Light;
        settings.Speed = change.Speed;
        settings.Direction = change.Direction;
        if (change.Effect == 1 && (change.SourceFirmware is null or 0x12))
            settings.Effect = 3;
        settings.Color = new Palette
        {
            ColorBlocks = colors.Length,
            isCircular = circular,
            ColorBuffer = colors.Select((color, index) => new Rgb { ID = index, R = color.R, G = color.G, B = color.B }).ToArray()
        };
        using var stream = new MemoryStream();
        new DataContractJsonSerializer(typeof(Settings)).WriteObject(stream, settings);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    internal string Save(WelcomeVariable.Change change, Color[] colors, bool circular, string backupPath, Action<string> log)
    {
        string updated = UpdateJson(original, change, colors, circular);
        string backup = Path.ChangeExtension(backupPath, ".json");
        if (original == updated)
        {
            Replace(original, updated);
            log($"欢迎模式缓存复核一致 · {Label}");
            return original;
        }
        using (var file = new FileStream(backup, FileMode.CreateNew, FileAccess.Write))
        {
            byte[] bytes = Encoding.UTF8.GetBytes(original);
            file.Write(bytes, 0, bytes.Length);
            file.Flush(true);
        }
        if (File.ReadAllText(backup) != original) throw new IOException("欢迎模式缓存备份校验失败。");
        log($"欢迎模式缓存备份 · {Path.GetFileName(backup)}");
        Replace(original, updated);
        log($"欢迎模式缓存已备份并回读 · {Label} · {Describe(updated)}");
        return updated;
    }

    internal void Restore(string updated, Action<string> log)
    {
        if (updated == original) return;
        Replace(updated, original);
        log("已恢复写入前的欢迎模式缓存。");
    }

    private void Replace(string expected, string value)
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
        using var root = machine.OpenSubKey(Root);
        using var key = machine.OpenSubKey(KeyPath, writable: expected != value);
        if (root?.GetValue("ProjectID") is not int id || id != project || key == null
            || key.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string != expected
            || key.GetValueKind(ValueName) != RegistryValueKind.String)
            throw new InvalidOperationException("键盘缓存已发生变化，请重新读取。");
        if (expected == value) return;
        key.SetValue(ValueName, value, RegistryValueKind.String);
        if (key.GetValue(ValueName) as string != value) throw new IOException("键盘缓存回读不一致。");
    }

    internal static void LogEffects(Action<string> log)
    {
        bool found = false;
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var settings = machine.OpenSubKey(Root);
                using var root = settings?.OpenSubKey("RGBKeyboard");
                if (root == null) continue;
                if (settings?.GetValue("ProjectID") is not int id || id < 1 || id > 255)
                {
                    log($"键盘缓存 {view} · 当前项目号未知，跳过预置记录");
                    continue;
                }
                log($"键盘缓存 {view} · 当前项目号 {id}");
                foreach (string type in root.GetSubKeyNames())
                {
                    if (!type.StartsWith("MEZone_", StringComparison.OrdinalIgnoreCase)
                        || type.IndexOf("bar", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    using var key = root.OpenSubKey(type);
                    if (key == null) continue;
                    foreach (string name in key.GetValueNames())
                    {
                        if (!name.Equals($"{id}_LastWelcomeEffect", StringComparison.OrdinalIgnoreCase)
                            && !name.Equals($"{id}_LastEffect", StringComparison.OrdinalIgnoreCase)) continue;
                        found = true;
                        string label = $"键盘缓存 {view} {type} {name}";
                        try
                        {
                            var json = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                            if (json == null || json.Length == 0 || json.Length > 131072) throw new InvalidDataException();
                            log($"{label} · {Describe(json)}");
                        }
                        catch (Exception ex) { log($"{label} · 解析失败 {ex.GetType().Name}"); }
                    }
                }
            }
            catch (Exception ex) { log($"键盘缓存 {view} 读取失败 · {ex.GetType().Name}"); }
        }
        if (!found) log("未找到当前项目号对应的单键 RGB 灯效缓存");
    }
}
