using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using MROToolkit.Gpu;

namespace MROToolkit.Hardware;

internal sealed class IntegratedGpuUsageSampler
{
    private readonly PerformanceCounterCategory _category = new("GPU Engine");
    private Dictionary<string, CounterSample> _previous = new(StringComparer.OrdinalIgnoreCase);
    private string? _adapterPrefix;
    private long _nextAdapterProbe;

    internal int? Sample()
    {
        long now = Environment.TickCount64;
        if (now >= _nextAdapterProbe)
        {
            _nextAdapterProbe = now + 15_000;
            string? adapter = GpuRouteProbe.ReadIntegratedAdapterCounterPrefix();
            if (adapter != _adapterPrefix)
                _previous.Clear();
            _adapterPrefix = adapter;
        }
        if (_adapterPrefix == null || _category.ReadCategory()["Utilization Percentage"] is not InstanceDataCollection data)
            return null;

        var samples = new Dictionary<string, CounterSample>(StringComparer.OrdinalIgnoreCase);
        var engines = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        foreach (string instance in data.Keys)
        {
            int adapter = instance.IndexOf(_adapterPrefix, StringComparison.OrdinalIgnoreCase);
            if (adapter < 0 || !instance.EndsWith("_engtype_3D", StringComparison.OrdinalIgnoreCase))
                continue;

            CounterSample current = data[instance].Sample;
            samples[instance] = current;
            if (!_previous.TryGetValue(instance, out CounterSample previous))
                continue;

            string engine = instance[adapter..];
            engines[engine] = engines.GetValueOrDefault(engine) + Math.Max(0, CounterSample.Calculate(previous, current));
        }
        _previous = samples;
        return engines.Count == 0 ? null : (int)Math.Round(Math.Clamp(engines.Values.Max(), 0, 100));
    }
}
