using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using MROToolkit.Hardware.Architecture;
using MROToolkit.Helpers;

namespace MROToolkit.Hardware;

internal static class TongfangEcConfig
{
    internal const string EnabledKey = "ec_config_enabled";
    internal const int BaseAddress = 0xD00;
    internal const int DataLength = 0x90;
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    internal static bool Supported => AppConfig.Is(EnabledKey) && BackendRouter.CurrentIdentity.TongfangFamily;
    private static string Board => BackendRouter.CurrentIdentity.Board;
    private static string Project => BackendRouter.CurrentIdentity.ProjectId;

    internal static IReadOnlyList<EcConfigField> Fields => AllFields.Where(item =>
        item.Address != EcPl4Unit.Register || EcPl4Unit.EcEditorSupported).ToArray();

    private static readonly IReadOnlyList<EcConfigField> AllFields = new EcConfigField[]
    {
        new("RomId", "Identity", 0x770, "rom", 14),
        new("ModelId", "Identity", 0xD41, "byte", Options: Options("IDR", "IDX", "IDV", "IDO", "IDP", "IDS", "IDY", "IDW", "IDM", "IDE", "IDN")),
        new("BoardType", "Identity", 0xD43, "byte", Options: new Dictionary<int, string> { [1] = "NOTEBOOK_STANDARD", [2] = "NOTEBOOK_COMMERCIAL", [33] = "Table33", [34] = "Table34", [35] = "Table35", [36] = "Table36" }),
        new("RgbKeyboard", "Lighting", 0xD00, "bit", Bit: 0),
        new("WhiteKeyboard", "Lighting", 0xD00, "bit", Bit: 1),
        new("FourZoneKeyboard", "Lighting", 0xD00, "bit", Bit: 4),
        new("KeyboardRed", "Lighting", 0xD01, "byte"),
        new("KeyboardGreen", "Lighting", 0xD02, "byte"),
        new("KeyboardBlue", "Lighting", 0xD03, "byte"),
        new("Lightbar", "Lighting", 0xD00, "bit", Bit: 3),
        new("LightbarMode", "Lighting", 0xD20, "byte", Options: new Dictionary<int, string> { [0] = "Off", [1] = "Welcome", [2] = "White", [3] = "Red", [254] = "Custom", [255] = "Unset" }),
        new("Adapter", "Power", 0xD42, "byte", Options: Options("330W", "230W", "180W", "150W", "120W", "90W", "65W", "40W", "280W", "210W", "250W", "420W")),
        new("Turbo", "Power", 0xD44, "byte", Options: Options("Off", "On")),
        new("DoublePl4", "Power", EcPl4Unit.Register, "bit", Bit: 7),
        new("Overclock", "Power", 0xD48, "byte", Options: new Dictionary<int, string> { [0] = "SW OC", [1] = "HW OC (1)", [2] = "HW OC (2)", [3] = "HW OC (3)", [255] = "Unsupported" }),
        new("Dds", "Display", 0xD45, "bit", Bit: 0),
        new("Calibration", "Display", 0xD45, "bit", Bit: 1),
        new("NvidiaDriver", "Gpu", 0xD45, "bit", Bit: 3, Options: Options("Game Ready", "Studio")),
        new("CoreOffset", "Gpu", 0xD4B, "byte"),
        new("MemoryOffset", "Gpu", 0xD4C, "signed", 2),
        new("DynamicBoost", "Gpu", 0xD49, "byte"),
        new("LiquidCooling", "Cooling", 0xD45, "bit", Bit: 4),
        new("Audio", "Audio", 0xD47, "byte", Options: Options("THX", "Sound Blaster", "Nahimic")),
        new("Speakers", "Audio", 0xD46, "byte", Options: Options("2412", "1340", "1133", "3209")),
        new("SoundEffect", "Audio", 0xD50, "hex", 16),
        new("ChinaMode", "Region", 0xD00, "bit", Bit: 2),
        new("D4Ec", "Other", 0xD45, "bit", Bit: 2),
        new("QKey", "Other", 0xD4A, "byte")
    };

    private static Dictionary<int, string> Options(params string[] names) =>
        names.Select((name, index) => (name, index)).ToDictionary(item => item.index, item => item.name);

