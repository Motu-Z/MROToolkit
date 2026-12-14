namespace MROToolkit.Desktop.Services;

/// <summary>WPF 更新入口开关。</summary>
internal static class UpdatePolicy
{
    /// <summary>与旧 UI 保持一致的暂时隐藏更新入口策略；后续由设置页/远端开关接管。</summary>
    internal static readonly bool TemporarilyHidden = false;
}
