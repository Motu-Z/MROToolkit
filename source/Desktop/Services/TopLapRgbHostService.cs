using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using MROToolkit.Mode;
using TopLapRgb.Core;
using TopLapRgb.Drivers.Langtu;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Host;
using TopLapRgb.Platform.Windows;
using TopLapRgb.Platform.Windows.Hid;
using TopLapRgb.Platform.Windows.LampArray;

namespace MROToolkit.Desktop.Services;

/// <summary>MRT 宿主内的 TopLapRGB 协调器：设备互斥、真实信号注入、状态持久化与安全交接。</summary>
internal static class TopLapRgbHostService
{
    internal const string KeyboardLightingSourceKey = "keyboard_lighting_source";
    internal const int LegacyKeyboardLightingSource = 0;
    internal const int TopLapRgbKeyboardLightingSource = 1;
    internal const string DefaultLayoutId = TongfangDriverEntry.DefaultLayout;
    private const string StateFileName = "toplaprgb-state.json";
    private const int LegacyLightingQuiesceMs = 150;
    private const int ResumeRecoveryDelayMs = 1500;

    private static readonly SemaphoreSlim SaveGate = new(1, 1);
    private static readonly object LifecycleGate = new();

    private static TopLapRgbServer? _server;
    private static IDeviceDriverEntry[] _drivers = [];
    private static ILightingDevice? _device;
    private static readonly List<ILightingDevice> _devices = new();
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
    private static int _lifecycleGeneration;
    private static TaskCompletionSource<bool>? _initializationCompletion;
    private static long _lastBrightnessHotkeyTick;

    internal static bool Initialized { get; private set; }
    internal static bool OwnsKeyboard => _device != null;
    internal static bool OwnsAuxLighting { get; private set; }

    private static IDeviceDriverEntry[] CreateDrivers() =>
    [
        new TongfangDriverEntry(msg => Logger.WriteLine("[toplaprgb] " + msg)),
        new EcLogoDriverEntry(),
        new IteAuxDriverEntry(msg => Logger.WriteLine("[toplaprgb] " + msg)),
        new LampArrayDriverEntry(),
        new LangtuDriverEntry(),
    ];
    internal static bool IsKeyboardLightingTopLapRgbSelected =>
        MROToolkit.AppConfig.Get(KeyboardLightingSourceKey, LegacyKeyboardLightingSource) == TopLapRgbKeyboardLightingSource;
    internal static string StatusMessage { get; private set; } = "";
    internal static string? ConsoleUrl => _server?.Url;
    internal static event Action? StateChanged;

    private static void NotifyStateChanged()
    {
        try { StateChanged?.Invoke(); } catch { }
    }

    internal static bool PublishAcpiKey(int code, out int brightnessPercent)
    {
        brightnessPercent = -1;
        lock (LifecycleGate)
        {
            if (OwnsKeyboard && IsKeyboardLightingTopLapRgbSelected && _server != null
                && WpfBackend.UsesX15BrightnessCycle(code))
            {
                long now = Environment.TickCount64;
                if (now - _lastBrightnessHotkeyTick < 250)
                {
                    if (TryGetConsoleBrightnessPercent(out int currentPercent))
                    {
                        brightnessPercent = currentPercent;
                    }
                    return true;
                }
                _lastBrightnessHotkeyTick = now;
                try
                {
                    var runtime = _server.Runtime;
                    var state = runtime.GetStateSnapshot();
                    int current = (int)Math.Round(state.Brightness * 100);
                    int next = WpfBackend.NextX15BrightnessPercent(current);
                    state.Brightness = next / 100.0;
                    runtime.ApplyState(state);
                    brightnessPercent = next;
                    Logger.WriteError($"[toplaprgb] ACPI {code} brightness={current}% -> {next}%");
                }
                catch (Exception ex)
                {
                    Logger.WriteError("[toplaprgb] ACPI brightness failed: " + ex.Message);
                }
                return true;
            }
        }
        try { AcpiKeys.Publish(code); } catch { }
        return OwnsKeyboard && IsKeyboardLightingTopLapRgbSelected
            && (code is 177 or 178 or 185 or 193 || code is >= 59 and <= 63);
    }

