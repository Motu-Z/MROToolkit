using System.Threading.Tasks;
using MROToolkit.Hardware;
using MROToolkit.Hardware.Architecture;

using MROToolkit.Desktop.Resources;
namespace MROToolkit.Desktop.Services;

internal interface IBatteryService
{
    /// <summary>电池快照（硬件字段 + 系统供电状态）。</summary>
    BatterySnapshot Read();

    /// <summary>当前电池保护档位（0/1/2；-1 = 未连接）。</summary>
    int CurrentMode { get; }

    /// <summary>设置电池保护档位（0=长效 / 1=平衡 / 2=工作站）。</summary>
    Task<ServiceResult> SetModeAsync(int mode);

    /// <summary>限充是否由后端声明为宝龙达 WMI 邮箱通道（专属阈值面板，不走 EC 直写）。</summary>
    bool ChargeLimitUsesWmiMailbox { get; }
}

/// <inheritdoc />
internal sealed class BatteryService : IBatteryService
{
    /// <inheritdoc />
    public bool ChargeLimitUsesWmiMailbox =>
        FeatureGate.Get(FeatureId.ChargeLimit, _backend.Hw).Channel == BackendChannel.WmiMailbox;

    private readonly BackendAccessor _backend;

    internal BatteryService(BackendAccessor backend)
    {
        _backend = backend;
    }

    public BatterySnapshot Read()
    {
        MechrevoHw? hw = _backend.Hw;
        if (hw == null)
        {
            return BatterySnapshot.Empty;
        }
        bool acOnline = false;
        bool charging = false;
        try
        {
            // 与窗口 RefreshFromBackend 同一来源（WinForms PowerStatus，纯系统 API，非窗口依赖）。
            System.Windows.Forms.PowerStatus power = System.Windows.Forms.SystemInformation.PowerStatus;
            acOnline = power.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
            charging = power.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.Charging);
        }
        catch
        {
        }
        int percent = WindowsBattery.ReadPercent();
        if (percent < 0)
        {
            percent = hw.BatteryPercent;
        }
        if (percent < 0)
        {
            percent = 0;
        }
        return new BatterySnapshot(
            HardwareAvailable: true,
            Percent: percent,
            ProtectionMode: hw.BatteryProtection,
            CycleCount: hw.BatteryCycleCount,
            CapacityText: hw.BatteryCapacityText,
            Abnormal: hw.BatteryAbnormal,
            AcOnline: acOnline,
            Charging: charging);
    }

    public int CurrentMode => _backend.Probe?.BatteryMode ?? -1;

    public async Task<ServiceResult> SetModeAsync(int mode)
    {
        BackendProbe? probe = _backend.Probe;
        if (probe == null)
        {
            return ServiceResult.Fail(WpfStrings.L("后端未连接", "Backend not connected"));
        }
        try
        {
            bool ok = await probe.SetBatteryModeAsync(mode).ConfigureAwait(false);
            return ok ? ServiceResult.Success(WpfStrings.L("电池档位已下发", "Battery profile sent")) : ServiceResult.Fail(WpfStrings.L("电池档位下发失败", "Failed to send battery profile"));
        }
        catch (Exception ex)
        {
            return ServiceResult.Fail(WpfStrings.L("电池档位下发异常：", "Battery profile error: ") + ex.GetType().Name);
        }
    }
}
