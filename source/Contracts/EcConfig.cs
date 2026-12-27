using System.Collections.Generic;

namespace MROToolkit;

public sealed record EcConfigField(string Key, string Group, int Address, string Kind,
    int Length = 1, int Bit = -1, IReadOnlyDictionary<int, string>? Options = null);

public sealed record EcConfigSnapshot(int Version, string Board, string Project,
    byte[] Data, byte[] RomId, byte? Pl4Raw = null);

public sealed record EcConfigChange(string Key, string Value);

public sealed record EcConfigResult(bool Success, string Code,
    EcConfigSnapshot? Snapshot = null, string? BackupPath = null, int? Address = null);
