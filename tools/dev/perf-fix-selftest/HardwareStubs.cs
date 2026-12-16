namespace MROToolkit.Hardware
{
    internal static class WujieSmuGate
    {
        internal static bool IsXingyaoAmdApu() => false;
    }

    internal static class CustomModeRoute
    {
        internal static bool DeclaredSmu => false;
    }

    internal static class DeclarationRuntime
    {
        internal static bool FeatureBlocked(string feature, params string[] supportedChannels) => false;
    }
}

namespace MROToolkit
{
    internal static class AppConfig
    {
        internal static int Get(string name, int empty = -1) => empty;
    }
}

namespace MROToolkit.Mode
{
    internal static class ModeSystemSnapshot
    {
        internal static bool ApuGuardOwnsBoost() => false;
    }
}

internal static class Logger
{
    internal static void WriteLineIfChanged(string key, string message) { }
}
