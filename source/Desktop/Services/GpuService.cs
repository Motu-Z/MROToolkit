using System.Threading.Tasks;
using MROToolkit.Hardware.Architecture;

using MROToolkit.Desktop.Resources;
namespace MROToolkit.Desktop.Services;

internal interface IGpuService
{
    /// <summary>当前显卡模式（0=核显 / 1=混合 / 2=独显直连；-1=未连接）。</summary>
    int CurrentMode { get; }

    bool CanSwitch(int mode);

    ServiceResult SwitchOnBaolongda(int mode, out bool confirmed);

    /// <summary>GCU 路径切显卡模式（原 <c>SwitchGpuMode</c> MQTT）。</summary>
    Task<ServiceResult> SwitchAsync(int mode);

    /// <summary>请求“切换并重启”（GCU 路径）。</summary>
    Task<ServiceResult> RequestRestartAsync(int mode);

    /// <summary>刷新 GPU 状态（只读）。</summary>
    Task RefreshAsync();

    /// <summary>是否有“重启后生效”的待处理切换。</summary>
    bool HasPendingRestart { get; }

    /// <summary>待处理切换的目标模式（-1 = 无）。</summary>
    int PendingTargetMode { get; }

    /// <summary>标记“重启后生效”（原 <c>MarkGpuRestartPending</c>）。</summary>
    void MarkRestartPending(int mode);

    /// <summary>清除待处理标记。</summary>
    void ClearRestartPending();

    /// <summary>是否支持核显省电热切换（只读能力位）。</summary>
    bool SupportsIgpuSaving { get; }

    /// <summary>当前核显省电模式（-1 = 读不到）。</summary>
    int IgpuSavingMode { get; }

    /// <summary>NUC/UMI 机型是否支持走能力位的显卡模式切换。</summary>
    bool SupportsNucGpuMode { get; }
}

/// <inheritdoc />
internal sealed class GpuService : IGpuService
{
    /// <inheritdoc />
    public bool SupportsNucGpuMode =>
        NucUmiCapabilityMap.IsSupported(_backend.Hw, NucUmiOperation.GpuMode);

    private readonly BackendAccessor _backend;

    internal GpuService(BackendAccessor backend)
    {
        _backend = backend;
    }

    public int CurrentMode => _backend.Probe?.CurrentGpuMode ?? -1;

    public bool CanSwitch(int mode) => _backend.Probe?.CanSwitchGpuMode(mode) == true;

    public ServiceResult SwitchOnBaolongda(int mode, out bool confirmed)
    {
        confirmed = false;
        BackendProbe? probe = _backend.Probe;
        if (probe == null)
        {
            return ServiceResult.Fail(WpfStrings.OriginalStyleWindow_xaml_Text_51);
        }
        bool ok = probe.SwitchGpuModeBaolongda(mode, out confirmed);
        return ok
            ? ServiceResult.Success(confirmed ? WpfStrings.GpuTargetModeRestart : WpfStrings.GpuSwitchUnconfirmed)
            : ServiceResult.Fail(WpfStrings.OriginalStyleWindow_xaml_Text_39);
    }

    public async Task<ServiceResult> SwitchAsync(int mode)
    {
        BackendProbe? probe = _backend.Probe;
        if (probe == null)
        {
            return ServiceResult.Fail(WpfStrings.OriginalStyleWindow_xaml_Text_51);
        }
        try
        {
            bool ok = await probe.SwitchGpuModeAsync(mode).ConfigureAwait(false);
            return ok ? ServiceResult.Success(WpfStrings.GpuModeSent) : ServiceResult.Fail(WpfStrings.GpuModeFailed);
        }
        catch (Exception ex)
        {
            return ServiceResult.Fail(WpfStrings.GpuModeExceptionPrefix + ex.GetType().Name);
        }
    }

    public async Task<ServiceResult> RequestRestartAsync(int mode)
    {
        BackendProbe? probe = _backend.Probe;
        if (probe == null)
        {
            return ServiceResult.Fail(WpfStrings.OriginalStyleWindow_xaml_Text_51);
        }
        try
        {
            bool ok = await probe.RequestGpuModeRestartAsync(mode).ConfigureAwait(false);
            return ok ? ServiceResult.Success(WpfStrings.OriginalStyleWindow_xaml_Text_40) : ServiceResult.Fail(WpfStrings.OriginalStyleWindow_xaml_Text_41);
        }
        catch (Exception ex)
        {
            return ServiceResult.Fail(WpfStrings.GpuRestartExceptionPrefix + ex.GetType().Name);
        }
    }

    public async Task RefreshAsync()
    {
        BackendProbe? probe = _backend.Probe;
        if (probe == null)
        {
            return;
        }
        try
        {
            await probe.RefreshGpuModeAsync().ConfigureAwait(false);
        }
        catch
        {
        }
    }

    public bool HasPendingRestart => _backend.Probe?.HasPendingGpuRestart == true;

    public int PendingTargetMode => _backend.Probe?.PendingGpuTarget ?? -1;

    public void MarkRestartPending(int mode)
    {
        _backend.Probe?.MarkGpuRestartPending(mode);
    }

    public void ClearRestartPending()
    {
        _backend.Probe?.ClearGpuRestartPending();
    }

    public bool SupportsIgpuSaving => _backend.Hw?.SupportsGpuHotSwap == true;

    public int IgpuSavingMode => _backend.Hw?.IgpuOnlySaveMode ?? -1;
}
