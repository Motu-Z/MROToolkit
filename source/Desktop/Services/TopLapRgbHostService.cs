using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using MROToolkit.Mode;
using TopLapRgb.Core;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Host;
using TopLapRgb.Platform.Windows;

namespace MROToolkit.Desktop.Services;

/// <summary>MRT 宿主内的 TopLapRGB 协调器：设备互斥、真实信号注入、状态持久化与安全交接。</summary>
internal static class TopLapRgbHostService
{
    internal const string DefaultLayoutId = "tongfang-ansi-101";
    private const string StateFileName = "toplaprgb-state.json";
    private const string LeaseName = "TopLapRgb.Tongfang.Keyboard";
    private const int LegacyLightingQuiesceMs = 150;

    private static readonly SemaphoreSlim SaveGate = new(1, 1);

    private static TopLapRgbServer? _server;
    private static TongfangDeviceLease? _lease;
    private static TongfangProbeResult? _probe;
    private static TongfangKeyboard? _keyboard;
    private static TongfangOutputPipeline? _pipeline;
    private static WasapiLoopbackAudioSource? _audio;
    private static GdiScreenSampleSource? _screen;
    private static RawInputKeyboard? _rawInput;
    private static GlobalIdleMonitor? _idle;
    private static SystemPowerStatusMonitor? _power;
    private static KeyboardLayout? _layout;
    private static string _layoutId = DefaultLayoutId;
    private static string _statePath = "";
    private static HotkeyConfig? _hotkeys;
    private static readonly AcpiKeyEventSourceBridge AcpiKeys = new();
    private static string _leaseWarning = "";
    private static bool _subscribedPower;
    private static bool _subscribedSessionEnding;
    private static bool _subscribedRuntime;
    private static bool _crashHooks;

    internal static bool Initialized { get; private set; }
    internal static bool OwnsKeyboard => _lease != null && _keyboard != null;
    internal static string StatusMessage { get; private set; } = "";
    internal static string? ConsoleUrl => _server?.Url;

    internal static void PublishAcpiKey(int code)
    {
        try { AcpiKeys.Publish(code); } catch { }
    }

    internal static async Task InitializeAsync(CancellationToken token = default)
    {
        if (Initialized) return;
        MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false;
        try
        {
            _statePath = Path.Combine(SettingsBackup.RoamingDirectory, StateFileName);
            var persisted = LoadPersistedState();
            _hotkeys = persisted?.Hotkeys?.Normalize() ?? HotkeyConfig.CreateDefault();
            string requestedLayout = string.IsNullOrWhiteSpace(persisted?.LayoutId) ? DefaultLayoutId : persisted!.LayoutId!;
            var layout = TryLoadLayout(requestedLayout) ?? TryLoadLayout(DefaultLayoutId) ?? TryLoadLayout("generic-ansi-102");
            if (layout == null)
            {
                StatusMessage = "未找到 layouts/tongfang-ansi-101.json";
                Logger.WriteError("[toplaprgb] 初始化中止：" + StatusMessage);
                return;
            }
            _layout = layout;
            _layoutId = layout.Id;
            var state = persisted?.State ?? DefaultState.Create();
            state.Layers ??= new List<LayerState>();

            _power = new SystemPowerStatusMonitor();
            _idle = new GlobalIdleMonitor();
            WasapiLoopbackAudioSource.TryCreate(out _audio, out string? audioError);
            if (_audio == null) Logger.WriteError("[toplaprgb] WASAPI 不可用：" + audioError);
            GdiScreenSampleSource.TryCreate(out _screen, out string? screenError, 9, 4);
            if (_screen == null) Logger.WriteError("[toplaprgb] 屏幕取色不可用：" + screenError);
            state.PowerEnv = _power.Current;

            if (TongfangDeviceLease.TryAcquire(LeaseName, TimeSpan.FromMilliseconds(150), out _lease, out string leaseMessage))
            {
                _leaseWarning = "";
                // 探测前先停旧灯效帧流并等待在途帧写完，避免握手 GetFeature 被旧流抢读。
                MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = true;
                Thread.Sleep(LegacyLightingQuiesceMs);
                TongfangModeMarker.TrySelfHeal(msg => Logger.WriteLine("[toplaprgb] " + msg));
                _probe = TongfangProbe.Probe();
                if (_probe.Keyboard != null)
                {
                    _keyboard = _probe.Keyboard;
                    _pipeline = new TongfangOutputPipeline(layout, _probe.LedCapability, _keyboard);
                    state.HwCap = _probe.LedCapability;
                }
                else
                {
                    state.HwCap = _probe.LedCapability;
                    StatusMessage = _probe.Detail + (_probe.Failure != null ? "：" + _probe.Failure : "");
                    // 无兼容硬件时恢复旧灯效，避免键盘无灯。
                    MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false;
                }
            }
            else
            {
                _leaseWarning = leaseMessage;
                StatusMessage = leaseMessage;
                Logger.WriteError("[toplaprgb] 设备占用退避：" + leaseMessage);
            }

            _rawInput = new RawInputKeyboard(layout);
            if (!_rawInput.Start()) Logger.WriteError("[toplaprgb] RawInput 不可用：" + _rawInput.LastError);

            var telemetry = new MrtTelemetryProvider(_power);
            _server = new TopLapRgbServer(new TopLapRgbServerOptions
            {
                Layout = layout,
                State = state,
                Firmware = (IFirmwareController?)_keyboard ?? NullFirmwareController.Instance,
                Keyboard = _keyboard,
                Pipeline = _pipeline,
                Audio = _audio,
                Screen = _screen,
                Telemetry = telemetry,
                Power = _power,
                Idle = _idle,
                RawInput = _rawInput,
                AcpiKeyEvents = AcpiKeys,
                Hotkeys = _hotkeys,
                StatePersistAsync = PersistStateAsync,
                Log = message => Logger.WriteLine(message),
            });
            _server.Runtime.SoftwareOutputChanged += OnSoftwareOutputChanged;
            _subscribedRuntime = true;
            await _server.StartAsync(token).ConfigureAwait(false);
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            _subscribedPower = true;
            try
            {
                SystemEvents.SessionEnding += OnSessionEnding;
                _subscribedSessionEnding = true;
            }
            catch
            {
            }
            InstallCrashHooks();
            Initialized = true;
            Logger.WriteLine("[toplaprgb] 宿主已挂载：" + DescribeStatus());
            if (!string.IsNullOrEmpty(_leaseWarning))
            {
                ToastService.Show("TopLapRGB：" + _leaseWarning, failure: true);
            }
        }
        catch (Exception ex)
        {
            StatusMessage = "初始化失败：" + ex.Message;
            Logger.WriteError("[toplaprgb] 初始化异常：" + ex.GetType().Name + " " + ex.Message);
            CleanupPartial();
        }
    }

