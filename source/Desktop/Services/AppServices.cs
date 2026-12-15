namespace MROToolkit.Desktop.Services;

internal sealed class AppServices
{
    private readonly BackendAccessor _backendAccessor;

    /// <param name="backend">已连接（或已创建）的后端探针；未知时可传 <c>null</c>，之后 <see cref="AttachBackend" />。</param>
    internal AppServices(BackendProbe? backend = null)
    {
        _backendAccessor = new BackendAccessor();
        if (backend != null)
        {
            _backendAccessor.Attach(backend);
        }
        BackendStatus = new BackendStatusService(_backendAccessor);
        Sensors = new SensorService(_backendAccessor);
        Performance = new PerformanceService(_backendAccessor);
        Gpu = new GpuService(_backendAccessor);
        QuickSwitches = new QuickSwitchService(_backendAccessor);
        Display = new DisplayService(_backendAccessor);
        Battery = new BatteryService(_backendAccessor);
        ChargeLimit = new ChargeLimitService(_backendAccessor);
        Lighting = new LightingService(_backendAccessor);
        Intents = new IntentDispatcher(Lighting);
        TrayMenu = new TrayMenuService();
    }

    internal BackendAccessor Backend => _backendAccessor;

    internal IBackendStatusService BackendStatus { get; }

    internal ISensorService Sensors { get; }

    internal IPerformanceService Performance { get; }

    internal IGpuService Gpu { get; }

    internal IQuickSwitchService QuickSwitches { get; }

    internal IDisplayService Display { get; }

    internal IBatteryService Battery { get; }

    internal IChargeLimitService ChargeLimit { get; }

    internal ILightingService Lighting { get; }

    internal IIntentDispatcher Intents { get; }

    internal ITrayMenuService TrayMenu { get; }

    internal void AttachBackend(BackendProbe? backend)
    {
        _backendAccessor.Attach(backend);
    }

    internal void DetachBackend()
    {
        _backendAccessor.Detach();
    }
}
