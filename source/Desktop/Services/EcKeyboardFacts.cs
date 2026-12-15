using MROToolkit.Hardware;

namespace MROToolkit.Desktop.Services;

internal static class EcKeyboardFacts
{
    /// <summary>EC 模式（无 GCU）是否接管键盘灯。</summary>
    internal static bool Active => GcuEcKeyboard.Active;

    /// <summary>EC 模式键盘灯是否为 HID 单键。</summary>
    internal static bool Hid => GcuEcKeyboard.IsHid;

    /// <summary>EC 模式键盘灯是否为白光单色键盘。</summary>
    internal static bool White => GcuEcKeyboard.IsEcWhite;

    /// <summary>EC 模式键盘灯是否为单分区 RGB。</summary>
    internal static bool SingleZone => GcuEcKeyboard.IsEcSingleZone;

    /// <summary>EC 模式是否存在可控制的键盘灯通道。</summary>
    internal static bool Controllable => GcuEcKeyboard.HasControllableKeyboard;

    /// <summary>EC 模式键盘灯种类（日志/状态行展示用）。</summary>
    internal static string Kind => GcuEcKeyboard.Kind.ToString();
}
