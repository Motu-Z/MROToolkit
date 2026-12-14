using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using MROToolkit.Display;

namespace MROToolkit.Desktop.Services;

internal readonly record struct DisplayMode(int Width, int Height, int RefreshRate);
internal readonly record struct DisplayScaling(int? CustomPercent, int? PresetPercent, int[] Presets);

internal static class DisplayModeSettings
{
    private const int CurrentSettings = -1;
    private const int DmPelsWidth = 0x80000;
    private const int DmPelsHeight = 0x100000;
    private const int DmDisplayFrequency = 0x400000;
    private const string DesktopKey = @"Control Panel\Desktop";
    private const string CustomScaleFlag = "Win8DpiScaling";
    private const string CustomScalePixels = "LogPixels";
    private static readonly int[] WindowsScales = [100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500];

    internal static string? DeviceName => ScreenNative.FindLaptopScreen(log: false)
        ?? System.Windows.Forms.Screen.PrimaryScreen?.DeviceName;

    internal static DisplayMode? ReadCurrent(string? deviceName)
    {
        if (deviceName == null) return null;
        DisplayNative.DEVMODE mode = CurrentDevMode();
        if (DisplayNative.EnumDisplaySettingsEx(deviceName, CurrentSettings, ref mode) == 0)
        {
            return null;
        }
        return new DisplayMode(mode.dmPelsWidth, mode.dmPelsHeight, mode.dmDisplayFrequency);
    }

    internal static IReadOnlyList<DisplayMode> ReadAvailable(string? deviceName)
    {
        if (deviceName == null) return Array.Empty<DisplayMode>();
        DisplayNative.DEVMODE current = CurrentDevMode();
        if (DisplayNative.EnumDisplaySettingsEx(deviceName, CurrentSettings, ref current) == 0)
            return Array.Empty<DisplayMode>();

        HashSet<DisplayMode> modes = new();
        DisplayNative.DEVMODE mode = CurrentDevMode();
        for (int index = 0; index < 4096; index++)
        {
            if (DisplayNative.EnumDisplaySettingsEx(deviceName, index, ref mode) == 0) break;
            if (mode.dmBitsPerPel != current.dmBitsPerPel || mode.dmDisplayOrientation != current.dmDisplayOrientation
                || mode.dmPelsWidth <= 0 || mode.dmPelsHeight <= 0 || mode.dmDisplayFrequency <= 1)
                continue;
            modes.Add(new DisplayMode(mode.dmPelsWidth, mode.dmPelsHeight, mode.dmDisplayFrequency));
        }
        modes.Add(new DisplayMode(current.dmPelsWidth, current.dmPelsHeight, current.dmDisplayFrequency));
        return modes.OrderBy(mode => mode.Width).ThenBy(mode => mode.Height).ThenBy(mode => mode.RefreshRate).ToArray();
    }

    internal static bool TryApply(string deviceName, DisplayMode target, bool persist)
        => TryChange(deviceName, target, persist ? DisplayNative.DisplaySettingsFlags.CDS_UPDATEREGISTRY : 0);

    internal static bool TryTest(string deviceName, DisplayMode target)
        => TryChange(deviceName, target, DisplayNative.DisplaySettingsFlags.CDS_TEST);

    internal static DisplayScaling ReadScaling(string? deviceName)
    {
        using RegistryKey? desktop = Registry.CurrentUser.OpenSubKey(DesktopKey);
        int? custom = desktop?.GetValue(CustomScaleFlag) is 1 && desktop.GetValue(CustomScalePixels) is int pixels
            ? Math.Clamp((int)Math.Round(pixels * 100d / 96d), 100, 500)
            : null;
        if (!TryReadScaleRange(deviceName, out DpiScaleRange range))
            return new DisplayScaling(custom, null, []);

        int current = Math.Clamp(range.Current, range.Minimum, range.Maximum) - range.Minimum;
        return new DisplayScaling(custom, WindowsScales[current], WindowsScales[..(range.Maximum - range.Minimum + 1)]);
    }

    internal static bool TrySetPresetDpi(string deviceName, int percent)
    {
        int index = Array.IndexOf(WindowsScales, percent);
        if (!TryReadScaleRange(deviceName, out DpiScaleRange range)
            || index < 0 || index > range.Maximum - range.Minimum)
            return false;

        DpiScaleChange change = new()
        {
            Header = range.Header,
            RelativeScale = range.Minimum + index
        };
        change.Header.type = unchecked((DisplayNative.DISPLAYCONFIG_DEVICE_INFO_TYPE)(-4));
        change.Header.size = (uint)Marshal.SizeOf<DpiScaleChange>();
        return SetDisplayScale(ref change) == 0;
    }

