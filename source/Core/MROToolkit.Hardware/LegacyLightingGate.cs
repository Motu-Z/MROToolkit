namespace MROToolkit.Hardware;

/// <summary>MRT 宿主接入 TopLapRGB 后关闭旧本地 HID 软灯效渲染与旧 GDI 抓屏。</summary>
internal static class LegacyLightingGate
{
    internal static volatile bool DisableLegacyKeyboardRendering;
    internal static volatile bool DisableLegacyAuxLighting;
}