    internal static bool TryOpenConsoleFromLightingEntry(Window? owner = null)
    {
        if (!Initialized || _server == null) return false;
        OpenConsole(owner);
        return true;
    }

    internal static void OpenConsole(Window? owner = null)
    {
        if (!Initialized || _server == null)
        {
            StatusMessage = StatusMessage.Length > 0 ? StatusMessage : "TopLapRGB 宿主未初始化";
            MessageBox.Show(owner, "TopLapRGB 不可用：" + StatusMessage, "TopLapRGB",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!string.IsNullOrEmpty(_leaseWarning))
        {
            MessageBox.Show(owner, "TopLapRGB 提示：" + _leaseWarning + "\n控制台仍可打开，但硬件输出处于退避状态。",
                "TopLapRGB", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        string url = _server.Url;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger.WriteError("[toplaprgb] 打开控制台失败：" + ex.Message);
            MessageBox.Show(owner, "无法打开默认浏览器：" + ex.Message + "\n地址：" + url, "TopLapRGB",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal static void Shutdown()
    {
        if (_server == null && _probe == null && _lease == null && !Initialized) return;
        try
        {
            if (_subscribedPower) SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            if (_subscribedSessionEnding) SystemEvents.SessionEnding -= OnSessionEnding;
        }
        catch
        {
        }
        _subscribedPower = false;
        _subscribedSessionEnding = false;
        if (_subscribedRuntime && _server != null)
        {
            try { _server.Runtime.SoftwareOutputChanged -= OnSoftwareOutputChanged; } catch { }
        }
        _subscribedRuntime = false;
        RemoveCrashHooks();
        StopServerWithTimeout();
        TryEmergencyHandback();
        try { _rawInput?.Dispose(); } catch { }
        try { _audio?.Dispose(); } catch { }
        try { _screen?.Dispose(); } catch { }
        try { _probe?.Dispose(); } catch { }
        try { _lease?.Dispose(); } catch { }
        _server = null;
        _rawInput = null;
        _audio = null;
        _screen = null;
        _probe = null;
        _lease = null;
        _keyboard = null;
        _pipeline = null;
        _layout = null;
        _power = null;
        _idle = null;
        _hotkeys = null;
        Initialized = false;
        MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false;
        Logger.WriteLine("[toplaprgb] 宿主已停止并交还固件");
    }

    private static void CleanupPartial()
    {
        try { SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }
        if (_subscribedSessionEnding)
        {
            try { SystemEvents.SessionEnding -= OnSessionEnding; } catch { }
        }
        _subscribedPower = false;
        _subscribedSessionEnding = false;
        if (_subscribedRuntime && _server != null)
        {
            try { _server.Runtime.SoftwareOutputChanged -= OnSoftwareOutputChanged; } catch { }
        }
        _subscribedRuntime = false;
        RemoveCrashHooks();
        StopServerWithTimeout();
        TryEmergencyHandback();
        try { _rawInput?.Dispose(); } catch { }
        try { _audio?.Dispose(); } catch { }
        try { _screen?.Dispose(); } catch { }
        try { _probe?.Dispose(); } catch { }
        try { _lease?.Dispose(); } catch { }
        _server = null;
        _rawInput = null;
        _audio = null;
        _screen = null;
        _probe = null;
        _lease = null;
        _keyboard = null;
        _pipeline = null;
        _layout = null;
        _power = null;
        _idle = null;
        _hotkeys = null;
        Initialized = false;
        MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false;
    }

    private static void OnSoftwareOutputChanged(bool active)
    {
        try { MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = active; } catch { }
    }

    private static void InstallCrashHooks()
    {
        if (_crashHooks) return;
        _crashHooks = true;
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
    }

    private static void RemoveCrashHooks()
    {
        if (!_crashHooks) return;
        _crashHooks = false;
        try { AppDomain.CurrentDomain.ProcessExit -= OnProcessExit; } catch { }
        try { AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException; } catch { }
    }

    private static void OnProcessExit(object? sender, EventArgs e)
    {
        RemoveCrashHooks();
        TryEmergencyHandback();
    }

    private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e) => TryEmergencyHandback();

    private static void TryEmergencyHandback()
    {
        try
        {
            if (_keyboard is { } kb && (kb.SoftwareStreaming || kb.Faulted))
            {
                if (!kb.HandBackToFirmware()) kb.HandBackBestEffort();
            }
        }
        catch
        {
        }
        try { MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false; } catch { }
    }

    private static void StopServerWithTimeout()
    {
        var server = _server;
        if (server == null) return;
        try
        {
            var task = Task.Run(() => server.StopAsync());
            if (!task.Wait(TimeSpan.FromSeconds(3)))
                Logger.WriteError("[toplaprgb] 停止控制台超时");
        }
        catch (Exception ex)
        {
            Logger.WriteError("[toplaprgb] 停止控制台异常：" + ex.Message);
        }
    }

    private static string DescribeStatus()
    {
        if (!string.IsNullOrEmpty(_leaseWarning)) return "虚拟预览（" + _leaseWarning + "）";
        if (_keyboard != null) return $"{_layoutId} · 逐键 HID 固件 0x{_keyboard.FirmwareVersion:X2} · {_server?.Url}";
        if (!string.IsNullOrEmpty(StatusMessage)) return $"{_layoutId} · 虚拟预览（{StatusMessage}）";
        return $"{_layoutId} · 虚拟预览 · {_server?.Url}";
    }

    private static void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            try
            {
                _server?.SuspendOutput();
                Logger.WriteLine("[toplaprgb] 系统休眠：已停止软渲染并交还固件");
            }
            catch (Exception ex)
            {
                Logger.WriteError("[toplaprgb] 休眠交还异常：" + ex.Message);
            }
            return;
        }
        if (e.Mode == PowerModes.Resume)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(1500).ConfigureAwait(false);
                ReacquireHardwareAfterResume();
            });
        }
    }

    private static void OnSessionEnding(object sender, SessionEndingEventArgs e)
    {
        try
        {
            _server?.SuspendOutput();
            Logger.WriteLine("[toplaprgb] 会话结束：已停止软渲染并交还固件");
        }
        catch (Exception ex)
        {
            Logger.WriteError("[toplaprgb] 会话结束交还异常：" + ex.Message);
        }
    }

    private static void ReacquireHardwareAfterResume()
    {
        if (!Initialized || _server == null || _layout == null) return;
        try
        {
            _server.DetachHardware();
            try { _probe?.Dispose(); } catch { }
            _probe = null;
            _keyboard = null;
            _pipeline = null;
            if (_lease == null) return;
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = true;
            Thread.Sleep(LegacyLightingQuiesceMs);
            _probe = TongfangProbe.Probe();
            if (_probe.Keyboard != null)
            {
                _keyboard = _probe.Keyboard;
                _pipeline = new TongfangOutputPipeline(_layout, _probe.LedCapability, _keyboard);
                _server.AttachHardware(_keyboard, _pipeline);
                Logger.WriteLine("[toplaprgb] 唤醒重连成功：固件 0x" + _keyboard.FirmwareVersion.ToString("X2"));
            }
            else
            {
                MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false;
                _server.AttachHardware(null, null);
                Logger.WriteError("[toplaprgb] 唤醒重连未找到逐键键盘：" + _probe.Detail);
            }
        }
        catch (Exception ex)
        {
            try { MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false; } catch { }
            Logger.WriteError("[toplaprgb] 唤醒重连异常：" + ex.GetType().Name + " " + ex.Message);
        }
    }

    private static async Task PersistStateAsync(LightingState state, CancellationToken token)
    {
        try
        {
            await SaveGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                string? dir = Path.GetDirectoryName(_statePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string json = HotkeyConfigJson.SerializeStateDocument(_layoutId, state, _hotkeys);
                string temp = _statePath + ".tmp";
                await File.WriteAllTextAsync(temp, json, token).ConfigureAwait(false);
                File.Move(temp, _statePath, overwrite: true);
            }
            finally
            {
                SaveGate.Release();
            }
        }
        catch (Exception ex)
        {
            Logger.WriteError("[toplaprgb] 保存状态失败：" + ex.GetType().Name + " " + ex.Message);
        }
    }

    private static PersistedState? LoadPersistedState()
    {
        try
        {
            if (!File.Exists(_statePath)) return null;
            string json = File.ReadAllText(_statePath);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var state = root.TryGetProperty("state", out var stateElement) && stateElement.ValueKind == JsonValueKind.Object
                ? stateElement.Deserialize<LightingState>(JsonOpts)
                : null;
            if (state == null) return null;
            string layoutId = root.TryGetProperty("layoutId", out var layoutElement)
                && layoutElement.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(layoutElement.GetString())
                    ? layoutElement.GetString()!
                    : DefaultLayoutId;
            var hotkeys = HotkeyConfigJson.ReadHotkeysFromElement(root, msg => Logger.WriteError("[toplaprgb] " + msg));
            return new PersistedState { LayoutId = layoutId, State = state, Hotkeys = hotkeys };
        }
        catch (Exception ex)
        {
            Logger.WriteError("[toplaprgb] 读取状态失败（使用默认值）：" + ex.GetType().Name + " " + ex.Message);
            return null;
        }
    }

    private static KeyboardLayout? TryLoadLayout(string layoutId)
    {
        string name = Path.GetFileName(layoutId);
        if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) name += ".json";
        try
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                string candidate = Path.Combine(dir.FullName, "layouts", name);
                if (File.Exists(candidate)) return KeyboardLayout.LoadFile(candidate);
                dir = dir.Parent;
            }
        }
        catch (Exception ex)
        {
            Logger.WriteError("[toplaprgb] 加载布局失败 " + name + "：" + ex.Message);
        }
        return null;
    }

    private sealed class PersistedState
    {
        public string LayoutId { get; set; } = DefaultLayoutId;
        public LightingState? State { get; set; }
        [JsonIgnore]
        public HotkeyConfig? Hotkeys { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters =
        {
            new JsonStringEnumConverter<HwCapability>(),
            new JsonStringEnumConverter<RunMode>(),
            new JsonStringEnumConverter<PowerEnv>(),
            new JsonStringEnumConverter<DcPolicy>(),
            new JsonStringEnumConverter(JsonNamingPolicy.CamelCase),
        },
    };

    private sealed class MrtTelemetryProvider(SystemPowerStatusMonitor? power) : ITelemetryProvider
    {
        public TelemetrySnapshot? Current
        {
            get
            {
                try
                {
                    float temp = WpfBackend.CpuTemp;
                    if (temp < 0) temp = 0;
                    int battery = WpfBackend.BatteryPercent;
                    bool caps = MROToolkit.Helpers.NativeLockKey.IsCapsLockOn();
                    PowerEnv env = power?.Current ?? PowerEnv.None;
                    return new TelemetrySnapshot(ResolvePowerMode(), temp, battery, env, caps);
                }
                catch
                {
                    return null;
                }
            }
        }

        private static PowerMode ResolvePowerMode()
        {
            try
            {
                var service = PerfModeService.Instance;
                string? id = service?.DisplayedModeId ?? service?.ActiveModeId;
                if (!string.IsNullOrEmpty(id))
                {
                    var mode = service?.Modes?.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
                    if (mode != null)
                    {
                        return mode.Kind switch
                        {
                            PerfModeKind.Silent => PowerMode.Silent,
                            PerfModeKind.Balanced => PowerMode.Balanced,
                            PerfModeKind.SilentTurbo => PowerMode.Performance,
                            PerfModeKind.Turbo => PowerMode.Turbo,
                            _ => PowerMode.Performance,
                        };
                    }
                    if (id.Contains("turbo", StringComparison.OrdinalIgnoreCase)) return PowerMode.Turbo;
                    if (id.Contains("silent", StringComparison.OrdinalIgnoreCase) || id.Contains("quiet", StringComparison.OrdinalIgnoreCase)) return PowerMode.Silent;
                    if (id.Contains("balanced", StringComparison.OrdinalIgnoreCase)) return PowerMode.Balanced;
                }
            }
            catch
            {
            }
            return PowerMode.Balanced;
        }
    }
}