    internal static EcConfigResult Read()
    {
        lock (Gate)
        {
            if (!Supported || Program.UiAuditMode) return new(false, "Unsupported");
            return ReadCore();
        }
    }

    internal static EcConfigResult ReadForEntry()
    {
        lock (Gate)
        {
            if (!Supported || Program.UiAuditMode) return new(false, "Unsupported");
            EcConfigResult read = ReadCore();
            if (!read.Success) return read;
            EcConfigSnapshot snapshot = read.Snapshot!;
            string identity = JsonSerializer.Serialize(new { snapshot.Board, snapshot.Project, RomId = Convert.ToHexString(snapshot.RomId) });
            string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
            string path = Path.Combine(SettingsBackup.RoamingDirectory, "EcConfigBackups", "initial-" + key + ".json");
            try
            {
                if (File.Exists(path))
                {
                    EcConfigSnapshot? existing = JsonSerializer.Deserialize<EcConfigSnapshot>(File.ReadAllText(path));
                    if (existing == null || !Valid(existing) || existing.Board != snapshot.Board
                        || existing.Project != snapshot.Project || !existing.RomId.SequenceEqual(snapshot.RomId))
                        return new(false, "InitialBackupInvalid", BackupPath: path);
                    return new(true, "InitialBackupExists", snapshot, path);
                }
                SaveBackup(snapshot, path);
                return new(true, "InitialBackupCreated", snapshot, path);
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[ec-config] Initial backup: " + ex.Message);
                return new(false, "BackupFailed", BackupPath: path);
            }
        }
    }

    internal static EcConfigResult CreateBackup()
    {
        lock (Gate)
        {
            if (!Supported || Program.UiAuditMode) return new(false, "Unsupported");
            EcConfigResult read = ReadCore();
            if (!read.Success) return read;
            string path = Path.Combine(SettingsBackup.RoamingDirectory, "EcConfigBackups",
                "manual-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)
                + "-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                SaveBackup(read.Snapshot!, path);
                return new(true, "BackupCreated", read.Snapshot, path);
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[ec-config] Manual backup: " + ex.Message);
                return new(false, "BackupFailed", BackupPath: path);
            }
        }
    }

    private static void SaveBackup(EcConfigSnapshot snapshot, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, snapshot, JsonOptions);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static EcConfigResult ReadCore()
    {
        byte[] data = new byte[DataLength];
        byte[] rom = new byte[14];
        for (int i = 0; i < data.Length; i++)
        {
            if (!AcpiDriverEc.TryReadByte(BaseAddress + i, out data[i]))
                return new(false, "ReadFailed", Address: BaseAddress + i);
            Thread.Sleep(2);
        }
        for (int i = 0; i < rom.Length; i++)
        {
            if (!AcpiDriverEc.TryReadByte(0x770 + i, out rom[i]))
                return new(false, "ReadFailed", Address: 0x770 + i);
            Thread.Sleep(2);
        }
        if (data.All(value => value == 0xFF) || data.All(value => value == 0))
            return new(false, "EmptyLayout");
        byte? pl4 = null;
        if (EcPl4Unit.EcEditorSupported)
        {
            if (!EcPl4Unit.TryRead(out _, out byte raw)) return new(false, "ReadFailed", Address: EcPl4Unit.Register);
            pl4 = raw;
        }
        return new(true, "ReadOk", new(1, Board, Project, data, rom, pl4));
    }

    internal static string ValueOf(EcConfigField field, EcConfigSnapshot snapshot)
    {
        if (field.Kind == "rom") return Convert.ToHexString(snapshot.RomId);
        if (field.Key == "DoublePl4") return snapshot.Pl4Raw.HasValue
            ? ((snapshot.Pl4Raw.Value >> 7) & 1).ToString(CultureInfo.InvariantCulture) : "";
        int offset = field.Address - BaseAddress;
        return field.Kind switch
        {
            "bit" => ((snapshot.Data[offset] >> field.Bit) & 1).ToString(CultureInfo.InvariantCulture),
            "signed" => (((snapshot.Data[offset + 1] & 0x80) == 0 ? 1 : -1)
                * ((snapshot.Data[offset + 1] & 0x7F) * 256 + snapshot.Data[offset])).ToString(CultureInfo.InvariantCulture),
            "hex" => Convert.ToHexString(snapshot.Data.AsSpan(offset, field.Length)),
            _ => snapshot.Data[offset].ToString(CultureInfo.InvariantCulture)
        };
    }

