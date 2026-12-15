using System;

namespace MROToolkit.Desktop.Services;

internal static class StartupPopupGate
{
    private static readonly Lazy<bool> _startupLaunch = new(() =>
    {
        foreach (string arg in Environment.GetCommandLineArgs())
        {
            if (string.Equals(arg, "startup", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    });

    internal static bool IsStartupLaunch => _startupLaunch.Value;

    internal static bool SuppressAutomaticPopup => IsStartupLaunch;
}
