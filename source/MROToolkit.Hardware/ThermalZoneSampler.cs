using System;
using System.Runtime.InteropServices;

namespace MROToolkit.Hardware;

internal sealed class ThermalZoneSampler : IDisposable
{
    private const string CounterPath = @"\Thermal Zone Information(*)\Temperature";
    private const uint FormatDouble = 0x00000200;
    private const uint MoreData = 0x800007D2;
    private const uint ValidData = 0;
    private const uint NewData = 1;
    private static readonly int CounterItemSize = Marshal.SizeOf<CounterItem>();

    private IntPtr _query;
    private IntPtr _counter;
    private IntPtr _buffer;
    private uint _bufferSize;
    private long _retryAt;

    internal int Sample()
    {
        if (_query == IntPtr.Zero && !TryOpen())
            return 0;

        if (PdhCollectQueryData(_query) != 0)
            return 0;

        uint size = _bufferSize;
        uint result = PdhGetFormattedCounterArrayW(_counter, FormatDouble, ref size, out uint count, _buffer);
        if (result == MoreData)
        {
            size = 0;
            if (PdhGetFormattedCounterArrayW(_counter, FormatDouble, ref size, out _, IntPtr.Zero) != MoreData || size == 0)
                return 0;

            _buffer = Marshal.ReAllocHGlobal(_buffer, (IntPtr)checked((int)size));
            _bufferSize = size;
            result = PdhGetFormattedCounterArrayW(_counter, FormatDouble, ref size, out count, _buffer);
        }

        if (result != 0 || count > size / CounterItemSize)
            return 0;

        int highest = 0;
        for (int i = 0; i < count; i++)
        {
            CounterItem item = Marshal.PtrToStructure<CounterItem>(IntPtr.Add(_buffer, i * CounterItemSize));
            if (item.Value.Status is not (ValidData or NewData))
                continue;

            double celsius = Math.Round(item.Value.Kelvin - 273.15);
            if (celsius > highest && celsius < 120)
                highest = (int)celsius;
        }
        return highest;
    }

    private bool TryOpen()
    {
        long now = Environment.TickCount64;
        if (now < _retryAt)
            return false;

        if (PdhOpenQueryW(null, UIntPtr.Zero, out IntPtr query) != 0)
        {
            _retryAt = now + 30000;
            return false;
        }

        if (PdhAddEnglishCounterW(query, CounterPath, UIntPtr.Zero, out _counter) != 0)
        {
            PdhCloseQuery(query);
            _retryAt = now + 30000;
            return false;
        }

        _query = query;
        return true;
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero)
        {
            PdhCloseQuery(_query);
            _query = IntPtr.Zero;
        }
        Marshal.FreeHGlobal(_buffer);
        _buffer = IntPtr.Zero;
        _bufferSize = 0;
        _retryAt = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterValue
    {
        public uint Status;
        public double Kelvin;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem
    {
        public IntPtr Name;
        public CounterValue Value;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhOpenQueryW(string? dataSource, UIntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, UIntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCloseQuery(IntPtr query);
}