    private sealed record PlannedByte(int Address, byte Mask, byte Expected, byte Desired);

    private static List<PlannedByte> Plan(EcConfigSnapshot snapshot, IReadOnlyList<EcConfigChange> changes)
    {
        Dictionary<int, PlannedByte> plan = new();
        HashSet<string> keys = new(StringComparer.Ordinal);
        foreach (EcConfigChange change in changes)
        {
            EcConfigField field = Fields.FirstOrDefault(item => item.Key == change.Key)
                ?? throw new FormatException();
            if (!keys.Add(change.Key) || field.Kind == "rom") throw new FormatException();
            byte[] bytes;
            byte mask = 0xFF;
            if (field.Kind == "hex")
            {
                bytes = Convert.FromHexString(change.Value.Replace(" ", ""));
                if (bytes.Length != field.Length) throw new FormatException();
            }
            else
            {
                if (!int.TryParse(change.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)) throw new FormatException();
                if (field.Kind == "signed")
                {
                    if (value is < -32767 or > 32767) throw new FormatException();
                    int magnitude = Math.Abs(value);
                    bytes = new[] { (byte)(magnitude & 0xFF), (byte)((magnitude >> 8) | (value < 0 ? 0x80 : 0)) };
                }
                else if (field.Kind == "bit")
                {
                    if (value is < 0 or > 1) throw new FormatException();
                    mask = (byte)(1 << field.Bit);
                    bytes = new[] { (byte)(value << field.Bit) };
                }
                else
                {
                    if (value is < 0 or > 255) throw new FormatException();
                    bytes = new[] { (byte)value };
                }
            }
            for (int i = 0; i < bytes.Length; i++)
            {
                int address = field.Address + i;
                byte before = SnapshotByte(snapshot, address);
                PlannedByte previous = plan.GetValueOrDefault(address) ?? new(address, 0, before, before);
                plan[address] = previous with
                {
                    Mask = (byte)(previous.Mask | mask),
                    Desired = (byte)((previous.Desired & ~mask) | (bytes[i] & mask))
                };
            }
        }
        return plan.Values.Where(item => ((item.Expected ^ item.Desired) & item.Mask) != 0)
            .OrderBy(item => item.Address).ToList();
    }

