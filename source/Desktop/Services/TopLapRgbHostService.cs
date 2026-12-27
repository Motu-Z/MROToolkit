using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;
using MROToolkit.Mode;
using TopLapRgb.Core;
using TopLapRgb.Drivers.Langtu;
using TopLapRgb.Drivers.Tongfang;
using TopLapRgb.Host;
using TopLapRgb.Platform.Windows;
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
    private static IDeviceDriverEntry[] _drivers = Array.Empty<IDeviceDriverEntry>();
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
    private static Task? _pendingServerStop;
    private static long _lastBrightnessHotkeyTick;

    internal static bool Initialized { get; private set; }
    internal static bool OwnsKeyboard => _device != null;
    internal static bool OwnsAuxLighting { get; private set; }
    internal static bool OwnsLogoLight { get; private set; }
    internal static bool IsKeyboardLightingTopLapRgbSelected =>
        MROToolkit.AppConfig.Get(KeyboardLightingSourceKey, LegacyKeyboardLightingSource) == TopLapRgbKeyboardLightingSource;
    internal static string StatusMessage { get; private set; } = "";
    internal static string? ConsoleUrl => _server?.Url;
    internal static event Action? StateChanged;

    private static IDeviceDriverEntry[] CreateDrivers() =>
    [
        new TongfangDriverEntry(msg => Logger.WriteLine("[toplaprgb] " + msg)),
        new EcLogoDriverEntry(),
        new EcLightbarDriverEntry(),
        new EcSingleZoneKeyboardDriverEntry(),
        new IteAuxDriverEntry(msg => Logger.WriteLine("[toplaprgb] " + msg)),
        new LampArrayDriverEntry(),
        new LangtuDriverEntry(),
    ];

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
        if (!WaitForPendingServerStop(TimeSpan.FromSeconds(6)))
        {
            StatusMessage = "旧控制台尚未停止，请稍后重试。";
            Logger.WriteError("[toplaprgb] 初始化等待旧控制台停止超时");
            return;
        }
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
        IDeviceDriverEntry[] drivers = Array.Empty<IDeviceDriverEntry>();
        var openedDevices = new List<ILightingDevice>();
        ILightingDevice? device = null;
        RawInputKeyboard? rawInput = null;
        bool committed = false;
        try
        {
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false;
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = false;
            TongfangIdentityAliases.Register();
            string statePath = Path.Combine(SettingsBackup.RoamingDirectory, StateFileName);
            var initialDocument = HotkeyConfigJson.ReadStateDocument(statePath);
            string? persistedLayoutId = initialDocument.Devices.Values
                .Select(deviceState => deviceState.LayoutId)
                .FirstOrDefault(layoutId => !string.IsNullOrWhiteSpace(layoutId));
            var layout = TryLoadLayout(persistedLayoutId)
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
                else
                {
                    MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = true;
                    MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = true;
                }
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
            drivers = CreateDrivers();
            var deviceWarnings = new Dictionary<string, string>(StringComparer.Ordinal);
            var acpiKeys = new SortedSet<int>();
            foreach (IDeviceDriverEntry entry in drivers)
            {
                var candidates = new List<ILightingDevice>();
                bool opened = entry.TryOpen(ResolveDriverLayout(entry, layout), candidates, out string detail);
                string warning = entry.LeaseWarning ?? "";
                if (candidates.Count > 0)
                {
                    openedDevices.AddRange(candidates);
                    foreach (ILightingDevice candidate in candidates)
                        deviceWarnings[candidate.Key.Value] = warning;
                    foreach (int key in entry.KnownAcpiBrightnessKeys) acpiKeys.Add(key);
                    if (entry is TongfangDriverEntry)
                    {
                        device = candidates.FirstOrDefault(candidate => candidate is TongfangLightingDevice)
                            ?? candidates[0];
                    }
                }
                else if (entry is TongfangDriverEntry)
                {
                    leaseWarning = warning;
                    statusMessage = detail;
                }
                if (!opened && !string.IsNullOrEmpty(warning) && entry is not TongfangDriverEntry)
                {
                    Logger.WriteError("[toplaprgb] 辅助灯光退避：" + warning);
                }
            }
            if (device == null)
            {
                // 无兼容硬件时恢复旧灯效，避免键盘无灯。
                MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false;
                if (!string.IsNullOrEmpty(leaseWarning))
                    Logger.WriteError("[toplaprgb] 设备占用退避：" + leaseWarning);
            }

            string[] deviceKeys = openedDevices
                .Select(openedDevice => openedDevice.Key.Value)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            LightingStateDocument document = HotkeyConfigJson.ReadStateDocument(
                statePath,
                msg => Logger.WriteError("[toplaprgb] " + msg),
                deviceKeys);
            if (openedDevices.Count == 0 && document.Devices.Count == 0)
            {
                document.Devices["default"] = new DeviceLightingState
                {
                    LayoutId = layout.Id,
                    Layers = DefaultState.Create().Layers,
                };
            }
            foreach (ILightingDevice openedDevice in openedDevices)
            {
                string key = openedDevice.Key.Value;
                if (document.Devices.ContainsKey(key)) continue;
                document.Devices[key] = new DeviceLightingState
                {
                    LayoutId = SelectDeviceLayout(openedDevice, layout).Id,
                    Layers = DefaultState.Create().Layers,
                };
            }
            HotkeyConfig hotkeys = HotkeyConfigJson.ReadFromStateFile(
                statePath,
                msg => Logger.WriteError("[toplaprgb] " + msg)).Normalize();

            rawInput = new RawInputKeyboard(layout);
            if (!rawInput.Start()) Logger.WriteError("[toplaprgb] RawInput 不可用：" + rawInput.LastError);

            var telemetry = new MrtTelemetryProvider(power);
            var deviceOptions = openedDevices
                .Select(openedDevice => ToDeviceOptions(
                    openedDevice,
                    SelectDeviceLayout(openedDevice, layout),
                    deviceWarnings.TryGetValue(openedDevice.Key.Value, out string? deviceWarning)
                        ? deviceWarning
                        : ""))
                .ToList();
            if (deviceOptions.Count == 0)
            {
                deviceOptions.Add(ToDeviceOptions(null, layout, leaseWarning));
            }
            IReadOnlyList<RuntimeDeviceOptions> DiscoverDevices(string? path)
            {
                var known = new HashSet<string>(StringComparer.Ordinal);
                if (server != null)
                {
                    foreach (RuntimeDeviceView view in server.Runtime.GetDeviceViews())
                    {
                        if (view.Attached) known.Add(view.DeviceKey);
                    }
                }
                var found = new List<RuntimeDeviceOptions>();
                bool ownershipChanged = false;
                foreach (IDeviceDriverEntry entry in drivers)
                {
                    if (entry is EcLogoDriverEntry or EcLightbarDriverEntry or EcSingleZoneKeyboardDriverEntry) continue;
                    if (!string.IsNullOrEmpty(path) && !entry.InterfacePathFilter(path)) continue;
                    var candidates = new List<ILightingDevice>();
                    entry.TryOpen(ResolveDriverLayout(entry, layout), candidates, out _);
                    string warning = entry.LeaseWarning ?? "";
                    foreach (ILightingDevice candidate in candidates)
                    {
                        if (!known.Add(candidate.Key.Value))
                        {
                            try { candidate.Dispose(); } catch { }
                            continue;
                        }
                        bool accepted = false;
                        lock (LifecycleGate)
                        {
                            if (ReferenceEquals(_server, server))
                            {
                                _devices.RemoveAll(existing => string.Equals(
                                    existing.Key.Value, candidate.Key.Value, StringComparison.Ordinal));
                                _devices.Add(candidate);
                                if (candidate is TongfangLightingDevice)
                                {
                                    _device = candidate;
                                    MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = true;
                                }
                                if (IsAuxDevice(candidate))
                                {
                                    OwnsAuxLighting = true;
                                    MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = true;
                                    ownershipChanged = true;
                                }
                                if (IsLogoDevice(candidate))
                                {
                                    OwnsLogoLight = true;
                                    ownershipChanged = true;
                                }
                                accepted = true;
                            }
                        }
                        if (!accepted)
                        {
                            try { candidate.Dispose(); } catch { }
                            continue;
                        }
                        found.Add(ToDeviceOptions(candidate, SelectDeviceLayout(candidate, layout), warning));
                    }
                }
                if (ownershipChanged) NotifyStateChanged();
                return found;
            }
            lock (LifecycleGate)
            {
                if (generation == _lifecycleGeneration && _initializing)
                {
                    server = new TopLapRgbServer(new TopLapRgbServerOptions
                    {
                        State = document,
                        Devices = deviceOptions,
                        InterfacePathFilter = path => drivers.Any(entry => entry.InterfacePathFilter(path)),
                        DeviceDiscoverer = DiscoverDevices,
                        PreferredPort = document.Global.PreferredPort,
                        Audio = audio,
                        Screen = screen,
                        Telemetry = telemetry,
                        Power = power,
                        Idle = idle,
                        RawInput = rawInput,
                        AcpiKeyEvents = AcpiKeys,
                        AcpiKeys = acpiKeys.Count > 0 ? acpiKeys.ToArray() : null,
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
                            foreach (IDeviceDriverEntry entry in drivers)
                            {
                                var recoveredDevices = new List<ILightingDevice>();
                                entry.TryOpen(ResolveDriverLayout(entry, layout), recoveredDevices, out _);
                                ILightingDevice? recovered = null;
                                foreach (ILightingDevice candidate in recoveredDevices)
                                {
                                    if (recovered == null && string.Equals(
                                        candidate.Key.Value, failedKey, StringComparison.Ordinal))
                                    {
                                        recovered = candidate;
                                    }
                                    else
                                    {
                                        try { candidate.Dispose(); } catch { }
                                    }
                                }
                                if (recovered == null) continue;
                                bool accepted = false;
                                lock (LifecycleGate)
                                {
                                    if (ReferenceEquals(_server, server))
                                    {
                                        _devices.RemoveAll(existing => string.Equals(
                                            existing.Key.Value, failedKey, StringComparison.Ordinal));
                                        _devices.Add(recovered);
                                        if (recovered is TongfangLightingDevice) _device = recovered;
                                        if (IsAuxDevice(recovered))
                                        {
                                            OwnsAuxLighting = true;
                                            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = true;
                                        }
                                        if (IsLogoDevice(recovered))
                                        {
                                            OwnsLogoLight = true;
                                        }
                                        accepted = true;
                                    }
                                }
                                if (!accepted)
                                {
                                    try { recovered.Dispose(); } catch { }
                                    return null;
                                }
                                if (IsAuxDevice(recovered) || IsLogoDevice(recovered)) NotifyStateChanged();
                                return new HardwareRecoveryResult(recovered);
                            }
                            Logger.WriteError("[toplaprgb] 硬件恢复失败：" + failedKey);
                            return null;
                        },
                        StatePersistAsync = PersistStateAsync,
                        LogDirectory = Path.GetDirectoryName(Logger.logFile),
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
                    _drivers = drivers;
                    _devices.Clear();
                    _devices.AddRange(openedDevices);
                    _device = device;
                    OwnsAuxLighting = openedDevices.Any(IsAuxDevice);
                    OwnsLogoLight = openedDevices.Any(IsLogoDevice);
                    MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = device != null;
                    MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = OwnsAuxLighting;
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
                    Drivers = drivers,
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
                Drivers = drivers,
                Device = device,
            });
            lock (LifecycleGate)
            {
                if (generation == _lifecycleGeneration) _initializing = false;
            }
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false;
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = false;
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
        bool openInAppWindow = _server.Runtime.GetGlobalStateSnapshot().OpenInAppWindow;
        if (!TopLapRgbConsoleLauncher.Open(url, openInAppWindow, msg => Logger.WriteError("[toplaprgb] " + msg)))
        {
            MessageBox.Show(owner, "无法自动打开控制台浏览器，请手动访问：\n" + url, "TopLapRGB",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal static bool Shutdown()
    {
        if (!WaitForPendingServerStop(TimeSpan.FromSeconds(6)))
        {
            Logger.WriteError("[toplaprgb] 等待旧控制台停止超时");
            return false;
        }
        DetachedResources detached;
        int generation;
        lock (LifecycleGate)
        {
            if (_server == null && _device == null && _devices.Count == 0
                && _drivers.Length == 0 && !Initialized && !_initializing) return true;
            generation = ++_lifecycleGeneration;
            _initializing = false;
            UnsubscribeEventsLocked();
            RemoveCrashHooks();
            Initialized = false;
            detached = DetachResourcesLocked();
        }
        TopLapRgbConsoleLauncher.CloseOwnedWindows();
        bool stopped = DisposeDetachedResources(detached);
        if (stopped)
        {
            // 先停服务并完成固件交还，再放开 MRT 旧灯效通道的屏蔽。
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false;
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = false;
        }
        lock (LifecycleGate)
        {
            if (_lifecycleGeneration == generation) _hotkeys = null;
        }
        NotifyStateChanged();
        Logger.WriteLine(stopped
            ? "[toplaprgb] 宿主已停止并交还固件"
            : "[toplaprgb] 宿主后台停止中，暂不恢复旧灯效通道");
        return stopped;
    }

    internal static async Task<bool> SwitchToTopLapRgbAsync()
    {
        try
        {
            if (!(Initialized && OwnsKeyboard))
            {
                if (Initialized && !Shutdown())
                {
                    Logger.WriteError("[toplaprgb] 切换到 TopLapRGB 失败：旧宿主尚未停止");
                    return false;
                }
                await InitializeAsync().ConfigureAwait(false);
            }
            if (!Initialized || !OwnsKeyboard)
            {
                Logger.WriteError("[toplaprgb] 切换到 TopLapRGB 失败：" + (StatusMessage.Length > 0 ? StatusMessage : "未接管键盘"));
                RollbackToLegacyKeyboardLighting();
                return false;
            }
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = true;
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = OwnsAuxLighting;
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
            if (!await Task.Run(Shutdown).ConfigureAwait(false))
            {
                Logger.WriteError("[toplaprgb] 切回 MRT 原生失败：宿主尚未完成停止");
                return false;
            }
        }
        catch (Exception ex)
        {
            Logger.WriteError("[toplaprgb] 切回 MRT 原生异常：" + ex.GetType().Name + " " + ex.Message);
        }
        bool released = !OwnsKeyboard && !OwnsAuxLighting && !Initialized
            && !MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering
            && !MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting;
        if (!released)
        {
            Logger.WriteError("[toplaprgb] 切回 MRT 原生未确认交还完成，未更新键盘灯效来源");
            return false;
        }
        MROToolkit.AppConfig.Set(KeyboardLightingSourceKey, LegacyKeyboardLightingSource);
        MROToolkit.AppConfig.Flush();
        await ResumeNativeKeyboardLightingAsync().ConfigureAwait(false);
        NotifyStateChanged();
        return true;
    }

    /// <summary>
    /// 切回 MRT 原生控制时清掉 TopLapRGB 交还固件后留下的灯效。
    /// <para>接管前 MRT 正在跑灯效 ⇒ 恢复原帧流；没有可恢复的灯效（启动即由 TopLapRGB 接管等）
    /// ⇒ 按 MRT 保存的键盘灯设置重新下发。</para>
    /// </summary>
    private static async Task ResumeNativeKeyboardLightingAsync()
    {
        bool resumed = false;
        try { resumed = MROToolkit.Desktop.Services.WpfBackend.rgb?.ResumeAfterTopLapRgb() ?? false; }
        catch (Exception ex) { Logger.WriteError("[toplaprgb] 恢复 MRT HID 键盘失败：" + ex.GetType().Name + " " + ex.Message); }
        if (resumed) return;
        try
        {
            MROToolkit.Hardware.MechrevoHw? hw = WpfBackend.Hw;
            if (hw != null)
            {
                await LightingStartupRestore.RestoreKeyboardAsync(hw).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Logger.WriteError("[toplaprgb] 切回 MRT 原生后恢复键盘灯设置异常：" + ex.GetType().Name + " " + ex.Message);
        }
    }

    internal static void RollbackToLegacyKeyboardLighting()
    {
        try
        {
            if (!Shutdown())
            {
                Logger.WriteError("[toplaprgb] 回退清理未完成，暂不恢复 MRT 原生灯效");
                return;
            }
        }
        catch (Exception ex) { Logger.WriteError("[toplaprgb] 回退清理异常：" + ex.GetType().Name + " " + ex.Message); }
        MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false;
        MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = false;
        MROToolkit.AppConfig.Set(KeyboardLightingSourceKey, LegacyKeyboardLightingSource);
        MROToolkit.AppConfig.Flush();
        try { MROToolkit.Desktop.Services.WpfBackend.rgb?.ResumeAfterTopLapRgb(); }
        catch (Exception ex) { Logger.WriteError("[toplaprgb] 回退后恢复 MRT HID 键盘失败：" + ex.GetType().Name + " " + ex.Message); }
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
        }
        bool stopped = DisposeDetachedResources(detached);
        if (stopped)
        {
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false;
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = false;
        }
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
        _drivers = Array.Empty<IDeviceDriverEntry>();
        _devices.Clear();
        _device = null;
        OwnsAuxLighting = false;
        OwnsLogoLight = false;
        _layout = null;
        _power = null;
        _idle = null;
        return detached;
    }

    private static bool DisposeDetachedResources(DetachedResources detached)
    {
        if (detached.Server != null)
        {
            try
            {
                detached.Server.SuspendOutput();
            }
            catch (Exception ex)
            {
                Logger.WriteError("[toplaprgb] 停止硬件输出异常：" + ex.Message);
            }
            Task stopTask;
            try
            {
                stopTask = Task.Run(() => detached.Server.StopAsync());
            }
            catch (Exception ex)
            {
                Logger.WriteError("[toplaprgb] 启动控制台停止任务失败：" + ex.Message);
                return false;
            }
            try
            {
                if (stopTask.Wait(TimeSpan.FromSeconds(6)))
                {
                    DisposeDetachedAfterServer(detached);
                    return true;
                }
            }
            catch (Exception ex)
            {
                Logger.WriteError("[toplaprgb] 停止控制台异常：" + ex.GetType().Name + " " + ex.Message);
            }
            Logger.WriteError("[toplaprgb] 停止控制台超时，等待后台线程退出后释放设备");
            Task? cleanupTask = null;
            cleanupTask = stopTask.ContinueWith(task =>
            {
                if (task.IsFaulted)
                {
                    Logger.WriteError("[toplaprgb] 控制台后台停止异常："
                        + task.Exception?.GetBaseException().Message);
                }
                DisposeDetachedAfterServer(detached);
                lock (LifecycleGate)
                {
                    if (ReferenceEquals(_pendingServerStop, cleanupTask)) _pendingServerStop = null;
                }
            }, TaskScheduler.Default);
            lock (LifecycleGate) _pendingServerStop = cleanupTask;
            return false;
        }
        DisposeDetachedAfterServer(detached);
        return true;
    }

    private static bool WaitForPendingServerStop(TimeSpan timeout)
    {
        Task? pending;
        lock (LifecycleGate) pending = _pendingServerStop;
        if (pending == null || pending.IsCompleted) return true;
        try
        {
            return pending.Wait(timeout);
        }
        catch
        {
            return true;
        }
    }

    private static void DisposeDetachedAfterServer(DetachedResources detached)
    {
        foreach (ILightingDevice device in detached.Devices)
            TryEmergencyHandback(device);
        TryEmergencyHandback(detached.Device);
        try { detached.RawInput?.Dispose(); } catch { }
        try { detached.Audio?.Dispose(); } catch { }
        try { detached.Screen?.Dispose(); } catch { }
        foreach (ILightingDevice device in detached.Devices)
        {
            try { device.Dispose(); } catch { }
        }
        if (detached.Device != null && !detached.Devices.Any(device => ReferenceEquals(device, detached.Device)))
        {
            try { detached.Device.Dispose(); } catch { }
        }
        foreach (IDeviceDriverEntry driver in detached.Drivers)
        {
            if (driver is IDisposable disposable)
            {
                try { disposable.Dispose(); } catch { }
            }
        }
    }

    private sealed class DetachedResources
    {
        public TopLapRgbServer? Server;
        public RawInputKeyboard? RawInput;
        public WasapiLoopbackAudioSource? Audio;
        public GdiScreenSampleSource? Screen;
        public List<ILightingDevice> Devices = new();
        public IDeviceDriverEntry[] Drivers = Array.Empty<IDeviceDriverEntry>();
        public ILightingDevice? Device;
    }

    private static bool IsAuxDevice(ILightingDevice device) =>
        device.Capabilities.FormFactor != DeviceFormFactor.Keyboard;

    private static bool IsLogoDevice(ILightingDevice device) =>
        device.Capabilities.FormFactor == DeviceFormFactor.Logo;

    private static KeyboardLayout ResolveDriverLayout(IDeviceDriverEntry driver, KeyboardLayout baseLayout) =>
        driver is LangtuDriverEntry
            ? TryLoadLayout(LangtuDriverEntry.LayoutId) ?? baseLayout
            : baseLayout;

    private static KeyboardLayout SelectDeviceLayout(ILightingDevice device, KeyboardLayout baseLayout)
    {
        if (device.DriverId == LangtuLightingDevice.Id)
            return TryLoadLayout(LangtuDriverEntry.LayoutId) ?? baseLayout;
        DeviceCapabilities capabilities = device.Capabilities;
        if (capabilities.ZoneCount <= 0) return baseLayout;
        if (capabilities.FormFactor == DeviceFormFactor.LampArray)
        {
            return KeyboardLayout.CreateLinearZones(
                $"lamp-array-{capabilities.ZoneCount}",
                $"LampArray ({capabilities.ZoneCount})",
                capabilities.ZoneCount);
        }
        if (capabilities.FormFactor is DeviceFormFactor.Logo or DeviceFormFactor.LightBar)
        {
            string kind = capabilities.FormFactor == DeviceFormFactor.Logo ? "logo" : "lightbar";
            string label = capabilities.FormFactor == DeviceFormFactor.Logo
                ? "Logo"
                : $"LightBar ({capabilities.ZoneCount})";
            return KeyboardLayout.CreateLinearZones(
                $"ec-{kind}-{capabilities.ZoneCount}",
                label,
                capabilities.ZoneCount);
        }
        return baseLayout;
    }

    private static RuntimeDeviceOptions ToDeviceOptions(
        ILightingDevice? device,
        KeyboardLayout layout,
        string leaseWarning = "") => new()
    {
        Device = device,
        Layout = layout,
        Firmware = device?.Firmware,
        LeaseWarning = leaseWarning,
    };

    private static void OnSoftwareOutputChanged(bool active)
    {
        try
        {
            if (active)
            {
                if (_device != null)
                    MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = true;
                if (OwnsAuxLighting)
                    MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = true;
                return;
            }
            // TopLapRGB 仍持有设备或初始化期间，MRT 旧灯效通道保持屏蔽；
            // 只有切回 MRT 原生并完成交还之后才恢复。
            if (!Initialized && !_initializing && !IsKeyboardLightingTopLapRgbSelected)
            {
                MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false;
                MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = false;
            }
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
        TopLapRgbConsoleLauncher.CloseOwnedWindows();
        TryEmergencyHandback();
        ClearLegacyLightingGates();
    }

    private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        TopLapRgbConsoleLauncher.CloseOwnedWindows();
        TryEmergencyHandback();
        ClearLegacyLightingGates();
    }

    private static void TryEmergencyHandback()
    {
        ILightingDevice[] devices;
        ILightingDevice? device;
        lock (LifecycleGate)
        {
            devices = _devices.ToArray();
            device = _device;
        }
        foreach (ILightingDevice current in devices)
            TryEmergencyHandback(current);
        if (device != null && !devices.Any(current => ReferenceEquals(current, device)))
            TryEmergencyHandback(device);
    }

    private static void ClearLegacyLightingGates()
    {
        try
        {
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyKeyboardRendering = false;
            MROToolkit.Hardware.LegacyLightingGate.DisableLegacyAuxLighting = false;
        }
        catch
        {
        }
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

    private static async Task PersistStateAsync(LightingStateDocument state, CancellationToken token)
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
                HotkeyConfigJson.WriteStateFile(statePath, state, hotkeys);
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