    internal static bool TrySetCustomDpi(int percent)
    {
        if (percent is < 100 or > 500) return false;
        try
        {
            using RegistryKey desktop = Registry.CurrentUser.CreateSubKey(DesktopKey, writable: true);
            object? previousPixels = desktop.GetValue(CustomScalePixels);
            RegistryValueKind previousKind = previousPixels == null
                ? RegistryValueKind.DWord : desktop.GetValueKind(CustomScalePixels);
            desktop.SetValue(CustomScalePixels, (int)Math.Round(96d * percent / 100d), RegistryValueKind.DWord);
            try
            {
                desktop.SetValue(CustomScaleFlag, 1, RegistryValueKind.DWord);
            }
            catch
            {
                if (previousPixels == null) desktop.DeleteValue(CustomScalePixels, throwOnMissingValue: false);
                else desktop.SetValue(CustomScalePixels, previousPixels, previousKind);
                throw;
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static bool TryDisableCustomDpi()
    {
        try
        {
            using RegistryKey desktop = Registry.CurrentUser.CreateSubKey(DesktopKey, writable: true);
            desktop.SetValue(CustomScaleFlag, 0, RegistryValueKind.DWord);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryReadScaleRange(string? deviceName, out DpiScaleRange range)
    {
        range = default;
        if (deviceName == null) return false;
        const DisplayNative.QUERY_DEVICE_CONFIG_FLAGS flags = DisplayNative.QUERY_DEVICE_CONFIG_FLAGS.QDC_ONLY_ACTIVE_PATHS;
        // 拓扑在两次查询之间变化时重新读取缓冲区尺寸。
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (DisplayNative.GetDisplayConfigBufferSizes(flags, out uint pathCount, out uint modeCount) != 0)
                return false;
            var paths = new DisplayNative.DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DisplayNative.DISPLAYCONFIG_MODE_INFO[modeCount];
            int result = DisplayNative.QueryDisplayConfig(flags, ref pathCount, paths, ref modeCount, modes, 0);
            if (result == 122) continue;
            if (result != 0) return false;

            for (int index = 0; index < pathCount; index++)
            {
                var source = paths[index].sourceInfo;
                DisplayNative.DISPLAYCONFIG_SOURCE_DEVICE_NAME name = new();
                name.header.type = DisplayNative.DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
                name.header.size = (uint)Marshal.SizeOf<DisplayNative.DISPLAYCONFIG_SOURCE_DEVICE_NAME>();
                name.header.adapterId = source.adapterId;
                name.header.id = source.id;
                if (DisplayNative.DisplayConfigGetDeviceInfo(ref name) != 0
                    || !string.Equals(name.viewGdiDeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
                    continue;

                range.Header = name.header;
                range.Header.type = unchecked((DisplayNative.DISPLAYCONFIG_DEVICE_INFO_TYPE)(-3));
                range.Header.size = (uint)Marshal.SizeOf<DpiScaleRange>();
                return GetDisplayScale(ref range) == 0
                    && range.Minimum > -WindowsScales.Length && range.Minimum <= 0
                    && range.Maximum >= 0 && range.Maximum < WindowsScales.Length + range.Minimum;
            }
            return false;
        }
        return false;
    }

    private static bool TryChange(string deviceName, DisplayMode target, DisplayNative.DisplaySettingsFlags flags)
    {
        DisplayNative.DEVMODE mode = CurrentDevMode();
        if (DisplayNative.EnumDisplaySettingsEx(deviceName, CurrentSettings, ref mode) == 0) return false;
        mode.dmPelsWidth = target.Width;
        mode.dmPelsHeight = target.Height;
        mode.dmDisplayFrequency = target.RefreshRate;
        mode.dmFields = DmPelsWidth | DmPelsHeight | DmDisplayFrequency;
        int result = DisplayNative.ChangeDisplaySettingsEx(deviceName, ref mode, 0, flags, 0);
        return result == 0;
    }

    private static DisplayNative.DEVMODE CurrentDevMode() => ScreenNative.CreateDevmode();

    [StructLayout(LayoutKind.Sequential)]
    private struct DpiScaleRange
    {
        internal DisplayNative.DISPLAYCONFIG_DEVICE_INFO_HEADER Header;
        internal int Minimum;
        internal int Current;
        internal int Maximum;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DpiScaleChange
    {
        internal DisplayNative.DISPLAYCONFIG_DEVICE_INFO_HEADER Header;
        internal int RelativeScale;
    }

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo", ExactSpelling = true)]
    private static extern int GetDisplayScale(ref DpiScaleRange request);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigSetDeviceInfo", ExactSpelling = true)]
    private static extern int SetDisplayScale(ref DpiScaleChange request);
}