    /// <summary>读取 TopLapRGB 运行时当前亮度百分比（供亮度热键 OSD 显示）。</summary>
    internal static bool TryGetConsoleBrightnessPercent(out int percent)
    {
        percent = -1;
        TopLapRgbServer? server = _server;
        if (server == null) return false;
        try
        {
            double brightness = Math.Clamp(server.Runtime.GetStateSnapshot().Brightness, 0.0, 1.0);
            percent = (int)Math.Round(brightness * 100);
            return true;
        }
        catch
        {
            return false;
        }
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
        IDeviceDriverEntry[]? openedDrivers = null;
        var openedDevices = new List<ILightingDevice>();
        ILightingDevice? device = null;
        RawInputKeyboard? rawInput = null;
        bool committed = false;
        try
        {
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false; MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = false;
            string statePath = Path.Combine(SettingsBackup.RoamingDirectory, StateFileName);
            var persisted = LoadPersistedState(statePath);
            var hotkeys = persisted?.Hotkeys?.Normalize() ?? HotkeyConfig.CreateDefault();
            var layout = TryLoadLayout(persisted?.LayoutId)
                ?? TryLoadDmiLayout()
                ?? TryLoadLayout(DefaultLayoutId)
                ?? TryLoadLayout("generic-ansi-104");
            if (layout == null)
            {
                lock (LifecycleGate)
                {
                    if (generation == _lifecycleGeneration)
                    {
                        StatusMessage = "未找到 TopLapRgb/layouts 布局文件";
                        _initializing = false;
                    }
                }
                Logger.WriteError("[toplaprgb] 初始化中止：" + StatusMessage);
                return;
            }
            power = new SystemPowerStatusMonitor();
            idle = new GlobalIdleMonitor();
            WasapiLoopbackAudioSource.TryCreate(out audio, out string? audioError);
            if (audio == null) Logger.WriteError("[toplaprgb] WASAPI 不可用：" + audioError);
            GdiScreenSampleSource.TryCreate(out screen, out string? screenError, 9, 4);
            if (screen == null) Logger.WriteError("[toplaprgb] 屏幕取色不可用：" + screenError);

            string leaseWarning = "";
            string statusMessage = "";
            bool aborted = false;
            lock (LifecycleGate)
            {
                if (generation != _lifecycleGeneration || !_initializing) aborted = true;
                else MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = true; MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = OwnsAuxLighting;
            }
            if (aborted)
            {
                DisposeDetachedResources(new DetachedResources
                {
                    Audio = audio,
                    Screen = screen,
                });
                return;
            }
            // 探测前先停旧灯效帧流并等待在途帧写完，避免握手 GetFeature 被旧流抢读。
            Thread.Sleep(LegacyLightingQuiesceMs);
            // 每次初始化独立枚举全部驱动：键盘、EC Logo、ITE 灯带/Logo、标准 LampArray 与外接键盘。
            openedDrivers = CreateDrivers();
            foreach (var entry in openedDrivers)
            {
                var candidates = new List<ILightingDevice>();
                entry.TryOpen(layout, candidates, out string entryDetail);
                if (candidates.Count == 0)
                {
                    if (entry is TongfangDriverEntry)
                    {
                        leaseWarning = entry.LeaseWarning ?? "";
                        statusMessage = entryDetail;
                    }
                    continue;
                }
                if (entry is TongfangDriverEntry)
                    device = candidates.FirstOrDefault(d => d is TongfangLightingDevice) ?? candidates[0];
                openedDevices.AddRange(candidates);
            }
            if (device == null)
            {
                // 无兼容硬件时恢复旧灯效，避免键盘无灯。
                MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false; MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = false;
                if (!string.IsNullOrEmpty(leaseWarning))
                    Logger.WriteError("[toplaprgb] 设备占用退避：" + leaseWarning);
            }

            string[] attachedKeys = openedDevices.Select(d => d.Key.Value).Distinct(StringComparer.Ordinal).ToArray();
            var document = HotkeyConfigJson.ReadStateDocument(statePath, msg => Logger.WriteError("[toplaprgb] " + msg), attachedKeys);
            if (document.Devices.Count == 0)
                document.Devices["default"] = new DeviceLightingState { LayoutId = layout.Id, Layers = DefaultState.Create().Layers };

            rawInput = new RawInputKeyboard(layout);
            if (!rawInput.Start()) Logger.WriteError("[toplaprgb] RawInput 不可用：" + rawInput.LastError);

            var telemetry = new MrtTelemetryProvider(power);
            IDeviceDriverEntry[] drivers = openedDrivers;
            static RuntimeDeviceOptions ToDeviceOptions(ILightingDevice? d, KeyboardLayout layout, string warning = "") => new()
            {
                Device = d,
                Layout = layout,
                Firmware = d?.Firmware,
                LeaseWarning = warning,
            };
            IReadOnlyList<RuntimeDeviceOptions> DiscoverDevices(string? path)
            {
                var known = new HashSet<string>(StringComparer.Ordinal);
                var currentServer = server;
                if (currentServer != null)
                    foreach (var view in currentServer.Runtime.GetDeviceViews())
                        if (view.Attached) known.Add(view.DeviceKey);
                var found = new List<RuntimeDeviceOptions>();
                foreach (var entry in drivers)
                {
                    if (entry is EcLogoDriverEntry) continue;
                    if (!string.IsNullOrEmpty(path) && !entry.InterfacePathFilter(path)) continue;
                    var candidates = new List<ILightingDevice>();
                    entry.TryOpen(layout, candidates, out _);
                    string warning = entry.LeaseWarning ?? "";
                    foreach (var candidate in candidates)
                    {
                        if (!known.Add(candidate.Key.Value))
                        {
                            try { candidate.Dispose(); } catch { }
                            continue;
                        }
                        lock (LifecycleGate)
                        {
                            _devices.RemoveAll(d => d.Key.Value == candidate.Key.Value);
                            _devices.Add(candidate);
                            if (entry is TongfangDriverEntry && candidate is TongfangLightingDevice && _device == null)
                                _device = candidate;
                        }
                        found.Add(ToDeviceOptions(candidate, layout, warning));
                    }
                }
                return found;
            }
            lock (LifecycleGate)
            {
                if (generation == _lifecycleGeneration && _initializing)
                {
                    _drivers = drivers;
                    _devices.Clear();
                    _devices.AddRange(openedDevices);
                    var deviceOptions = openedDevices.Select(d => ToDeviceOptions(d, layout, leaseWarning)).ToList();
                    if (deviceOptions.Count == 0)
                        deviceOptions.Add(ToDeviceOptions(null, layout, leaseWarning));
                    bool ownsAux = openedDevices.Any(d => d.Key.Value != device?.Key.Value);
                    OwnsAuxLighting = ownsAux;
                    MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = ownsAux;
                    server = new TopLapRgbServer(new TopLapRgbServerOptions
                    {
                        State = document,
                        Devices = deviceOptions,
                        InterfacePathFilter = path => drivers.Any(e => e.InterfacePathFilter(path)),
                        DeviceDiscoverer = DiscoverDevices,
                        PreferredPort = document.Global.PreferredPort,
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
                            string path;
                            lock (LifecycleGate)
                            {
                                if (generation == _lifecycleGeneration) _hotkeys = applied;
                                path = _statePath;
                            }
                            if (string.IsNullOrEmpty(path)) return;
                            SaveGate.Wait();
                            try
                            {
                                HotkeyConfigJson.WriteHotkeysToStateFile(path, applied, msg => Logger.WriteError("[toplaprgb] " + msg));
                            }
                            finally
                            {
                                SaveGate.Release();
                            }
                        },
                        HardwareRecoverer = failed =>
                        {
                            string failedKey = failed.Key.Value;
                            foreach (var entry in drivers)
                            {
                                var recovered = new List<ILightingDevice>();
                                if (!entry.TryOpen(layout, recovered, out string recoverDetail)) continue;
                                ILightingDevice? match = null;
                                foreach (var candidate in recovered)
                                {
                                    if (match == null && candidate.Key.Value == failedKey) match = candidate;
                                    else try { candidate.Dispose(); } catch { }
                                }
                                if (match == null) continue;
                                lock (LifecycleGate)
                                {
                                    _devices.RemoveAll(d => d.Key.Value == failedKey);
                                    _devices.Add(match);
                                    if (match is TongfangLightingDevice) _device = match;
                                }
                                return new HardwareRecoveryResult(match);
                            }
                            return null;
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
                    _device = device;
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
                    Devices = openedDevices,
                    Drivers = openedDrivers ?? [],
                    Device = device,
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
            if (OwnsKeyboard) SuspendLegacyHidKeyboard();
            NotifyStateChanged();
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
                Devices = openedDevices,
                Drivers = openedDrivers ?? [],
                Device = device,
            });
            lock (LifecycleGate)
            {
                if (generation == _lifecycleGeneration) _initializing = false;
            }
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false; MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = false;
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

    internal static async Task<bool> OpenFromKeyboardEditorAsync(Window owner)
    {
        if (!await Task.Run(SwitchToTopLapRgbAsync))
        {
            MessageBox.Show(owner, MROToolkit.Desktop.Resources.WpfStrings.KeyboardLightingSwitchToTopLapRgbFailed
                + " " + StatusMessage, "TopLapRGB", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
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
        bool openInAppWindow = _server.Runtime.GetStateSnapshot().OpenInAppWindow;
        if (!TopLapRgbConsoleLauncher.Open(url, openInAppWindow, msg => Logger.WriteError("[toplaprgb] " + msg)))
        {
            MessageBox.Show(owner, "无法自动打开控制台浏览器，请手动访问：\n" + url, "TopLapRGB",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal static void Shutdown()
    {
        DetachedResources detached;
        int generation;
        lock (LifecycleGate)
        {
            if (_server == null && _device == null && _devices.Count == 0 && !Initialized && !_initializing) return;
            generation = ++_lifecycleGeneration;
            _initializing = false;
            UnsubscribeEventsLocked();
            RemoveCrashHooks();
            Initialized = false;
            detached = DetachResourcesLocked();
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false; MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = false;
        }
        DisposeDetachedResources(detached);
        lock (LifecycleGate)
        {
            if (_lifecycleGeneration == generation) _hotkeys = null;
        }
        NotifyStateChanged();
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
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = true; MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = OwnsAuxLighting;
            SuspendLegacyHidKeyboard();
            MROToolkit.AppConfig.Set(KeyboardLightingSourceKey, TopLapRgbKeyboardLightingSource);
            MROToolkit.AppConfig.Flush();
            NotifyStateChanged();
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
            && !MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering
            && !MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting;
        if (!released)
        {
            Logger.WriteError("[toplaprgb] 切回 MRT 原生未确认交还完成，未更新键盘灯效来源");
            return false;
        }
        MROToolkit.AppConfig.Set(KeyboardLightingSourceKey, LegacyKeyboardLightingSource);
        MROToolkit.AppConfig.Flush();
        try { MROToolkit.Desktop.Services.WpfBackend.rgb?.ResumeAfterTopLapRgb(); }
        catch (Exception ex) { Logger.WriteError("[toplaprgb] 恢复 MRT HID 键盘失败：" + ex.GetType().Name + " " + ex.Message); }
        NotifyStateChanged();
        return true;
    }

    internal static void RollbackToLegacyKeyboardLighting()
    {
        try { Shutdown(); }
        catch (Exception ex) { Logger.WriteError("[toplaprgb] 回退清理异常：" + ex.GetType().Name + " " + ex.Message); }
        MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false; MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = false;
        MROToolkit.AppConfig.Set(KeyboardLightingSourceKey, LegacyKeyboardLightingSource);
        MROToolkit.AppConfig.Flush();
        NotifyStateChanged();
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
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false; MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = false;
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
            Devices = _devices.ToList(),
            Drivers = _drivers,
            Device = _device,
        };
        _server = null;
        _rawInput = null;
        _audio = null;
        _screen = null;
        _drivers = [];
        _devices.Clear();
        _device = null;
        OwnsAuxLighting = false;
        _layout = null;
        _power = null;
        _idle = null;
        return detached;
    }

    private static void DisposeDetachedResources(DetachedResources detached)
    {
        StopServerWithTimeout(detached.Server);
        foreach (var d in detached.Devices) TryEmergencyHandback(d);
        TryEmergencyHandback(detached.Device);
        try { detached.RawInput?.Dispose(); } catch { }
        try { detached.Audio?.Dispose(); } catch { }
        try { detached.Screen?.Dispose(); } catch { }
        foreach (var d in detached.Devices) try { d.Dispose(); } catch { }
        foreach (var entry in detached.Drivers) if (entry is IDisposable disposable) try { disposable.Dispose(); } catch { }
    }

    private sealed class DetachedResources
    {
        public TopLapRgbServer? Server;
        public RawInputKeyboard? RawInput;
        public WasapiLoopbackAudioSource? Audio;
        public GdiScreenSampleSource? Screen;
        public List<ILightingDevice> Devices = [];
        public IDeviceDriverEntry[] Drivers = [];
        public ILightingDevice? Device;
    }

    private static void OnSoftwareOutputChanged(bool active)
    {
        try
        {
            if (active)
            {
                MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = true; MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = OwnsAuxLighting;
                return;
            }
            // TopLapRGB 仍持有键盘灯或初始化期间，MRT 旧 HID 通道保持屏蔽；
            // 只有切回 MRT 原生（Shutdown 置回 false）之后才恢复。
            if (!Initialized && !_initializing && !IsKeyboardLightingTopLapRgbSelected)
                MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false; MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = false;
        }
        catch
        {
        }
    }

    private static void SuspendLegacyHidKeyboard()
    {
        try
        {
            MROToolkit.Desktop.Services.WpfBackend.rgb?.SuspendForTopLapRgb();
        }
        catch (Exception ex)
        {
            Logger.WriteError("[toplaprgb] 停止 MRT HID 键盘失败：" + ex.GetType().Name + " " + ex.Message);
        }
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
        ILightingDevice[] devices;
        lock (LifecycleGate) devices = _devices.ToArray();
        foreach (var d in devices) TryEmergencyHandback(d);
        try { MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false; MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = false; } catch { }
    }

    private static void TryEmergencyHandback(ILightingDevice? device)
    {
        try
        {
            if (device is { } current && (current.SoftwareStreaming || current.Faulted))
            {
                if (!current.HandBackToFirmware())
                    current.HandBackBestEffort();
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
        if (_device != null) return $"{_layoutId} · 逐键 HID · {_server?.Url}";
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
                await Task.Delay(ResumeRecoveryDelayMs).ConfigureAwait(false);
                TopLapRgbServer? server;
                lock (LifecycleGate) server = Initialized ? _server : null;
                if (server == null) return;
                try
                {
                    server.ResumeOutput();
                }
                catch (Exception ex)
                {
                    Logger.WriteError("[toplaprgb] 唤醒恢复异常：" + ex.Message);
                }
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

    private static async Task PersistStateAsync(LightingStateDocument document, CancellationToken token)
    {
        try
        {
            string statePath;
            HotkeyConfig? hotkeys;
            TopLapRgbServer? server;
            lock (LifecycleGate)
            {
                statePath = _statePath;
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
                string json = HotkeyConfigJson.SerializeStateDocument(document, hotkeys);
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
            string? layoutId = root.TryGetProperty("layoutId", out var layoutElement)
                && layoutElement.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(layoutElement.GetString())
                    ? layoutElement.GetString()
                    : null;
            var hotkeys = HotkeyConfigJson.ReadHotkeysFromElement(root, msg => Logger.WriteError("[toplaprgb] " + msg));
            return new PersistedState { LayoutId = layoutId, Hotkeys = hotkeys };
        }
        catch (Exception ex)
        {
            Logger.WriteError("[toplaprgb] 读取状态失败（使用默认值）：" + ex.GetType().Name + " " + ex.Message);
            return null;
        }
    }

    private static KeyboardLayout? TryLoadLayout(string? layoutId)
    {
        if (string.IsNullOrWhiteSpace(layoutId)) return null;
        string name = Path.GetFileName(layoutId);
        if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) name += ".json";
        string? path = FindLayoutPath(name);
        if (path == null) return null;
        try
        {
            return KeyboardLayout.LoadFile(path);
        }
        catch (Exception ex)
        {
            Logger.WriteError("[toplaprgb] 加载布局失败 " + name + "：" + ex.Message);
            return null;
        }
    }

    private static KeyboardLayout? TryLoadDmiLayout()
    {
        try
        {
            string? devicesPath = FindFile("devices.json");
            if (devicesPath == null) return null;
            string? board = SystemBoardInfo.ReadBoard();
            if (string.IsNullOrWhiteSpace(board)) return null;
            string? profile = DeviceLayoutMap.ResolveProfile(File.ReadAllText(devicesPath), board, name => FindLayoutPath(name) != null);
            if (profile == null) return null;
            var layout = TryLoadLayout(profile);
            if (layout != null) Logger.WriteLine($"[toplaprgb] DMI 主板 {board} 匹配 {profile}");
            return layout;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? FindLayoutPath(string name)
    {
        if (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) name += ".json";
        return FindFile(Path.Combine("layouts", name));
    }

    private static string? FindFile(string relativePath)
    {
        string bundled = Path.Combine(AppContext.BaseDirectory, TopLapRgbAssemblyProbe.FolderName, relativePath);
        if (File.Exists(bundled)) return bundled;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, relativePath);
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        return null;
    }

    private sealed class PersistedState
    {
        public string? LayoutId { get; set; }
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
