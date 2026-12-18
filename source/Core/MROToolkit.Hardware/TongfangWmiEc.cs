using System;
using System.Management;

namespace MROToolkit.Hardware;

/// <summary>同方 10–20 系 WMI EC mailbox 回退通道。</summary>
internal static class TongfangWmiEc
{
    private const string ClassName = "AcpiTest_MULong";
    private const ulong ReadFlag = 0x0100UL << 32;
    private const ulong InstancePrefix = 0x10000000000UL;
    private static readonly object Gate = new();
    private static ManagementObject? _instance;
    private static long _expires;

    internal static bool IsAvailable => TryGetInstance(out _);

    internal static bool TryReadByte(ushort address, out byte value)
    {
        value = 0;
        if (!TryInvoke(ReadFlag | address, out ulong returned))
            return false;
        value = (byte)returned;
        return true;
    }

    internal static bool TryWriteByte(ushort address, byte value)
    {
        return TryInvoke(((ulong)value << 16) | address, out _);
    }

    private static bool TryInvoke(ulong data, out ulong returned)
    {
        returned = 0;
        try
        {
            if (!TryGetInstance(out ManagementObject? instance) || instance == null)
                return false;
            using ManagementBaseObject input = instance.GetMethodParameters("GetSetULong");
            input["Data"] = data;
            using ManagementBaseObject? output = instance.InvokeMethod("GetSetULong", input, null);
            if (output?["Return"] == null)
                return false;
            returned = Convert.ToUInt64(output["Return"]);
            return true;
        }
        catch (Exception ex)
        {
            Logger.WriteLineIfChanged("tongfang-wmi-ec", "10–20 系 WMI EC 调用失败：" + ex.GetType().Name);
            return false;
        }
    }

    private static bool TryGetInstance(out ManagementObject? instance)
    {
        lock (Gate)
        {
            if (_instance != null && Environment.TickCount64 < _expires)
            {
                instance = _instance;
                return true;
            }
            try
            {
                using ManagementObjectSearcher searcher = new ManagementObjectSearcher("root\\WMI", "SELECT * FROM " + ClassName);
                using ManagementObjectCollection results = searcher.Get();
                ManagementObject? selected = null;
                foreach (ManagementObject candidate in results)
                {
                    string name = candidate["InstanceName"]?.ToString() ?? "";
                    if (selected == null || name.Equals(@"ACPI\PNP0C14\1_1", StringComparison.OrdinalIgnoreCase))
                    {
                        selected?.Dispose();
                        selected = candidate;
                        if (name.Equals(@"ACPI\PNP0C14\1_1", StringComparison.OrdinalIgnoreCase))
                            break;
                    }
                    else
                    {
                        candidate.Dispose();
                    }
                }
                _instance = selected;
                _expires = Environment.TickCount64 + 5000;
                instance = selected;
                return selected != null;
            }
            catch
            {
                _instance = null;
                _expires = Environment.TickCount64 + 5000;
                instance = null;
                return false;
            }
        }
    }
}
