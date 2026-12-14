using System;
using System.Threading.Tasks;
using MROToolkit.Desktop;

using MROToolkit.Desktop.Resources;
namespace MROToolkit.Desktop.Services;

internal sealed class BackendHost : IDisposable
{
    private bool _disposed;

    internal MROToolkit.Desktop.BackendProbe? Probe { get; private set; }

    internal string LastError { get; private set; } = "";

    internal bool TimedOut { get; private set; }

    internal bool Connected => Probe?.Connected == true;

    /// <summary>创建并连接一个新的 BackendProbe；超时/失败会自动释放本轮探针。</summary>
    internal async Task<bool> ConnectAsync(TimeSpan timeout)
    {
        if (_disposed)
        {
            LastError = WpfStrings.L("BackendHost 已释放", "BackendHost disposed");
            return false;
        }
        DisposeProbe();
        TimedOut = false;
        LastError = "";
        BackendProbe probe = new();
        Probe = probe;
        try
        {
            Task<bool> connect = probe.ConnectAsync();
            Task completed = await Task.WhenAny(connect, Task.Delay(timeout)).ConfigureAwait(false);
            if (completed != connect)
            {
                TimedOut = true;
                LastError = WpfStrings.L("连接超时（", "Connection timed out (") + (int)timeout.TotalSeconds + WpfStrings.L(" 秒）", " s)");
                if (probe.TryEnableNucUmiLocalReady())
                {
                    WpfBackend.Attach(probe.Hw, probe.Service);
                    LastError = "";
                    return true;
                }
                DisposeProbe();
                return false;
            }
            bool ok = await connect.ConfigureAwait(false);
            if (!ok)
            {
                if (probe.TryEnableNucUmiLocalReady())
                {
                    WpfBackend.Attach(probe.Hw, probe.Service);
                    LastError = "";
                    return true;
                }
                LastError = probe.LastError;
                DisposeProbe();
                return false;
            }
            LastError = "";
            WpfBackend.Attach(probe.Hw, probe.Service);
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.GetType().Name + ": " + ex.Message;
            DisposeProbe();
            return false;
        }
    }

    private void DisposeProbe()
    {
        try
        {
            Probe?.Dispose();
        }
        catch
        {
        }
        Probe = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisposeProbe();
    }
}
