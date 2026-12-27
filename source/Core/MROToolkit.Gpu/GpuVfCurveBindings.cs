using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace MROToolkit.Gpu;

public sealed record GpuVfCurveSlot(
    string Name,
    IReadOnlyList<NvapiVfPoint> Points,
    bool FullRange,
    bool IsOffset,
    int CoreOffsetMhz,
    int MemoryOffsetMhz);

public static class GpuVfCurveBindings
{
    private const string SlotsKey = "gpu_vf_curve_slots";
    private const string SlotFullRangeKey = "gpu_vf_curve_slot_full_range";
    private const string SlotMetaKey = "gpu_vf_curve_slot_meta";
    private const string BindingsKey = "gpu_vf_curve_bindings";
    private static readonly object Gate = new();

    public static IReadOnlyList<string> SlotNames
    {
        get
        {
            lock (Gate)
            {
                HashSet<string> names = new(ReadSlotsLocked().Keys, StringComparer.OrdinalIgnoreCase);
                names.UnionWith(ReadMetasLocked().Keys);
                return names.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
            }
        }
    }

    /// <summary>保存曲线槽位（曲线激活时保存）：曲线点位 + 全范围标记 + 显存偏移。</summary>
    public static void SaveSlot(string slotName, IReadOnlyList<NvapiVfPoint> points, bool fullRange, int memoryMhz)
    {
        string name = slotName.Trim();
        if (name.Length == 0) return;
        lock (Gate)
        {
            Dictionary<string, List<NvapiVfPoint>> slots = ReadSlotsLocked();
            Dictionary<string, bool> ranges = ReadRangesLocked();
            Dictionary<string, int[]> metas = ReadMetasLocked();
            RemoveIgnoreCase(slots, name);
            RemoveIgnoreCase(ranges, name);
            RemoveIgnoreCase(metas, name);
            slots[name] = points.ToList();
            ranges[name] = fullRange;
            metas[name] = new[] { 0, 0, memoryMhz };
            WriteJson(SlotsKey, slots, slots.Count > 0);
            WriteJson(SlotFullRangeKey, ranges, ranges.Count > 0);
            WriteJson(SlotMetaKey, metas, metas.Count > 0);
            AppConfig.Flush();
        }
    }

    /// <summary>保存偏移槽位（核心偏移激活时保存）：核心偏移 + 显存偏移。</summary>
    public static void SaveOffsetSlot(string slotName, int coreMhz, int memoryMhz)
    {
        string name = slotName.Trim();
        if (name.Length == 0) return;
        lock (Gate)
        {
            Dictionary<string, List<NvapiVfPoint>> slots = ReadSlotsLocked();
            Dictionary<string, bool> ranges = ReadRangesLocked();
            Dictionary<string, int[]> metas = ReadMetasLocked();
            RemoveIgnoreCase(slots, name);
            RemoveIgnoreCase(ranges, name);
            RemoveIgnoreCase(metas, name);
            metas[name] = new[] { 1, coreMhz, memoryMhz };
            WriteJson(SlotsKey, slots, slots.Count > 0);
            WriteJson(SlotFullRangeKey, ranges, ranges.Count > 0);
            WriteJson(SlotMetaKey, metas, metas.Count > 0);
            AppConfig.Flush();
        }
    }

    public static void DeleteSlot(string slotName)
    {
        string name = slotName.Trim();
        if (name.Length == 0) return;
        lock (Gate)
        {
            Dictionary<string, List<NvapiVfPoint>> slots = ReadSlotsLocked();
            Dictionary<string, bool> ranges = ReadRangesLocked();
            Dictionary<string, int[]> metas = ReadMetasLocked();
            Dictionary<string, string> bindings = ReadBindingsLocked();
            RemoveIgnoreCase(slots, name);
            RemoveIgnoreCase(ranges, name);
            RemoveIgnoreCase(metas, name);
            foreach (string modeId in bindings
                .Where(pair => string.Equals(pair.Value, name, StringComparison.OrdinalIgnoreCase))
                .Select(pair => pair.Key)
                .ToArray())
            {
                bindings.Remove(modeId);
            }
            WriteJson(SlotsKey, slots, slots.Count > 0);
            WriteJson(SlotFullRangeKey, ranges, ranges.Count > 0);
            WriteJson(SlotMetaKey, metas, metas.Count > 0);
            WriteJson(BindingsKey, bindings, bindings.Count > 0);
            AppConfig.Flush();
        }
    }

