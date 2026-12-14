using System.Threading;
using MROToolkit.Hardware;

namespace MROToolkit.Desktop.Services;

internal sealed class BackendAccessor
{
    private BackendProbe? _probe;

    /// <summary>当前后端探针；<c>null</c> = 尚未建连（服务方法必须按“未连接”降级）。</summary>
    internal BackendProbe? Probe
    {
        get => Volatile.Read(ref _probe);
        set => Volatile.Write(ref _probe, value);
    }

    /// <summary>后端是否已建连（<see cref="BackendProbe.Connected" />）。</summary>
    internal bool IsAvailable => Probe is { Connected: true };

    /// <summary>硬件层入口（未建连时 <c>null</c>）。</summary>
    internal MechrevoHw? Hw => Probe?.Hw;

    /// <summary>业务层入口（未建连时 <c>null</c>）。</summary>
    internal MechrevoService? Service => Probe?.Service;

    internal bool IsBaolongda => Probe?.IsBaolongda == true;

    /// <summary>窗口在 <c>ConnectAsync</c> 成功后挂上探针（同一个实例只挂一次）。</summary>
    internal void Attach(BackendProbe? probe)
    {
        Probe = probe;
    }

    internal void Detach()
    {
        Probe = null;
    }
}
