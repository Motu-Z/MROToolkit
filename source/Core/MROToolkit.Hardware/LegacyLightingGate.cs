namespace MROToolkit.Hardware;

/// <summary>MRT 宿主接入 TopLapRGB 后关闭旧本地灯效渲染与辅助灯光下发。</summary>
internal static class LegacyLightingGate
{
    internal static volatile bool DisableLegacyKeyboardRendering;
    internal static volatile bool DisableLegacyAuxLighting;
}
