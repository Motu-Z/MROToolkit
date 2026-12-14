using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MROToolkit.Hardware.KeyboardWelcome;

internal sealed record FirmwareWelcomeSettings(bool Enabled, byte Effect, byte Speed, byte Light,
    byte Direction, bool SevenColors, WelcomeMode Mode, Color[] Colors);

internal static class KeyboardWelcomeService
{
    internal static byte[] SelectableEffects => Array.FindAll(KeyboardWelcomeProtocol.SelectableEffects,
        code => Contracts.KeyboardFirmwareEffects.AllowsEffect(code));

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MROToolkit", "keyboard-welcome");
    internal static string LogPath => Path.Combine(Folder, "welcome.log");

    internal static FirmwareWelcomeSettings LoadSettings()
    {
        byte effect = (byte)AppConfig.Get("welcome_effect", 3);
        byte speed = (byte)AppConfig.Get("welcome_speed", 5);
        byte light = (byte)AppConfig.Get("welcome_light", 36);
        byte direction = (byte)AppConfig.Get("welcome_direction", 1);
        int mode = AppConfig.Get("welcome_write_mode", 0);
        Color[] colors = { Color.Red, Color.FromArgb(255, 128, 0), Color.Yellow, Color.Lime, Color.Cyan, Color.Blue, Color.Magenta };
        string[] saved = (AppConfig.GetString("welcome_colors", "") ?? "").Split(',');
        for (int i = 0; i < Math.Min(saved.Length, colors.Length); i++)
            if (saved[i].Length == 6 && int.TryParse(saved[i], System.Globalization.NumberStyles.HexNumber, null, out int rgb))
                colors[i] = Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);
        return new(AppConfig.Get("welcome_enabled", 1) == 1,
            SelectableEffects.Contains(effect) ? effect : (byte)3,
            KeyboardWelcomeProtocol.Speeds.Contains(speed) ? speed : (byte)5,
            WelcomeVariable.Lights.Contains(light) ? light : (byte)36,
            direction <= 4 ? direction : (byte)1, AppConfig.Get("welcome_seven_colors", 1) == 1,
            Enum.IsDefined(typeof(WelcomeMode), mode) ? (WelcomeMode)mode : WelcomeMode.Regular, colors);
    }

    internal static async Task<WelcomeSnapshot> ReadAsync()
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try { return await Task.Run(() => FirmwareReader.Read(Log)).ConfigureAwait(false); }
        finally { Gate.Release(); }
    }

    internal static async Task<(WelcomeSnapshot Snapshot, string Status)> ApplyAsync(
        KeyboardRgb? keyboard, WelcomeVariable target, FirmwareWelcomeSettings settings)
    {
        if (!SelectableEffects.Contains(settings.Effect) || settings.Colors.Length != 7)
            throw new ArgumentException("请选择有效的固件灯效和七个配色槽。");
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var result = await Task.Run(() =>
            {
                (WelcomeSnapshot Snapshot, string Status) Apply(HidDeviceWin stream, byte? firmware)
                {
                    byte index = settings.SevenColors ? (byte)8 : (byte)1;
                    var change = new WelcomeVariable.Change(target, settings.Enabled, settings.Effect, settings.Speed,
                        settings.Light, settings.Direction,
                        KeyboardWelcomeProtocol.WelcomeColorIndex(KeyboardWelcomeProtocol.ColorCount(settings.Effect, index, true)), firmware);
                    var cache = settings.Enabled ? KeyboardCache.Find(firmware, Log) : null;
                    var operation = new WelcomeWrite(change, index, settings.Colors, settings.Mode, firmware, cache);
                    Directory.CreateDirectory(Folder);
                    string backup = Path.Combine(Folder, $"{change.VariableName}-{DateTime.Now:yyyyMMdd-HHmmss-fffffff}.bin");
                    Log($"开始同步 · {change.VariableName} · 效果 {change.Effect:X2} · 速度 {change.Speed} · 亮度 {change.Light}\n{operation.Summary}\n{change.Preview}");
                    var snapshot = operation.Apply(stream, () => FirmwareReader.Read(Log),
                        () => FirmwareReader.Apply(change, backup, Log), null, null, Log, backup);
                    // 变量回读一致不代表键盘会播：厂商/Linux 的欢迎模式走 HID 帧（含保存位）。
                    if (settings.Enabled)
                    {
                        (byte R, byte G, byte B)[] slots = settings.Colors
                            .Take(settings.SevenColors ? 7 : 1)
                            .Select(c => KeyboardWelcomeProtocol.DeviceColor(c, firmware))
                            .Select(c => ((byte)c.R, (byte)c.G, (byte)c.B)).ToArray();
                        byte[][] frames = KeyboardWelcomeProtocol.FirmwareWelcomeFrames(settings.Effect, settings.Speed,
                            settings.Light, settings.Direction, slots);
                        int written = KeyboardWelcomeProtocol.WriteFrames(frames, stream.SetFeature, m => Log("[welcome-hid] " + m));
                        Log($"[welcome-hid] 欢迎模式 HID 帧 {written}/{frames.Length}");
                    }
                    string status = $"{change.VariableName} 参数已回读核对。请完全关机后验证实际欢迎模式效果。{operation.LightingStatus}";
                    Log(status);
                    return (snapshot, status);
                }
                if (keyboard is { IsConnected: true })
                {
                    (WelcomeSnapshot Snapshot, string Status) applied = default;
                    Exception? failure = null;
                    bool written = keyboard.RunFirmwareWelcomeCommand(stream =>
                    {
                        try
                        {
                            applied = Apply(stream, KeyboardWelcomeProtocol.VerifyOpenKeyboard(stream, Log));
                            return true;
                        }
                        catch (Exception ex) { failure = ex; return false; }
                    }, resumePreviousMode: true);
                    if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                    if (!written) throw new IOException("键盘正在执行其他操作，欢迎模式同步未完成。");
                    return applied;
                }
                using var stream = KeyboardWelcomeProtocol.FindKeyboard(Log);
                return Apply(stream, KeyboardWelcomeProtocol.OpenAndVerify(stream, Log));
            }).ConfigureAwait(false);
            SaveSettings(settings);
            return result;
        }
        catch (Exception ex)
        {
            Log($"欢迎模式同步未完成 · {ex.GetType().Name} · {ex.Message}");
            throw;
        }
        finally { Gate.Release(); }
    }

    private static void SaveSettings(FirmwareWelcomeSettings settings)
    {
        AppConfig.Set("welcome_enabled", settings.Enabled ? 1 : 0);
        AppConfig.Set("welcome_effect", settings.Effect);
        AppConfig.Set("welcome_speed", settings.Speed);
        AppConfig.Set("welcome_light", settings.Light);
        AppConfig.Set("welcome_direction", settings.Direction);
        AppConfig.Set("welcome_seven_colors", settings.SevenColors ? 1 : 0);
        AppConfig.Set("welcome_write_mode", (int)settings.Mode);
        AppConfig.Set("welcome_colors", string.Join(",", settings.Colors.Select(c => $"{c.R:X2}{c.G:X2}{c.B:X2}")));
        AppConfig.Flush();
    }

    private static void Log(string message)
    {
        Logger.WriteLine("[keyboard-welcome] " + message);
        try
        {
            Directory.CreateDirectory(Folder);
            File.AppendAllText(LogPath, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} {message}{Environment.NewLine}", System.Text.Encoding.UTF8);
        }
        catch (Exception ex) { Logger.WriteError("[keyboard-welcome] 日志保存失败：" + ex.Message); }
    }
}
