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
    internal const string KeyboardLightingSourceKey = "keyboard_lighting_source";
    internal const int LegacyKeyboardLightingSource = 0;
    internal const int TopLapRgbKeyboardLightingSource = 1;
    internal const string DefaultLayoutId = "tongfang-ansi-101";
    private const string StateFileName = "toplaprgb-state.json";
    private const string LeaseName = "TopLapRgb.Tongfang.Keyboard";
    private const int LegacyLightingQuiesceMs = 150;
    private const int ResumeReacquireDelayMs = 1500;

    private static readonly SemaphoreSlim SaveGate = new(1, 1);
    private static readonly object LifecycleGate = new();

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
    private static bool _initializing;
    private static bool _reacquiring;
    private static int _lifecycleGeneration;
    private static TaskCompletionSource<bool>? _initializationCompletion;

    internal static bool Initialized { get; private set; }
    internal static bool OwnsKeyboard => _lease != null && _keyboard != null;
    internal static bool IsKeyboardLightingTopLapRgbSelected =>
        MROToolkit.AppConfig.Get(KeyboardLightingSourceKey, LegacyKeyboardLightingSource) == TopLapRgbKeyboardLightingSource;
    internal static string StatusMessage { get; private set; } = "";
    internal static string? ConsoleUrl => _server?.Url;

    internal static void PublishAcpiKey(int code)
    {
        try { AcpiKeys.Publish(code); } catch { }
    }

    internal static async Task InitializeAsync(CancellationToken token = default)
    {
        int generation = 0;
        Task? inFlight = null;
        TaskCompletionSource<bool>? completion = null;
        lock (LifecycleGate)
        {
            if (Initialized) return;
            if (_initializing)
            {
                inFlight = _initializationCompletion?.Task;
            }
            else
            {
                _initializing = true;
                generation = ++_lifecycleGeneration;
                completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _initializationCompletion = completion;
            }
        }
        if (inFlight != null)
        {
            await inFlight.ConfigureAwait(false);
            return;
        }
        if (completion == null) return;
        TopLapRgbServer? server = null;
        SystemPowerStatusMonitor? power = null;
        GlobalIdleMonitor? idle = null;
        WasapiLoopbackAudioSource? audio = null;
        GdiScreenSampleSource? screen = null;
        TongfangDeviceLease? lease = null;
        TongfangProbeResult? probe = null;
        TongfangKeyboard? keyboard = null;
        TongfangOutputPipeline? pipeline = null;
        RawInputKeyboard? rawInput = null;
        bool committed = false;
        try
        {
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false;
            string statePath = Path.Combine(SettingsBackup.RoamingDirectory, StateFileName);
            var persisted = LoadPersistedState(statePath);
            var hotkeys = persisted?.Hotkeys?.Normalize() ?? HotkeyConfig.CreateDefault();
            string requestedLayout = string.IsNullOrWhiteSpace(persisted?.LayoutId) ? DefaultLayoutId : persisted!.LayoutId!;
            var layout = TryLoadLayout(requestedLayout) ?? TryLoadLayout(DefaultLayoutId) ?? TryLoadLayout("generic-ansi-102");
            if (layout == null)
            {
                lock (LifecycleGate)
                {
                    if (generation == _lifecycleGeneration)
                    {
                        StatusMessage = "未找到 layouts/tongfang-ansi-101.json";
                        _initializing = false;
                    }
                }
                Logger.WriteError("[toplaprgb] 初始化中止：" + StatusMessage);
                return;
            }
            var state = persisted?.State ?? DefaultState.Create();
            state.Layers ??= new List<LayerState>();

            power = new SystemPowerStatusMonitor();
            idle = new GlobalIdleMonitor();
            WasapiLoopbackAudioSource.TryCreate(out audio, out string? audioError);
            if (audio == null) Logger.WriteError("[toplaprgb] WASAPI 不可用：" + audioError);
            GdiScreenSampleSource.TryCreate(out screen, out string? screenError, 9, 4);
            if (screen == null) Logger.WriteError("[toplaprgb] 屏幕取色不可用：" + screenError);
            state.PowerEnv = power.Current;

            string leaseWarning = "";
            string statusMessage = "";
            if (TongfangDeviceLease.TryAcquire(LeaseName, TimeSpan.FromMilliseconds(150), out lease, out string leaseMessage))
            {
                leaseWarning = "";
                // 探测前先停旧灯效帧流并等待在途帧写完，避免握手 GetFeature 被旧流抢读。
                bool aborted = false;
                lock (LifecycleGate)
                {
                    if (generation != _lifecycleGeneration || !_initializing)
                    {
                        aborted = true;
                    }
                    else
                    {
                        MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = true;
                    }
                }
                if (aborted)
                {
                    DisposeDetachedResources(new DetachedResources
                    {
                        Audio = audio,
                        Screen = screen,
                        Lease = lease,
                    });
                    return;
                }
                Thread.Sleep(LegacyLightingQuiesceMs);
                TongfangModeMarker.TrySelfHeal(msg => Logger.WriteLine("[toplaprgb] " + msg));
                probe = TongfangProbe.Probe(ec: new AcpiDriverEcReader());
                if (probe.Keyboard != null)
                {
                    keyboard = probe.Keyboard;
                    pipeline = new TongfangOutputPipeline(layout, probe.LedCapability, keyboard);
                    state.HwCap = probe.LedCapability;
                }
                else
                {
                    state.HwCap = probe.LedCapability;
                    statusMessage = probe.Detail + (probe.Failure != null ? "：" + probe.Failure : "");
                    // 无兼容硬件时恢复旧灯效，避免键盘无灯。
                    MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false;
                }
            }
            else
            {
                leaseWarning = leaseMessage;
                statusMessage = leaseMessage;
                Logger.WriteError("[toplaprgb] 设备占用退避：" + leaseMessage);
            }

            rawInput = new RawInputKeyboard(layout);
            if (!rawInput.Start()) Logger.WriteError("[toplaprgb] RawInput 不可用：" + rawInput.LastError);

            var telemetry = new MrtTelemetryProvider(power);
            lock (LifecycleGate)
            {
                if (generation == _lifecycleGeneration && _initializing)
                {
                    server = new TopLapRgbServer(new TopLapRgbServerOptions
                    {
                        Layout = layout,
                        State = state,
                        Firmware = (IFirmwareController?)keyboard ?? NullFirmwareController.Instance,
                        Keyboard = keyboard,
                        Pipeline = pipeline,
                        Audio = audio,
                        Screen = screen,
                        Telemetry = telemetry,
                        Power = power,
                        Idle = idle,
                        RawInput = rawInput,
                        AcpiKeyEvents = AcpiKeys,
                        Hotkeys = hotkeys,
                        HotkeysChanged = updated =>
                        {
                            HotkeyConfig applied = updated.Normalize();
                            lock (LifecycleGate)
                            {
                                if (generation == _lifecycleGeneration) _hotkeys = applied;
                            }
                        },
                        StatePersistAsync = PersistStateAsync,
                        Log = message => Logger.WriteLine(message),
                    });
                    server.Runtime.SoftwareOutputChanged += OnSoftwareOutputChanged;
                    _subscribedRuntime = true;
                    _statePath = statePath;
                    _layout = layout;
                    _layoutId = layout.Id;
                    _hotkeys = hotkeys;
                    _power = power;
                    _idle = idle;
                    _audio = audio;
                    _screen = screen;
                    _lease = lease;
                    _probe = probe;
                    _keyboard = keyboard;
                    _pipeline = pipeline;
                    _rawInput = rawInput;
                    _leaseWarning = leaseWarning;
                    StatusMessage = statusMessage;
                    _server = server;
                    committed = true;
                }
            }
            if (!committed || server == null)
            {
                DisposeDetachedResources(new DetachedResources
                {
                    RawInput = rawInput,
                    Audio = audio,
                    Screen = screen,
                    Probe = probe,
                    Lease = lease,
                });
                return;
            }

            await server.StartAsync(token).ConfigureAwait(false);

            bool started = false;
            lock (LifecycleGate)
            {
                if (generation == _lifecycleGeneration && ReferenceEquals(_server, server) && _initializing)
                {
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
                    _initializing = false;
                    started = true;
                }
            }
            if (!started) return;
            Logger.WriteLine("[toplaprgb] 宿主已挂载：" + DescribeStatus());
            if (!string.IsNullOrEmpty(leaseWarning))
            {
                ToastService.Show("TopLapRGB：" + leaseWarning, failure: true);
            }
        }
        catch (Exception ex)
        {
            bool current;
            lock (LifecycleGate)
            {
                current = generation == _lifecycleGeneration;
                if (current) StatusMessage = "初始化失败：" + ex.Message;
            }
            Logger.WriteError("[toplaprgb] 初始化异常：" + ex.GetType().Name + " " + ex.Message);
            if (!current) return;
            if (committed)
            {
                CleanupPartial();
                return;
            }
            DisposeDetachedResources(new DetachedResources
            {
                RawInput = rawInput,
                Audio = audio,
                Screen = screen,
                Probe = probe,
                Lease = lease,
            });
            lock (LifecycleGate)
            {
                if (generation == _lifecycleGeneration) _initializing = false;
            }
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false;
        }
        finally
        {
            lock (LifecycleGate)
            {
                if (ReferenceEquals(_initializationCompletion, completion))
                    _initializationCompletion = null;
            }
            completion?.TrySetResult(Initialized);
        }
    }

    internal static bool TryOpenConsoleFromLightingEntry(Window? owner = null)
    {
        if (!IsKeyboardLightingTopLapRgbSelected) return false;
        if (!Initialized || _server == null)
        {
            string detail = _initializing ? "TopLapRGB 正在初始化，请稍候再试。"
                : StatusMessage.Length > 0 ? StatusMessage : "TopLapRGB 主机尚未就绪。";
            MessageBox.Show(owner, "TopLapRGB 不可用：" + detail, "TopLapRGB",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return true;
        }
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
        DetachedResources detached;
        int generation;
        lock (LifecycleGate)
        {
            if (_server == null && _probe == null && _lease == null && !Initialized && !_initializing && !_reacquiring) return;
            generation = ++_lifecycleGeneration;
            _initializing = false;
            _reacquiring = false;
            UnsubscribeEventsLocked();
            RemoveCrashHooks();
            Initialized = false;
            detached = DetachResourcesLocked();
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false;
        }
        DisposeDetachedResources(detached);
        lock (LifecycleGate)
        {
            if (_lifecycleGeneration == generation) _hotkeys = null;
        }
        Logger.WriteLine("[toplaprgb] 宿主已停止并交还固件");
    }

    internal static async Task<bool> SwitchToTopLapRgbAsync()
    {
        try
        {
            if (!(Initialized && OwnsKeyboard))
            {
                if (Initialized) Shutdown();
                await InitializeAsync().ConfigureAwait(false);
            }
            if (!Initialized || !OwnsKeyboard)
            {
                Logger.WriteError("[toplaprgb] 切换到 TopLapRGB 失败：" + (StatusMessage.Length > 0 ? StatusMessage : "未接管键盘"));
                RollbackToLegacyKeyboardLighting();
                return false;
            }
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = true;
            MROToolkit.AppConfig.Set(KeyboardLightingSourceKey, TopLapRgbKeyboardLightingSource);
            MROToolkit.AppConfig.Flush();
            return true;
        }
        catch (Exception ex)
        {
            Logger.WriteError("[toplaprgb] 切换到 TopLapRGB 异常：" + ex.GetType().Name + " " + ex.Message);
            RollbackToLegacyKeyboardLighting();
            return false;
        }
    }

    internal static async Task<bool> SwitchToLegacyAsync()
    {
        try
        {
            Task? inFlight = null;
            lock (LifecycleGate)
            {
                if (_initializing) inFlight = _initializationCompletion?.Task;
            }
            if (inFlight != null)
            {
                try { await inFlight.ConfigureAwait(false); } catch { }
            }
            await Task.Run(Shutdown).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.WriteError("[toplaprgb] 切回 MRT 原生异常：" + ex.GetType().Name + " " + ex.Message);
        }
        bool released = !OwnsKeyboard && !Initialized
            && !MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering;
        if (!released)
        {
            Logger.WriteError("[toplaprgb] 切回 MRT 原生未确认交还完成，未更新键盘灯效来源");
            return false;
        }
        MROToolkit.AppConfig.Set(KeyboardLightingSourceKey, LegacyKeyboardLightingSource);
        MROToolkit.AppConfig.Flush();
        return true;
    }

    internal static void RollbackToLegacyKeyboardLighting()
    {
        try { Shutdown(); }
        catch (Exception ex) { Logger.WriteError("[toplaprgb] 回退清理异常：" + ex.GetType().Name + " " + ex.Message); }
        MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false;
        MROToolkit.AppConfig.Set(KeyboardLightingSourceKey, LegacyKeyboardLightingSource);
        MROToolkit.AppConfig.Flush();
    }

    private static void CleanupPartial()
    {
        DetachedResources detached;
        int generation;
        lock (LifecycleGate)
        {
            generation = ++_lifecycleGeneration;
            _initializing = false;
            UnsubscribeEventsLocked();
            RemoveCrashHooks();
            Initialized = false;
            detached = DetachResourcesLocked();
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false;
        }
        DisposeDetachedResources(detached);
        lock (LifecycleGate)
        {
            if (_lifecycleGeneration == generation) _hotkeys = null;
        }
    }

    private static void UnsubscribeEventsLocked()
    {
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
    }

    private static DetachedResources DetachResourcesLocked()
    {
        var detached = new DetachedResources
        {
            Server = _server,
            RawInput = _rawInput,
            Audio = _audio,
            Screen = _screen,
            Probe = _probe,
            Lease = _lease,
            Keyboard = _keyboard,
        };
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
        return detached;
    }

    private static void DisposeDetachedResources(DetachedResources detached)
    {
        StopServerWithTimeout(detached.Server);
        TryEmergencyHandback(detached.Keyboard);
        try { detached.RawInput?.Dispose(); } catch { }
        try { detached.Audio?.Dispose(); } catch { }
        try { detached.Screen?.Dispose(); } catch { }
        try { detached.Probe?.Dispose(); } catch { }
        try { detached.Lease?.Dispose(); } catch { }
    }

    private sealed class DetachedResources
    {
        public TopLapRgbServer? Server;
        public RawInputKeyboard? RawInput;
        public WasapiLoopbackAudioSource? Audio;
        public GdiScreenSampleSource? Screen;
        public TongfangProbeResult? Probe;
        public TongfangDeviceLease? Lease;
        public TongfangKeyboard? Keyboard;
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
        TongfangKeyboard? keyboard;
        lock (LifecycleGate) keyboard = _keyboard;
        TryEmergencyHandback(keyboard);
        try { MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false; } catch { }
    }

    private static void TryEmergencyHandback(TongfangKeyboard? keyboard)
    {
        try
        {
            if (keyboard is { } kb && (kb.SoftwareStreaming || kb.Faulted))
            {
                if (!kb.HandBackToFirmware()) kb.HandBackBestEffort();
            }
        }
        catch
        {
        }
    }

    private static void StopServerWithTimeout(TopLapRgbServer? server)
    {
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
            TopLapRgbServer? server;
            lock (LifecycleGate) server = _server;
            if (server == null) return;
            try
            {
                server.SuspendOutput();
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
                await Task.Delay(ResumeReacquireDelayMs).ConfigureAwait(false);
                bool active;
                lock (LifecycleGate) active = Initialized && _server != null;
                if (!active) return;
                ReacquireHardwareAfterResume();
            });
        }
    }

    private static void OnSessionEnding(object sender, SessionEndingEventArgs e)
    {
        TopLapRgbServer? server;
        lock (LifecycleGate) server = _server;
        if (server == null) return;
        try
        {
            server.SuspendOutput();
            Logger.WriteLine("[toplaprgb] 会话结束：已停止软渲染并交还固件");
        }
        catch (Exception ex)
        {
            Logger.WriteError("[toplaprgb] 会话结束交还异常：" + ex.Message);
        }
    }

    private static void ReacquireHardwareAfterResume()
    {
        TopLapRgbServer? server;
        KeyboardLayout? layout;
        TongfangProbeResult? previousProbe;
        int generation;
        lock (LifecycleGate)
        {
            if (!Initialized || _server == null || _layout == null || _lease == null || _reacquiring) return;
            _reacquiring = true;
            server = _server;
            layout = _layout;
            generation = _lifecycleGeneration;
            previousProbe = _probe;
            _probe = null;
            _keyboard = null;
            _pipeline = null;
        }
        TongfangProbeResult? probe = null;
        bool committed = false;
        try
        {
            server.DetachHardware();
            try { previousProbe?.Dispose(); } catch { }
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = true;
            Thread.Sleep(LegacyLightingQuiesceMs);
            probe = TongfangProbe.Probe(ec: new AcpiDriverEcReader());
            TongfangKeyboard? keyboard = null;
            TongfangOutputPipeline? pipeline = null;
            lock (LifecycleGate)
            {
                if (generation == _lifecycleGeneration && Initialized && ReferenceEquals(_server, server))
                {
                    if (probe.Keyboard != null)
                    {
                        keyboard = probe.Keyboard;
                        pipeline = new TongfangOutputPipeline(layout, probe.LedCapability, keyboard);
                    }
                    server.AttachHardware(keyboard, pipeline);
                    _probe = probe;
                    _keyboard = keyboard;
                    _pipeline = pipeline;
                    committed = true;
                }
            }
            if (!committed)
            {
                try { probe.Dispose(); } catch { }
                return;
            }
            if (keyboard != null)
            {
                Logger.WriteLine("[toplaprgb] 唤醒重连成功：固件 0x" + keyboard.FirmwareVersion.ToString("X2"));
            }
            else
            {
                MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false;
                Logger.WriteError("[toplaprgb] 唤醒重连未找到逐键键盘：" + probe.Detail);
            }
        }
        catch (Exception ex)
        {
            if (!committed)
            {
                try { probe?.Dispose(); } catch { }
                MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false;
            }
            Logger.WriteError("[toplaprgb] 唤醒重连异常：" + ex.GetType().Name + " " + ex.Message);
        }
        finally
        {
            lock (LifecycleGate)
            {
                if (generation == _lifecycleGeneration) _reacquiring = false;
            }
        }
    }

    private static async Task PersistStateAsync(LightingState state, CancellationToken token)
    {
        try
        {
            string statePath;
            string layoutId;
            HotkeyConfig? hotkeys;
            TopLapRgbServer? server;
            lock (LifecycleGate)
            {
                statePath = _statePath;
                layoutId = _layoutId;
                server = _server;
                hotkeys = _hotkeys;
            }
            // 以运行时当前热键配置为准，避免状态持久化用旧副本覆盖 /api/hotkeys 的修改。
            hotkeys = server?.Runtime.GetHotkeys() ?? hotkeys;
            await SaveGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                string? dir = Path.GetDirectoryName(statePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string json = HotkeyConfigJson.SerializeStateDocument(layoutId, state, hotkeys);
                string temp = statePath + ".tmp";
                await File.WriteAllTextAsync(temp, json, token).ConfigureAwait(false);
                File.Move(temp, statePath, overwrite: true);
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

    private static PersistedState? LoadPersistedState(string statePath)
    {
        try
        {
            if (!File.Exists(statePath)) return null;
            string json = File.ReadAllText(statePath);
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
