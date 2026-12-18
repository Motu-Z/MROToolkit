using MROToolkit.Hardware;

namespace MROToolkit.Desktop.Services;

internal static class BluetoothBatteryService
{
    private static readonly PeripheralBatteryReader Reader = new(includeHid: false);
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static long _lastRefresh;
    private static string _text = "";

    internal static async Task<string> GetTextAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_lastRefresh != 0 && Environment.TickCount64 - _lastRefresh < 60000)
                return _text;
            var devices = await Task.Run(() => Reader.GetAsync());
            _text = string.Join(" · ", devices
                .DistinctBy(device => device.Name, StringComparer.OrdinalIgnoreCase)
                .Select(device => $"{device.Name} {device.Percent}%"));
            _lastRefresh = Environment.TickCount64;
            return _text;
        }
        catch (Exception ex)
        {
            _lastRefresh = Environment.TickCount64;
            Logger.WriteLine("[bluetooth-battery] " + ex.GetType().Name);
            return _text;
        }
        finally { Gate.Release(); }
    }
}
