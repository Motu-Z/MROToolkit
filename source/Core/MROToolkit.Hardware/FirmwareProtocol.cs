using MROToolkit.Contracts;

namespace MROToolkit.Hardware;

/// <summary>固件灯效协议常量：自定义逐键画面（eff=51 / 模式 1051）。</summary>
internal static class FirmwareProtocol
{
    internal const int CustomFrameCode = 51;
    internal const int CustomFrameMode = EffectRegistry.FirmwareBase + CustomFrameCode;

    internal static bool IsCustomFrameMode(int mode) => mode == CustomFrameMode;
}