    public static bool RenameSlot(string oldSlotName, string newSlotName)
    {
        string oldName = oldSlotName.Trim();
        string newName = newSlotName.Trim();
        if (oldName.Length == 0 || newName.Length == 0) return false;
        if (string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase)) return true;
        lock (Gate)
        {
            Dictionary<string, List<NvapiVfPoint>> slots = ReadSlotsLocked();
            Dictionary<string, bool> ranges = ReadRangesLocked();
            Dictionary<string, int[]> metas = ReadMetasLocked();
            Dictionary<string, string> bindings = ReadBindingsLocked();
            bool found = slots.ContainsKey(oldName) || metas.ContainsKey(oldName);
            if (!found || slots.ContainsKey(newName) || metas.ContainsKey(newName)) return false;

            if (slots.TryGetValue(oldName, out List<NvapiVfPoint>? points))
            {
                RemoveIgnoreCase(slots, oldName);
                slots[newName] = points;
            }
            if (ranges.TryGetValue(oldName, out bool fullRange))
            {
                RemoveIgnoreCase(ranges, oldName);
                ranges[newName] = fullRange;
            }
            if (metas.TryGetValue(oldName, out int[]? meta))
            {
                RemoveIgnoreCase(metas, oldName);
                metas[newName] = meta;
            }
            foreach (string modeId in bindings
                .Where(pair => string.Equals(pair.Value, oldName, StringComparison.OrdinalIgnoreCase))
                .Select(pair => pair.Key)
                .ToArray())
            {
                bindings[modeId] = newName;
            }
            WriteJson(SlotsKey, slots, slots.Count > 0);
            WriteJson(SlotFullRangeKey, ranges, ranges.Count > 0);
            WriteJson(SlotMetaKey, metas, metas.Count > 0);
            WriteJson(BindingsKey, bindings, bindings.Count > 0);
            AppConfig.Flush();
            return true;
        }
    }

    public static void Bind(string modeId, string slotName)
    {
        string mode = modeId.Trim();
        string slot = slotName.Trim();
        if (mode.Length == 0 || slot.Length == 0) return;
        lock (Gate)
        {
            Dictionary<string, string> bindings = ReadBindingsLocked();
            RemoveIgnoreCase(bindings, mode);
            bindings[mode] = slot;
            WriteJson(BindingsKey, bindings, bindings.Count > 0);
            AppConfig.Flush();
        }
    }

    public static void Unbind(string modeId)
    {
        lock (Gate)
        {
            Dictionary<string, string> bindings = ReadBindingsLocked();
            RemoveIgnoreCase(bindings, modeId);
            WriteJson(BindingsKey, bindings, bindings.Count > 0);
            AppConfig.Flush();
        }
    }

    public static bool TryGetBoundSlotName(string modeId, out string slotName)
    {
        lock (Gate)
        {
            if (ReadBindingsLocked().TryGetValue(modeId, out string? name) && !string.IsNullOrWhiteSpace(name))
            {
                slotName = name;
                return true;
            }
            slotName = string.Empty;
            return false;
        }
    }

    public static bool TryGetSlot(string slotName, out GpuVfCurveSlot slot)
    {
        lock (Gate)
        {
            return TryGetSlotLocked(slotName, ReadSlotsLocked(), ReadRangesLocked(), ReadMetasLocked(), out slot);
        }
    }

    public static bool TryGetBoundSlot(string modeId, out GpuVfCurveSlot slot)
    {
        lock (Gate)
        {
            Dictionary<string, string> bindings = ReadBindingsLocked();
            if (!bindings.TryGetValue(modeId, out string? slotName)
                || string.IsNullOrWhiteSpace(slotName))
            {
                slot = null!;
                return false;
            }
            return TryGetSlotLocked(slotName, ReadSlotsLocked(), ReadRangesLocked(), ReadMetasLocked(), out slot);
        }
    }

    private static bool TryGetSlotLocked(
        string slotName,
        Dictionary<string, List<NvapiVfPoint>> slots,
        Dictionary<string, bool> ranges,
        Dictionary<string, int[]> metas,
        out GpuVfCurveSlot slot)
    {
        metas.TryGetValue(slotName, out int[]? meta);
        if (meta is { Length: >= 3 } && meta[0] != 0)
        {
            slot = new GpuVfCurveSlot(slotName, Array.Empty<NvapiVfPoint>(), false, true, meta[1], meta[2]);
            return true;
        }
        if (!slots.TryGetValue(slotName, out List<NvapiVfPoint>? points) || points.Count == 0)
        {
            slot = null!;
            return false;
        }
        bool fullRange = ranges.TryGetValue(slotName, out bool recorded) && recorded;
        int memoryMhz = (meta is { Length: >= 3 }) ? meta[2] : 0;
        slot = new GpuVfCurveSlot(slotName, points.ToArray(), fullRange, false, 0, memoryMhz);
        return true;
    }

    private static Dictionary<string, int[]> ReadMetasLocked()
    {
        Dictionary<string, int[]> result = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            string? text = AppConfig.GetString(SlotMetaKey);
            if (string.IsNullOrWhiteSpace(text)) return result;
            Dictionary<string, int[]>? stored = JsonSerializer.Deserialize<Dictionary<string, int[]>>(text);
            if (stored == null) return result;
            foreach (KeyValuePair<string, int[]> pair in stored)
            {
                if (!string.IsNullOrWhiteSpace(pair.Key) && pair.Value is { Length: >= 3 })
                    result[pair.Key.Trim()] = pair.Value;
            }
        }
        catch { }
        return result;
    }

    private static Dictionary<string, List<NvapiVfPoint>> ReadSlotsLocked()
    {
        Dictionary<string, List<NvapiVfPoint>> result = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            string? text = AppConfig.GetString(SlotsKey);
            if (string.IsNullOrWhiteSpace(text)) return result;
            Dictionary<string, List<NvapiVfPoint>>? stored =
                JsonSerializer.Deserialize<Dictionary<string, List<NvapiVfPoint>>>(text);
            if (stored == null) return result;
            foreach (KeyValuePair<string, List<NvapiVfPoint>> pair in stored)
            {
                if (!string.IsNullOrWhiteSpace(pair.Key) && pair.Value != null)
                    result[pair.Key.Trim()] = pair.Value;
            }
        }
        catch { }
        return result;
    }

    private static Dictionary<string, bool> ReadRangesLocked()
    {
        Dictionary<string, bool> result = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            string? text = AppConfig.GetString(SlotFullRangeKey);
            if (string.IsNullOrWhiteSpace(text)) return result;
            Dictionary<string, bool>? stored = JsonSerializer.Deserialize<Dictionary<string, bool>>(text);
            if (stored == null) return result;
            foreach (KeyValuePair<string, bool> pair in stored)
            {
                if (!string.IsNullOrWhiteSpace(pair.Key)) result[pair.Key.Trim()] = pair.Value;
            }
        }
        catch { }
        return result;
    }

    private static Dictionary<string, string> ReadBindingsLocked()
    {
        Dictionary<string, string> result = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            string? text = AppConfig.GetString(BindingsKey);
            if (string.IsNullOrWhiteSpace(text)) return result;
            Dictionary<string, string>? stored = JsonSerializer.Deserialize<Dictionary<string, string>>(text);
            if (stored == null) return result;
            foreach (KeyValuePair<string, string> pair in stored)
            {
                if (!string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
                    result[pair.Key.Trim()] = pair.Value.Trim();
            }
        }
        catch { }
        return result;
    }

    private static void RemoveIgnoreCase<T>(Dictionary<string, T> values, string key)
    {
        string? existing = values.Keys.FirstOrDefault(
            candidate => string.Equals(candidate, key, StringComparison.OrdinalIgnoreCase));
        if (existing != null) values.Remove(existing);
    }

    private static void WriteJson<T>(string key, T value, bool present)
    {
        if (present) AppConfig.Set(key, JsonSerializer.Serialize(value));
        else AppConfig.Remove(key);
    }
}