    internal static EcConfigResult Apply(EcConfigSnapshot snapshot, IReadOnlyList<EcConfigChange> changes)
    {
        lock (Gate)
        {
            if (!Supported || Program.UiAuditMode) return new(false, "Unsupported");
            if (OfficialConsoleIsolation.EcReadOnly) return new(false, "ReadOnly");
            if (!Valid(snapshot) || snapshot.Board != Board || snapshot.Project != Project)
                return new(false, "WrongMachine");
            List<PlannedByte> plan;
            try { plan = Plan(snapshot, changes); }
            catch (FormatException) { return new(false, "InvalidValue"); }
            if (plan.Count == 0) return new(true, "NoChanges", snapshot);
            EcConfigResult read = ReadCore();
            if (!read.Success) return read;
            EcConfigSnapshot live = read.Snapshot!;
            if (!live.RomId.SequenceEqual(snapshot.RomId)) return new(false, "WrongMachine");
            foreach (PlannedByte item in plan)
            {
                if (((SnapshotByte(live, item.Address) ^ item.Expected) & item.Mask) != 0)
                    return new(false, "Conflict", Address: item.Address);
            }
            string backupPath;
            try
            {
                string directory = Path.Combine(SettingsBackup.RoamingDirectory, "EcConfigBackups");
                backupPath = Path.Combine(directory, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)
                    + "-" + Guid.NewGuid().ToString("N") + ".json");
                SaveBackup(live, backupPath);
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[ec-config] Backup: " + ex.Message);
                return new(false, "BackupFailed");
            }
            List<PlannedByte> attempted = new();
            try
            {
                foreach (PlannedByte item in plan)
                {
                    if (!Supported || Board != snapshot.Board || Project != snapshot.Project || OfficialConsoleIsolation.EcReadOnly
                        || !AcpiDriverEc.TryReadByte(item.Address, out byte before)
                        || ((before ^ item.Expected) & item.Mask) != 0)
                        return Failed(attempted, backupPath, item.Address, "Conflict");
                    byte next = (byte)((before & ~item.Mask) | (item.Desired & item.Mask));
                    attempted.Add(item with { Expected = before, Desired = next });
                    bool written = AcpiDriverEc.TryWriteByte(item.Address, next);
                    Thread.Sleep(5);
                    if (!written || !AcpiDriverEc.TryReadByte(item.Address, out byte actual)
                        || ((actual ^ next) & item.Mask) != 0)
                        return Failed(attempted, backupPath, item.Address, "WriteFailed");
                }
                EcConfigResult after = ReadCore();
                if (!after.Success) return Failed(attempted, backupPath, after.Address, "VerifyFailed");
                foreach (PlannedByte item in plan)
                {
                    if (((SnapshotByte(after.Snapshot!, item.Address) ^ item.Desired) & item.Mask) != 0)
                        return Failed(attempted, backupPath, item.Address, "VerifyFailed");
                }
                Logger.WriteLine($"[ec-config] Applied {plan.Count} bytes. Backup={backupPath}");
                if (plan.Any(item => item.Address == EcPl4Unit.Register))
                    EcPl4Unit.RecordChoice((after.Snapshot!.Pl4Raw!.Value & EcPl4Unit.Bit7) != 0);
                return new(true, "Applied", after.Snapshot, backupPath);
            }
            catch (Exception ex)
            {
                Logger.WriteLine("[ec-config] Apply: " + ex.Message);
                return Failed(attempted, backupPath, attempted.LastOrDefault()?.Address, "WriteFailed");
            }
        }
    }

    private static EcConfigResult Failed(List<PlannedByte> attempted, string backup, int? address, string code)
    {
        bool restored = true;
        foreach (PlannedByte item in attempted.AsEnumerable().Reverse())
        {
            try
            {
                if (!Supported || OfficialConsoleIsolation.EcReadOnly
                    || !AcpiDriverEc.TryReadByte(item.Address, out byte current))
                {
                    restored = false;
                    continue;
                }
                if (((current ^ item.Expected) & item.Mask) == 0) continue;
                if (((current ^ item.Desired) & item.Mask) != 0)
                {
                    restored = false;
                    continue;
                }
                byte original = (byte)((current & ~item.Mask) | (item.Expected & item.Mask));
                bool written = AcpiDriverEc.TryWriteByte(item.Address, original);
                Thread.Sleep(5);
                restored &= written && AcpiDriverEc.TryReadByte(item.Address, out byte actual)
                    && ((actual ^ original) & item.Mask) == 0;
            }
            catch (Exception ex)
            {
                restored = false;
                Logger.WriteLine("[ec-config] Restore: " + ex.Message);
            }
        }
        Logger.WriteLine($"[ec-config] {code} address={address:X}. Restored={restored}. Backup={backup}");
        return new(false, restored ? code : "RestoreIncomplete", BackupPath: backup, Address: address);
    }

    private static bool Valid(EcConfigSnapshot snapshot) => snapshot.Version == 1
        && snapshot.Data is { Length: DataLength } && snapshot.RomId is { Length: 14 };

    private static byte SnapshotByte(EcConfigSnapshot snapshot, int address) => address == EcPl4Unit.Register
        ? snapshot.Pl4Raw ?? throw new FormatException() : snapshot.Data[address - BaseAddress];

    internal static string Export(EcConfigSnapshot snapshot) => JsonSerializer.Serialize(snapshot, JsonOptions);

    internal static IReadOnlyList<EcConfigChange> Import(string json, EcConfigSnapshot current)
    {
        EcConfigSnapshot backup = JsonSerializer.Deserialize<EcConfigSnapshot>(json) ?? throw new FormatException();
        if (!Valid(backup) || !Valid(current) || backup.Board != current.Board || backup.Project != current.Project
            || !backup.RomId.SequenceEqual(current.RomId)) throw new FormatException();
        return Fields.Where(field => field.Kind != "rom" && (field.Key != "DoublePl4" || backup.Pl4Raw.HasValue && current.Pl4Raw.HasValue))
            .Select(field => new EcConfigChange(field.Key, ValueOf(field, backup))).ToArray();
    }
}
