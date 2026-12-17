using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TopLapRgb.Platform.Windows;

namespace MROToolkit.Desktop.Services;

/// <summary>把宿主已订阅的 ACPI code 转发给 TopLapRGB：先匹配订阅表，再切线程池回调，避免占用 UI 线程。</summary>
internal sealed class AcpiKeyEventSourceBridge : IAcpiKeyEventSource
{
    private readonly object _gate = new();
    private readonly Dictionary<int, List<Action<int>>> _handlers = new();
    private volatile IReadOnlyDictionary<int, Action<int>[]> _routes = new Dictionary<int, Action<int>[]>();

    public IDisposable Subscribe(int code, Action<int> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (_gate)
        {
            if (!_handlers.TryGetValue(code, out var list))
            {
                list = new List<Action<int>>();
                _handlers[code] = list;
            }
            list.Add(handler);
            RebuildRoutes();
        }
        return new Subscription(this, code, handler);
    }

    public void Publish(int code)
    {
        var routes = _routes;
        if (!routes.TryGetValue(code, out var handlers)) return;
        Task.Run(() =>
        {
            foreach (var handler in handlers)
            {
                try
                {
                    handler(code);
                }
                catch (Exception ex)
                {
                    Logger.WriteError("[toplaprgb] ACPI 热键回调异常：" + ex.GetType().Name + " " + ex.Message);
                }
            }
        });
    }

    private void Unsubscribe(int code, Action<int> handler)
    {
        lock (_gate)
        {
            if (!_handlers.TryGetValue(code, out var handlers)) return;
            if (!handlers.Remove(handler)) return;
            if (handlers.Count == 0) _handlers.Remove(code);
            RebuildRoutes();
        }
    }

    private void RebuildRoutes()
    {
        var snapshot = new Dictionary<int, Action<int>[]>(_handlers.Count);
        foreach (var kv in _handlers) snapshot[kv.Key] = kv.Value.ToArray();
        _routes = snapshot;
    }

    private sealed class Subscription : IDisposable
    {
        private AcpiKeyEventSourceBridge? _owner;
        private readonly int _code;
        private readonly Action<int> _handler;

        public Subscription(AcpiKeyEventSourceBridge owner, int code, Action<int> handler)
        {
            _owner = owner;
            _code = code;
            _handler = handler;
        }

        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.Unsubscribe(_code, _handler);
        }
    }
}
