namespace MROToolkit.Desktop.Services;

internal static class Pl4UnitAutoApply
{
    internal static void Record(bool doubleUnit) => WpfBackend.RecordPl4UnitChoice(doubleUnit);
    internal static bool ApplyIfNeeded(string trigger) => WpfBackend.ApplyRememberedPl4Unit(trigger);
}
