using System.Drawing;
using MROToolkit.Hardware.KeyboardWelcome;

namespace MROToolkit.Desktop.Services;

internal sealed record FirmwareWelcomeOption(string Name, bool HasSpeed, int DirectionCount, bool HasColor, bool HasColorModes);

internal sealed record FirmwareWelcomeValues(bool Enabled, int Effect, int Speed, int Light, int Direction, bool SevenColors);

internal sealed class FirmwareWelcomeEditor
{
    private readonly FirmwareWelcomeSettings _defaults = KeyboardWelcomeService.LoadSettings();
    private WelcomeVariable? _target;

    private static readonly byte[] EffectIds = KeyboardWelcomeService.SelectableEffects;
    internal static IReadOnlyList<FirmwareWelcomeOption> Effects { get; } = EffectIds
        .Select(effect => new FirmwareWelcomeOption(
            KeyboardWelcomeProtocol.Name(effect) ?? "",
            KeyboardWelcomeProtocol.HasSpeed(effect),
            KeyboardWelcomeProtocol.HasDirection(effect) ? (effect == 0xA5 ? 3 : 5) : 0,
            KeyboardWelcomeProtocol.HasPalette(effect),
            KeyboardWelcomeProtocol.HasColorMode(effect)))
        .ToArray();

    internal Color[] Colors => _defaults.Colors;
    internal bool CanWrite => _target != null;
    internal string VariableName => _target?.VariableName ?? "";
    internal string LogPath => KeyboardWelcomeService.LogPath;
    internal FirmwareWelcomeValues? Values { get; private set; }

    internal async Task<string> ReadAsync()
    {
        _target = null;
        var snapshot = await KeyboardWelcomeService.ReadAsync();
        Update(snapshot);
        if (_target == null) return snapshot.ReadOnlyReason;
        return Values is { Enabled: true, Effect: < 0 }
            ? "请选择可编辑的固件灯效，或关闭欢迎模式。"
            : $"已读取 {_target.VariableName}。";
    }

    internal async Task<string> WriteAsync(FirmwareWelcomeValues values, int mode)
    {
        var target = _target ?? throw new InvalidOperationException("请先读取欢迎模式设置。");
        _target = null;
        var settings = new FirmwareWelcomeSettings(values.Enabled,
            values.Enabled ? EffectIds[values.Effect] : _defaults.Effect,
            KeyboardWelcomeProtocol.Speeds[values.Speed], WelcomeVariable.Lights[values.Light],
            (byte)values.Direction, values.SevenColors, values.Enabled ? (WelcomeMode)mode : WelcomeMode.Regular,
            Colors.ToArray());
        var result = await WpfBackend.ApplyFirmwareWelcomeAsync(target, settings);
        Update(result.Snapshot);
        return result.Status;
    }

    private void Update(WelcomeSnapshot snapshot)
    {
        _target = snapshot.Target;
        if (_target is not { } target)
        {
            Values = null;
            return;
        }
        Values = new FirmwareWelcomeValues(target.Enabled,
            Array.IndexOf(EffectIds, target.Empty ? _defaults.Effect : target.Effect),
            Array.IndexOf(KeyboardWelcomeProtocol.Speeds, target.Speed),
            Array.IndexOf(WelcomeVariable.Lights, target.Light),
            target.Direction, target.Empty ? _defaults.SevenColors : target.ColorIndex == 8);
    }
}
