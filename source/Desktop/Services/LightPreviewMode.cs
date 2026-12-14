namespace MROToolkit.Desktop.Services;

internal static class LightPreviewMode
{
    internal static readonly bool Enabled =
#if LIGHT_PREVIEW
        true;
#else
        false;
#endif
}
