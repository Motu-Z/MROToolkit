using System;
using System.Runtime.InteropServices;
using MROToolkit;
using MROToolkit.Hardware;

namespace MROToolkit.Desktop.Services;

// Called on the window dispatcher. Preserve other process throttling policies.
internal static class BackgroundEfficiency
{
    private const string Setting = "background_efficiency";
    private const int ProcessPowerThrottling = 4;
    private const uint ExecutionSpeed = 1;
    private static readonly IntPtr CurrentProcess = new(-1);
    private static readonly uint StateSize = (uint)Marshal.SizeOf<PowerState>();
    private static bool _available = Probe();
    private const uint IdlePriorityClass = 0x40;
    private static uint _restorePriority;
    private static bool _active;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetPriorityClass(IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetPriorityClass(IntPtr process, uint priority);
    private static PowerState _original;
    private static long _retryAt;

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerState
    {
        internal uint Version;
        internal uint ControlMask;
        internal uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessInformation(IntPtr process, int kind, ref PowerState state, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr process, int kind, ref PowerState state, uint size);

    private static bool Probe()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return false;
        try
        {
            var state = new PowerState { Version = 1 };
            return GetProcessInformation(CurrentProcess, ProcessPowerThrottling, ref state, StateSize)
                && state.Version == 1 && GetPriorityClass(CurrentProcess) != 0;
        }
        catch (EntryPointNotFoundException) { return false; }
    }

    internal static bool Available => _available;
    internal static bool Enabled => Available && AppConfig.Get(Setting, 1) != 0;

    internal static void SetEnabled(bool enabled)
    {
        if (!Available) return;
        AppConfig.Set(Setting, enabled ? 1 : 0);
        AppConfig.Flush();
        Update(true);
    }

    internal static void Update(bool visible)
    {
        if (!Available) return;
        bool requested = !visible && Enabled && WpfBackend.Hw?.SoftwareFanActive != true
            && !XingyaoFanCurve.SoftwareFanActive && !WujieFanEcController.SoftwareFanActive
            && WpfBackend.rgb?.SoftwareLightingActive != true;
        if (requested == _active && (requested || _restorePriority == 0)) return;
        if (Environment.TickCount64 < _retryAt) return;
        if (!requested && _restorePriority != 0)
        {
            uint current = GetPriorityClass(CurrentProcess);
            if (current == 0 || (current == IdlePriorityClass && !SetPriorityClass(CurrentProcess, _restorePriority)))
            {
                Logger.WriteLine("[EcoQoS] Priority restore failed: " + Marshal.GetLastWin32Error());
                _retryAt = Environment.TickCount64 + 5000;
            }
            else _restorePriority = 0;
            if (!_active) return;
        }
        var state = new PowerState { Version = 1 };
        if (!GetProcessInformation(CurrentProcess, ProcessPowerThrottling, ref state, StateSize))
        {
            Failed();
            return;
        }
        if (requested) _original = state;
        state.ControlMask = (state.ControlMask & ~ExecutionSpeed) | (requested ? ExecutionSpeed : _original.ControlMask & ExecutionSpeed);
        state.StateMask = (state.StateMask & ~ExecutionSpeed) | (requested ? ExecutionSpeed : _original.StateMask & ExecutionSpeed);
        if (!SetProcessInformation(CurrentProcess, ProcessPowerThrottling, ref state, StateSize))
        {
            Failed();
            return;
        }
        _active = requested;
        if (requested)
        {
            uint priority = GetPriorityClass(CurrentProcess);
            if (priority == IdlePriorityClass) return;
            if (priority != 0 && SetPriorityClass(CurrentProcess, IdlePriorityClass))
                _restorePriority = priority;
            else
                Logger.WriteLine("[EcoQoS] Priority change failed: " + Marshal.GetLastWin32Error());
        }
    }

    private static void Failed()
    {
        int error = Marshal.GetLastWin32Error();
        Logger.WriteLine("[EcoQoS] Win32 error " + error);
        if (!_active) _available = false;
        else _retryAt = Environment.TickCount64 + 5000;
    }
}
