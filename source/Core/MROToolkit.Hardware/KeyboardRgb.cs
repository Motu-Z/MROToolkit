using MROToolkit.Contracts;
using MROToolkit.Hardware.KeyboardWelcome;
using MROToolkit.Helpers;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MROToolkit.Hardware;

public class KeyboardRgb : IDisposable
{
	/// <summary>⭐ 2026-10-19（同方单键 RGB 开机闪烁诊断）：进程启动时刻（只在前 15s 打 HID 时序日志）✅。</summary>
	private static readonly long BootTick = Environment.TickCount64;

	private record KeyEntry(string Name, int Offset, int Row, int Col)
	{
		internal double X { get; } = ComputeKeyX(Name, Row, Col);
		internal double Y { get; } = ComputeKeyY(Name, Row);
	}

	private enum ConnectOutcome
	{
		Success,
		NoDevice,
		Failed
	}

	public const int BufSize = 512;

	private const int VendorId = 1165;

	private const int ProductId = 24587;

	private const int OffsetShiftLeft = 5;

	private const int OffsetShiftLeftAux = 29;

	private const int OffsetEnter = 349;

	private const int OffsetEnterAux = 345;

	private static readonly KeyEntry[] Keymap = new KeyEntry[102]
	{
		new KeyEntry("Esc", 21, 0, 0),
		new KeyEntry("F1", 45, 0, 1),
		new KeyEntry("F2", 69, 0, 2),
		new KeyEntry("F3", 93, 0, 3),
		new KeyEntry("F4", 117, 0, 4),
		new KeyEntry("F5", 141, 0, 5),
		new KeyEntry("F6", 165, 0, 6),
		new KeyEntry("F7", 189, 0, 7),
		new KeyEntry("F8", 213, 0, 8),
		new KeyEntry("F9", 237, 0, 9),
		new KeyEntry("F10", 261, 0, 10),
		new KeyEntry("F11", 285, 0, 11),
		new KeyEntry("F12", 309, 0, 12),
		new KeyEntry("FnLockCam", 333, 0, 13),
		new KeyEntry("PrtSc", 357, 0, 14),
		new KeyEntry("Del", 381, 0, 15),
		new KeyEntry("Home", 405, 0, 16),
		new KeyEntry("PgUp", 429, 0, 17),
		new KeyEntry("PgDn", 453, 0, 18),
		new KeyEntry("End", 477, 0, 19),
		new KeyEntry("Grave", 17, 1, 0),
		new KeyEntry("1", 41, 1, 1),
		new KeyEntry("2", 65, 1, 2),
		new KeyEntry("3", 89, 1, 3),
		new KeyEntry("4", 113, 1, 4),
		new KeyEntry("5", 137, 1, 5),
		new KeyEntry("6", 161, 1, 6),
		new KeyEntry("7", 185, 1, 7),
		new KeyEntry("8", 209, 1, 8),
		new KeyEntry("9", 233, 1, 9),
		new KeyEntry("0", 257, 1, 10),
		new KeyEntry("Minus", 281, 1, 11),
		new KeyEntry("Equals", 305, 1, 12),
		new KeyEntry("Backspace", 353, 1, 13),
		new KeyEntry("NumLock", 377, 1, 14),
		new KeyEntry("NumpadDiv", 401, 1, 15),
		new KeyEntry("NumpadMul", 425, 1, 16),
		new KeyEntry("NumpadMinus", 449, 1, 17),
		new KeyEntry("Tab", 13, 2, 0),
		new KeyEntry("Q", 61, 2, 1),
		new KeyEntry("W", 85, 2, 2),
		new KeyEntry("E", 109, 2, 3),
		new KeyEntry("R", 133, 2, 4),
		new KeyEntry("T", 157, 2, 5),
		new KeyEntry("Y", 181, 2, 6),
		new KeyEntry("U", 205, 2, 7),
		new KeyEntry("I", 229, 2, 8),
		new KeyEntry("O", 253, 2, 9),
		new KeyEntry("P", 277, 2, 10),
		new KeyEntry("BracketL", 301, 2, 11),
		new KeyEntry("BracketR", 325, 2, 12),
		new KeyEntry("Enter", 349, 2, 13),
		new KeyEntry("Numpad7", 373, 2, 14),
		new KeyEntry("Numpad8", 397, 2, 15),
		new KeyEntry("Numpad9", 421, 2, 16),
		new KeyEntry("NumpadPlus", 445, 2, 17),
		new KeyEntry("CapsLock", 9, 3, 0),
		new KeyEntry("A", 57, 3, 1),
		new KeyEntry("S", 81, 3, 2),
		new KeyEntry("D", 105, 3, 3),
		new KeyEntry("F", 129, 3, 4),
		new KeyEntry("G", 153, 3, 5),
		new KeyEntry("H", 177, 3, 6),
		new KeyEntry("J", 201, 3, 7),
		new KeyEntry("K", 225, 3, 8),
		new KeyEntry("L", 249, 3, 9),
		new KeyEntry("Semicolon", 273, 3, 10),
		new KeyEntry("Quote", 297, 3, 11),
		new KeyEntry("Backslash", 321, 3, 12),
		new KeyEntry("Numpad4", 369, 3, 13),
		new KeyEntry("Numpad5", 393, 3, 14),
		new KeyEntry("Numpad6", 417, 3, 15),
		new KeyEntry("ShiftL", 5, 4, 0),
		new KeyEntry("ISO_Backslash", 53, 4, 1),
		new KeyEntry("Z", 77, 4, 2),
		new KeyEntry("X", 101, 4, 3),
		new KeyEntry("C", 125, 4, 4),
		new KeyEntry("V", 149, 4, 5),
		new KeyEntry("B", 173, 4, 6),
		new KeyEntry("N", 197, 4, 7),
		new KeyEntry("M", 221, 4, 8),
		new KeyEntry("Comma", 245, 4, 9),
		new KeyEntry("Period", 269, 4, 10),
		new KeyEntry("Slash", 293, 4, 11),
		new KeyEntry("ShiftR", 341, 4, 12),
		new KeyEntry("Numpad1", 365, 4, 13),
		new KeyEntry("Numpad2", 389, 4, 14),
		new KeyEntry("Numpad3", 413, 4, 15),
		new KeyEntry("NumpadEnter", 437, 4, 16),
		new KeyEntry("CtrlL", 1, 5, 0),
		new KeyEntry("Fn", 49, 5, 1),
		new KeyEntry("Windows", 73, 5, 2),
		new KeyEntry("AltL", 97, 5, 3),
		new KeyEntry("Space", 169, 5, 4),
		new KeyEntry("AltGr", 241, 5, 5),
		new KeyEntry("CopilotKey", 289, 5, 6),
		new KeyEntry("ArrowUp", 337, 5, 7),
		new KeyEntry("Numpad0", 385, 5, 8),
		new KeyEntry("NumpadDecimal", 409, 5, 9),
		new KeyEntry("ArrowLeft", 313, 6, 6),
		new KeyEntry("ArrowDown", 433, 6, 7),
		new KeyEntry("ArrowRight", 361, 6, 8)
	};

	public const int ModeBreath = 0;

	public const int ModeWave = 1;

	public const int ModeSparkle = 2;

	public const int ModeReactive = 3;

	public const int ModeWheel = 4;

	public const int ModeLightning = 5;

	public const int ModeFlame = 6;

	public const int ModeRain = 7;

	public const int ModeMatrix = 8;

	public const int ModeStatic = 9;

	public const int ModeColorfulRipple = 10;

	public const int ModeAudioReactive = 11;

	public const int ModeLocalWave = 18;

	public const int ModeLocalRipple = 19;

	public const int ModeMarquee = 20;

	public const int ModeAurora = 21;

	public const int ModeDawn = 22;

	public const int ModeRandomDot = 23;

	public const int ModeFullRainbow = 29;

	public const int ModeTouchRipple = 30;

	public const int ModeQuicksand = 36;

	public const int ModeCurrent = 39;

	public const int ModeTouchCurrent = 42;

	public const int ModeScreenAmbient = 43;

	private HidDeviceWin? _stream;

	private readonly object _lock = new object();

	private Thread? _effectThread;

	private volatile bool _stop;

	private volatile int _activeMode = -1;

	/// <summary>热切换请求：非负表示在跑的帧线程应在当前帧后切到该效果，线程不重启。</summary>
	private int _pendingMode = -1;

	private int _generation;

	private int _customModeReinitCount;

	private readonly object _startLock = new object();
	private readonly object _firmwareWriteGate = new();
	private volatile bool _firmwareWriting;
	private volatile bool _ending;
	private bool _handedBackToFirmware;
	// -1 是明确停帧，null 表示写入期间没有新的帧流请求。受 _startLock 保护。
	private int? _deferredFirmwareMode;

	private readonly object _configLock = new object();

	private Timer? _configSaveTimer;

	private readonly string? _configPathOverride;

	internal Func<bool>? ReconnectProbe;

	internal Func<HidDeviceWin?>? ResolveDeviceProbe;

	private readonly object _reconnectLock = new object();

	private volatile bool _reconnecting;

	private volatile bool _disposed;

	private long _reconnectStartedTicks;

	private const int ReconnectTimeoutMs = 3000;

	public volatile int Brightness = 100;

	/// <summary>
	/// 2026-10-12（本机原话「亮度是0，所以打开关闭没有变化，把亮度拉高就好了」）：**上一次非 0 的亮度**
	/// （`brightness=` 这个既有配置键的历史值；见 <see cref="MROToolkit.Hardware.LightingState.NormalizeKeyboardBrightness" />）。
	/// <para>用途：亮度被（GCU 回读 / 固件接管）压成 0 时抬回**用户自己选过的值**。⛔ 只认 <c>1..100</c>，
	/// <c>0</c>（坏读数）与 <c>-1</c>（未知）都⛔ 不 latch。</para>
	/// </summary>
	private volatile int _kbLastNonZeroBrightness = MROToolkit.Hardware.LightingState.NoKeyboardBrightnessHistory;

	/// <summary>上一次非 0 的亮度（<c>1..100</c>；无历史 = <c>-1</c>）。</summary>
	public int KbLastNonZeroBrightness => _kbLastNonZeroBrightness;

	/// <summary>
	/// 2026-10-12：把一条亮度读数 latch 成"上一次非 0 的亮度"。⛔ 非 <c>1..100</c> 一律忽略（幂等）。
	/// </summary>
	public void LatchLastNonZeroBrightness(int brightness)
	{
		if (LightingState.ShouldLatchLastNonZeroBrightness(brightness))
		{
			_kbLastNonZeroBrightness = brightness;
		}
	}

	/// <summary>
	/// 2026-10-12（亮度 0 归一化）：把 <see cref="Brightness" /> 抬到"看得见"的值。
	/// <para>语义全部收在 <see cref="LightingState.NormalizeKeyboardBrightness" />（真值表可离线断言）：
	/// 有效电源不 On ⇒ 不动；单分区机型（<paramref name="brightnessZeroIsOff" />）⇒ 不动；
	/// 亮度 ≥ 1 ⇒ 不动；亮度 = 0 ⇒ 抬回上一次非 0 的亮度（没历史则 50%）。</para>
	/// ⛔ 不改 <c>KbPowerOn</c> / ⛔ 不碰 <c>KbPowerExplicitOff</c> / ⛔ 不发任何硬件命令（调用方决定怎么发）。
	/// </summary>
	/// <returns>原本的亮度（调用方据此判断"到底改了没有"）。</returns>
	public int NormalizeBrightness(int lastNonZeroBrightness, bool effectivePowerOn, bool brightnessZeroIsOff)
	{
		int num = Brightness;
		int num2 = LightingState.NormalizeKeyboardBrightness(effectivePowerOn, num, lastNonZeroBrightness, brightnessZeroIsOff);
		if (num2 != num)
		{
			Brightness = num2;
			Logger.WriteLine($"键盘灯亮度 0 归一化：{num}% -> {num2}%（电源有效为 On；历史非 0 亮度={lastNonZeroBrightness}）");
		}
		return num;
	}

	public volatile int TargetFps = 15;

	public int CloseTimerMinutes;

	public int KbHidMode = 1;
	public int FirmwareSpeed = 5;
	public bool FirmwareReverse;
	private byte? _lightingFirmware;
	internal byte? LightingFirmware => IsConnected ? _lightingFirmware : null;
	private bool _firmwarePlayback;

	private void IdentifyLightingFirmware(HidDeviceWin device)
	{
		_lightingFirmware = null;
		_firmwarePlayback = false;
		if (KeyboardWelcomeProtocol.Exclusion(device.VendorID, device.ProductID, device.UsagePage,
			device.Usage, device.FeatureReportLength) != null) return;
		try { _lightingFirmware = KeyboardWelcomeProtocol.VerifyOpenKeyboard(device, message => Logger.WriteLine(message)); }
		catch (Exception ex) { Logger.WriteLine("[hid-fx] " + ex.Message); }
	}

	private bool PlayFirmware(int mode, bool persist = false)
	{
		if (_stream == null || _reconnecting || !LightingFirmware.HasValue) return false;
		if (!HidStreamerEffects.IsFirmwareAllowed(mode, LightingFirmware))
		{
			Logger.WriteError($"[hid-fx] 固件效果不可用 mode={mode}");
			return false;
		}
		try
		{
			FirmwareFrameSet set = BuildLiveFirmwareSet(mode, persist);
			int written = set.WriteTo(_stream.SetFeature, _stream.Write, detail => Logger.WriteError("[hid-fx] " + detail));
			if (written != set.Writes.Count) return false;
			byte[] frame = set.EffectFrame;
			byte[]? applied = KeyboardWelcomeProtocol.ReadLighting(_stream, Logger.WriteError, "固件效果");
			Logger.WriteError($"[hid-fx] 固件效果 mode={mode} 下发={frame[3]} 方向=0x{frame[7]:X2} 保存={(persist ? 1 : 0)} 回读={(applied == null ? "无效" : applied[3].ToString())}");
			_firmwarePlayback = true;
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteError("[hid-fx] " + ex.Message);
			return false;
		}
	}

	private FirmwareFrameSet BuildLiveFirmwareSet(int mode, bool persist)
	{
		Color[] colors = EffectRegistry.ColorOf(mode) switch
		{
			EffectColorBehavior.Single => new[] { StaticColor },
			EffectColorBehavior.Palette7 => FirmwareColors,
			_ => Array.Empty<Color>()
		};
		int direction = HidStreamerEffects.DirectionFromReverse(mode, FirmwareReverse);
		return FirmwareFrameSet.Build(mode, LightingFirmware, Brightness, FirmwareSpeed, direction, colors, persist);
	}

	/// <summary>多色固件效果（极光/电竞）的七个色槽；应用内下发与存档共用。</summary>
	public Color[] FirmwareColors = (Color[])FirmwareArchive.DefaultColors.Clone();

	private int _archiveMode;
	private int _archiveSpeed = 5;
	private int _archiveLight = 50;
	private int _archiveDirection;
	private bool _archiveDirectionLoaded;
	private bool _archiveLegacyReverse;
	private readonly Color[] _archiveColors = (Color[])FirmwareArchive.DefaultColors.Clone();

	/// <summary>存档的固件灯效；没有存档返回 null。</summary>
	public FirmwareArchive? Archive => _archiveMode > 0
		? new FirmwareArchive
		{
			Mode = _archiveMode,
			Speed = _archiveSpeed,
			Brightness = _archiveLight,
			Direction = _archiveDirection,
			Colors = (Color[])_archiveColors.Clone()
		}
		: null;

	private bool WriteArchiveSet(HidDeviceWin stream, FirmwareFrameSet set, string action)
	{
		int written = set.WriteTo(stream.SetFeature, stream.Write, detail => Logger.WriteError("[kb-archive] " + detail));
		_firmwarePlayback = true;
		Logger.WriteError($"[kb-archive] {action} mode={set.Mode} 保存={(set.Persist ? 1 : 0)} 帧 {written}/{set.Writes.Count}");
		return written == set.Writes.Count;
	}

	/// <summary>把一套固件灯效写进键盘闪存（保存位=1），写完立刻顶回当前播放帧。</summary>
	public bool SaveArchive(FirmwareArchive archive)
	{
		FirmwareArchive? valid = FirmwareArchive.Resolve(archive, _lightingFirmware);
		if (valid == null)
		{
			Logger.WriteError("[kb-archive] 拒绝保存：灯效不可用或参数无效");
			return false;
		}
		FirmwareFrameSet set = FirmwareFrameSet.Build(valid.Mode, _lightingFirmware, valid.Brightness, valid.Speed,
			valid.Direction, valid.Colors, persist: true);
		bool sent = RunFirmwareSession(stream => WriteArchiveSet(stream, set, "保存"), resumePreviousMode: true, holdMs: 0);
		if (!sent) return false;
		_archiveMode = valid.Mode;
		_archiveSpeed = valid.Speed;
		_archiveLight = valid.Brightness;
		_archiveDirection = valid.Direction;
		Array.Copy(valid.Colors, _archiveColors, Math.Min(valid.Colors.Length, _archiveColors.Length));
		SaveConfig();
		return true;
	}

	/// <summary>在键盘上试播一套固件灯效（不写闪存），播完切回当前效果。</summary>
	public bool PreviewArchive(FirmwareArchive archive, int seconds = 3)
	{
		FirmwareArchive? valid = FirmwareArchive.Resolve(archive, _lightingFirmware);
		if (valid == null)
		{
			Logger.WriteError("[kb-archive] 拒绝预览：灯效不可用或参数无效");
			return false;
		}
		FirmwareFrameSet set = FirmwareFrameSet.Build(valid.Mode, _lightingFirmware, valid.Brightness, valid.Speed,
			valid.Direction, valid.Colors, persist: false);
		return RunFirmwareSession(stream => WriteArchiveSet(stream, set, "预览"), resumePreviousMode: true,
			holdMs: Math.Clamp(seconds, 1, 10) * 1000);
	}

	/// <summary>丢掉本机存档记录；键盘闪存里那份要靠下一次保存覆盖。</summary>
	public void ClearArchive()
	{
		_archiveMode = 0;
		SaveConfig();
	}

	/// <summary>回读键盘当前固件灯效（0x88）：效果码、速度档、亮度、方向字节；读不到返回 null。</summary>
	public (int Effect, int Speed, int Brightness, int Direction)? ReadStoredFirmware()
	{
		byte[]? read = null;
		bool ok = RunFirmwareSession(stream =>
		{
			read = KeyboardWelcomeProtocol.ReadLighting(stream, Logger.WriteError, "灯效存档");
			return read != null;
		}, resumePreviousMode: true, holdMs: 0);
		if (!ok || read == null || read.Length < 8) return null;
		return (read[3], HidStreamerEffects.SpeedFromByte(read[4]), HidStreamerEffects.BrightnessFromByte(read[5]), read[7]);
	}

	/// <summary>true=允许外接键盘触发按键类效果；false=只认内置键盘。</summary>
	public volatile bool UseGlobalInput = true;

	/// <summary>内置键盘按键状态提供者；由 UI 层原始输入监听注入。</summary>
	public static Func<int, bool>? BuiltInKeyDownProvider;

	private bool _kbPowerOn = true;

	/// <summary>
	/// 2026-10-12（键盘灯「有时候控制不了」根因①：门控背离）：用户是否**明确把键盘灯关掉过**
	/// （UI 开关拨到关 / 亮度拨到 0 / rgb.cfg 里明确写着 <c>kbPower=0</c>）。
	/// <para>
	/// 它是 <see cref="MROToolkit.Hardware.LightingState.ResolveEffectiveKbPower"/> 的
	/// 「硬件不能赢」那一票 —— 这一条正是"用户明确关灯仍然生效"的保证。
	/// ⚠️ **但它只在硬件/GCU 也报 Off 时才算数**（2026-10-12 用户拍板「键盘灯光也修复」）：
	/// 硬件报 On 而它还留着，说明这个标记**陈旧**（本机后来用 Fn 把灯点亮了 / 硬件自己开了）
	/// ⇒ 由 <see cref="ClearKbPowerExplicitOffFromHardware" /> 清掉，⛔ 不许再压住用户的灯。
	/// </para>
	/// <para>⛔ 与"配置缺省"无关：默认值 <c>true</c> 只是"rgb.cfg 没有 kbPower 键"的兜底，
	/// ⛔ 也⛔绝不因硬件回灌（<see cref="KbPowerSyncFromHardware"/>）而置位。</para>
	/// </summary>
	public bool KbPowerExplicitOff { get; private set; }

	private bool _loadingConfig;

	/// <summary>
	/// 2026-10-10（①「安装后灯被熄灭」）：这是 HID 链路上唯一的"用户要不要键盘灯"信号。
	/// <para>
	/// ⚠️ 缺省值 true 只是"rgb.cfg 里没有 kbPower 键"的兜底，**不再**等于"用户开了灯" ——
	/// 「配置缺失时该不该下发」统一由 <see cref="LightingSettingsStore.HasUserLightingIntent"/> 判定：
	/// 配置缺失（= 从未配置 / 被安装程序删掉）⇒ 一律不下发，硬件上的状态可能是官方控制台或 EC/固件设的，
	/// LM 不去覆盖才是对的。
	/// </para>
	/// <para>
	/// setter 里顺手写"已配置"标记：能走到赋值的只有用户的开关/效果操作
	/// （SettingsForm / RgbForm 的点击）。⚠️ 从 rgb.cfg **加载**时不写 —— 那个文件在进程退出时会被
	/// 无条件 SaveConfig() 写出来（Dispose），存在本身不能代表用户意图。
	/// </para>
	/// </summary>
	public bool KbPowerOn
	{
		get
		{
			return _kbPowerOn;
		}
		set
		{
			_kbPowerOn = value;
			if (!_loadingConfig)
			{
				LightingSettingsStore.MarkUserLightingIntent("KbPowerOn=" + (value ? "1" : "0"));
				// 2026-10-12（根因①）：能走到这里的就是用户在 UI 上拨了「键盘」开关
				// （SettingsForm 的 CheckedChanged）⇒ 值本身就是用户意图，**两个方向都记**。
				KbPowerExplicitOff = !value;
				// ⭐⭐ 2026-10-19（本机：关灯后又自己开）：⭐ 用户意图必须**立刻落盘**
				//   ⇒ rgb.cfg 的 `kbPower=0/1` 马上写出去（不再只等窗口关闭/进程退出）✅
				QueueSaveConfig();
			}
		}
	}

	/// <summary>
	/// 2026-10-12（根因① 的后半句）：硬件/GCU 报键盘电源 = On 时，把它**同步回 LM 状态**，
	/// 让 UI 反映真实、也让下次恢复按"开"走。
	/// <para>
	/// ⚠️ 与 <see cref="KbPowerOn"/> 的 setter 严格区分：这里**不**写"用户意图"标记、
	/// **不**碰 <see cref="KbPowerExplicitOff"/> —— 它不是用户动作，是硬件回灌；否则会把
	/// <c>HasUserLightingIntent</c> 的语义污染成"硬件开过灯"。</para>
	/// </summary>
	internal void KbPowerSyncFromHardware(bool on)
	{
		// 用户明确关过 ⇒ 硬件报 On 不改写（否则"关灯后又被硬件状态拉起"）
		if (on && KbPowerExplicitOff)
		{
			return;
		}
		if (_kbPowerOn == on)
		{
			return;
		}
		_kbPowerOn = on;
		QueueSaveConfig();
	}

	/// <summary>
	/// 2026-10-12（用户拍板「键盘灯光也修复」）：**只**清掉"用户明确关过"那条陈旧标记。
	/// 用于"LM 缓存已经是 On、只有标记还在"这一种背离 —— 此时
	/// <see cref="KbPowerSyncFromHardware"/> 那条路会因为 <c>_kbPowerOn == on</c> 而无事可做。
	/// <para>⛔ 不写"用户意图"标记（<c>HasUserLightingIntent</c> 只认用户动作）；⛔ 不改 <c>_kbPowerOn</c>；
	/// 只有真的从 true 变 false 时才 <see cref="QueueSaveConfig" />（把 rgb.cfg 里那个 <c>kbPower=0</c>
	/// 落成 1，避免下次启动又被 <c>LoadConfig</c> 重新置位）。</para>
	/// </summary>
	/// <returns>本次是否真的清掉了标记。</returns>
	internal bool ClearKbPowerExplicitOffFromHardware()
	{
		if (!KbPowerExplicitOff)
		{
			return false;
		}
		KbPowerExplicitOff = false;
		QueueSaveConfig();
		return true;
	}

	public Color BreathColor = Color.FromArgb(0, 120, 255);

	public volatile int BreathSpeed = 12;

	public volatile int BreathSmooth = 60;

	public volatile int WaveAngle = 30;

	public volatile int WaveSpeed = 4;

	public volatile int MixSpeed = 4;

	public volatile int RippleOSpeed = 4;

	public volatile int ThinkSpeed = 4;

	public volatile int SparkleSpeed = 5;

	public volatile int SparkleDensity = 8;

	public Color ReactiveColor = Color.White;

	public volatile bool ReactiveRandom = true;

	public volatile int ReactiveDuration = 20;

	public volatile bool WheelReverse;

	public volatile int WheelSpeed = 4;

	public volatile int LightningSpeed = 5;

	public volatile int LightningSmooth = 10;

	public volatile int LightningWidth = 2;

	public volatile int LightningConcurrent = 1;

	public volatile int FlameSpeed = 5;

	public volatile int FlameSmooth = 8;

	public volatile int RainSpeed = 5;

	public volatile int RainDensity = 3;

	public volatile int RainColorCount = 1;

	public Color[] RainColors = new Color[5]
	{
		Color.FromArgb(80, 140, 255),
		Color.FromArgb(120, 80, 255),
		Color.FromArgb(80, 220, 255),
		Color.White,
		Color.FromArgb(80, 255, 180)
	};

	public volatile int MatrixSpeed = 5;

	public volatile int MatrixStyle;

	public volatile int MatrixDensity = 2;

	public volatile int MatrixColorCount = 1;

	public Color RippleColor = Color.FromArgb(0, 180, 255);

	public volatile bool RippleRandom = true;

	public volatile int TouchRippleSpeed = 5;

	public volatile int TouchRippleWidth = 2;

	public volatile int RainbowSpeed = 6;

	public volatile int QuicksandSpeed = 5;

	public volatile int QuicksandScale = 5;

	public Color[] QuicksandColors = new Color[3]
	{
		Color.FromArgb(255, 0, 0),
		Color.FromArgb(0, 255, 0),
		Color.FromArgb(0, 0, 255)
	};

	public volatile int CurrentSpeed = 5;

	public volatile int CurrentWidth = 4;

	public Color[] CurrentColors = new Color[3]
	{
		Color.FromArgb(255, 0, 0),
		Color.FromArgb(0, 255, 0),
		Color.FromArgb(0, 0, 255)
	};

	public volatile int TouchCurrentSpeed = 5;

	public volatile int TouchCurrentWidth = 2;

	public Color[] TouchCurrentColors = new Color[3]
	{
		Color.FromArgb(255, 0, 0),
		Color.FromArgb(0, 255, 0),
		Color.FromArgb(0, 0, 255)
	};

	public volatile int AmbientBlur = 3;

	public volatile int AmbientResponse = 5;

	public Color RogColor = Color.White;

	public volatile bool RogRandom = true;

	public volatile int RogSpeed = 12;

	public Color[] MatrixColors = new Color[3]
	{
		Color.FromArgb(0, 255, 60),
		Color.FromArgb(0, 180, 255),
		Color.FromArgb(255, 0, 120)
	};

	public volatile int StaticLayout;

	public volatile int StaticZones = 1;

	public Color[] StaticColors = new Color[10]
	{
		Color.White,
		Color.Red,
		Color.Lime,
		Color.Blue,
		Color.Yellow,
		Color.Magenta,
		Color.Cyan,
		Color.FromArgb(255, 140, 0),
		Color.FromArgb(140, 0, 255),
		Color.FromArgb(0, 140, 140)
	};

	private DateTime _lastSendFailLog = DateTime.MinValue;

	private long _successFrames;

	private DateTime _lastHeartbeat = DateTime.MinValue;

	private long _heartbeatBase;

	private int _failCount;

	private static readonly byte[] Step3 = new byte[9] { 0, 18, 0, 0, 8, 0, 0, 0, 0 };

	private readonly byte[] _scaledFrame = new byte[512];

	private readonly byte[][] _frameChunks = (from _ in Enumerable.Range(0, 8)
		select new byte[65]).ToArray();

	private readonly FramePacer _pacer = new FramePacer(new SystemFrameClock());

	/// <summary>停帧流的唤醒信号：静态分支的长等待靠它立刻退出，换效果就不用干等。</summary>
	private readonly System.Threading.ManualResetEventSlim _stopSignal = new(false);

	private static readonly byte[] Step1 = new byte[9] { 0, 18, 0, 3, 0, 0, 0, 0, 0 };

	private static readonly byte[] Step2 = new byte[9] { 0, 8, 2, 51, 0, 50, 0, 0, 0 };

	private const int ProbeTimeoutMs = 3000;

	private const int ProbeRetryDelayMs = 100;

	private readonly object _probeLock = new object();

	private int _controllerProbeCount;

	private static readonly object _timerPeriodLock = new object();

	private static int _timerPeriodUsers;

	private static bool _timerPeriodActive;

	private double BreathState;

	private double WaveState;

	private double WheelState;

	private double MarqueeState;

	private double AuroraState;


	private const int MaxStrikes = 4;

	private const int MaxRainDrops = 20;

	private const int MatrixStreaks = 5;

	private const int MatrixColumns = 24;

	private const int MaxLasers = 3;

	private const int MaxRipples = 3;

	private int[]? _xRank;

	private int _lastSavedMode = -1;

	public Color StaticColor
	{
		get
		{
			return StaticColors[0];
		}
		set
		{
			StaticColors[0] = value;
		}
	}

	public bool IsConnected => _stream != null;

	public string DeviceInfo { get; private set; } = "未连接";

	public string LastError { get; private set; } = "";

	public int ActiveMode => _activeMode;
    internal bool SoftwareLightingActive => !_stop && _effectThread?.IsAlive == true;

	internal bool IsEffectRunning(int mode)
	{
		lock (_startLock)
		{
			return !_stop && _activeMode == mode && _effectThread?.IsAlive == true
				&& Volatile.Read(ref _pendingMode) < 0;
		}
	}

	internal int EffectGeneration => Volatile.Read(in _generation);

	internal int CustomModeReinitCount => Volatile.Read(in _customModeReinitCount);

	internal FeatureAvailability ControllerAvailability { get; private set; }

	internal int ControllerProbeCount => Volatile.Read(in _controllerProbeCount);

	public string ConfigPath => _configPathOverride ?? Path.Combine(SettingsBackup.RoamingDirectory, "rgb.cfg");

	public event Action? DeviceLost;

	public KeyboardRgb()
	{
	}

	internal KeyboardRgb(string configPathOverride)
	{
		_configPathOverride = configPathOverride;
	}

	internal KeyboardRgb(string configPathOverride, HidDeviceWin stream)
		: this(configPathOverride)
	{
		_stream = stream;
	}

	private void LogSendFail(string why)
	{
		if (!((DateTime.Now - _lastSendFailLog).TotalSeconds < 5.0))
		{
			_lastSendFailLog = DateTime.Now;
			Logger.WriteError("[hid-fx] RGB send_frame FAIL (" + why + ") dev=" + DeviceInfo);
		}
	}

	private void Heartbeat()
	{
		if (!((DateTime.Now - _lastHeartbeat).TotalSeconds < 60.0))
		{
			_lastHeartbeat = DateTime.Now;
			Logger.WriteLine($"RGB heartbeat: {_successFrames - _heartbeatBase} 帧/60s");
			_heartbeatBase = _successFrames;
		}
	}

	private void PaceFrame(int fps)
	{
		_pacer.Pace(fps);
	}

	/// <summary>只枚举不打开：存在可用的逐键 HID 接口就说明本地渲染能下发。</summary>
	/// <remarks>命中后一直为真；没命中最少隔 30 秒才重探（不是轮询 —— 只在界面取值时顺带查一次），
	/// 另外每次 HID 连接成功会主动失效重探：EC 可能到上电/连上后才放出逐键接口，
	/// 一次性判死会让这类机型一直只剩两项（耀世那类老 bug）。</remarks>
	private static readonly object _perKeyHidGate = new();
	private static bool _perKeyHidPresent;
	private static long _perKeyHidCheckedAt = -60000;
	private const int PerKeyHidRetryMs = 3000;

	internal static void InvalidatePerKeyHidProbe()
	{
		lock (_perKeyHidGate)
		{
			_perKeyHidCheckedAt = -PerKeyHidRetryMs;
		}
	}

	internal static bool HasPerKeyHidDevice()
	{
		if (_perKeyHidPresent)
		{
			return true;
		}
		lock (_perKeyHidGate)
		{
			if (_perKeyHidPresent)
			{
				return true;
			}
			long now = Environment.TickCount64;
			if (now - _perKeyHidCheckedAt < PerKeyHidRetryMs)
			{
				return false;
			}
			_perKeyHidCheckedAt = now;
			_perKeyHidPresent = ProbePerKeyHid();
			return _perKeyHidPresent;
		}
	}

	private static int _perKeyHidLastSeen = -1;
	private static int _perKeyHidLastUsable = -1;

	private static bool ProbePerKeyHid()
	{
		try
		{
			int seen = 0;
			int usable = 0;
			List<string> devices = new();
			foreach (HidDeviceWin item in HidDeviceWin.Enumerate(1165))
			{
				seen++;
				int score = ScoreCandidate(item.ProductID, item.UsagePage, item.InterfaceNumber,
					item.OutputReportLength, item.FeatureReportLength);
				devices.Add($"[kbd-hid] VID 048D 设备：{item.DeviceInfo} out={item.OutputReportLength} " +
					$"feature={item.FeatureReportLength} score={score}");
				if (score > 0)
				{
					usable++;
				}
			}
			// 只在探测结果变化时记日志，避免界面轮询导致刷屏。
			if (seen != _perKeyHidLastSeen || usable != _perKeyHidLastUsable)
			{
				_perKeyHidLastSeen = seen;
				_perKeyHidLastUsable = usable;
				foreach (string line in devices)
				{
					Logger.WriteError(line);
				}
				Logger.WriteError($"[kbd-hid] 逐键 HID 探测：设备 {seen} 个，可用 {usable} 个");
			}
			return usable > 0;
		}
		catch (Exception ex)
		{
			Logger.WriteErrorIfChanged("kbd-hid-probe-error", "[kbd-hid] 逐键 HID 探测失败：" + ex.Message);
		}
		return false;
	}

	private HidDeviceWin? ResolveDevice()
	{
		if (ResolveDeviceProbe != null)
		{
			return ResolveDeviceProbe();
		}
		HidDeviceWin result = null;
		int num = 0;
		foreach (HidDeviceWin item in HidDeviceWin.Enumerate(1165))
		{
			int num2 = ScoreCandidate(item.ProductID, item.UsagePage, item.InterfaceNumber, item.OutputReportLength, item.FeatureReportLength);
			Logger.WriteLine($"RGB HID candidate: {item.DeviceInfo} out={item.OutputReportLength} feature={item.FeatureReportLength} score={num2}");
			if (num2 > num)
			{
				num = num2;
				result = item;
			}
		}
		if (result != null)
		{
			Logger.WriteLineIfChanged("kbd-hid-device", "[kbd-hid] 选用设备：" + result.DeviceInfo
				+ " out=" + result.OutputReportLength + " feature=" + result.FeatureReportLength + " score=" + num);
		}
		else
		{
			Logger.WriteLineIfChanged("kbd-hid-device", "[kbd-hid] 没有可用的键盘 HID 设备（灯带/铰链设备已排除）");
		}
		return result;
	}

	internal static int ScoreCandidate(ushort productId, ushort usagePage, int interfaceNumber, ushort outputReportLength, ushort featureReportLength)
	{
		return HidKeyboardScoring.Score(productId, usagePage, interfaceNumber, outputReportLength, featureReportLength);
	}

	internal static int MapHardwareBrightnessLevel(int level)
	{
		return Math.Clamp(level, 0, 4) * 25;
	}

	internal static int MapSoftwareBrightnessToHardwareLevel(int brightness)
	{
		return Math.Clamp((brightness + 12) / 25, 0, 4);
	}

	internal static int MapReportedHardwareBrightness(int brightness, int legacyLevel)
	{
		if (brightness < 0)
		{
			if (legacyLevel >= 0)
			{
				if (legacyLevel > 4)
				{
					return Math.Clamp(legacyLevel, 0, 100);
				}
				return MapHardwareBrightnessLevel(legacyLevel);
			}
			return -1;
		}
		if (brightness > 4)
		{
			return Math.Clamp(brightness, 0, 100);
		}
		return MapHardwareBrightnessLevel(brightness);
	}

	public bool Connect()
	{
		if (_disposed || _ending) return false;
		if (_firmwareWriting) return false;
		lock (_lock)
		{
			if (_disposed || _ending || _firmwareWriting) return false;
			try
			{
				return ConnectCoreLocked() == ConnectOutcome.Success;
			}
			catch (Exception ex)
			{
				_stream?.Dispose();
				_stream = null;
				LastError = "连接异常: " + ex.Message;
				Logger.WriteLine("RGB connect FAIL: " + LastError);
				return false;
			}
		}
	}

	private ConnectOutcome ConnectCoreLocked()
	{
		_stream?.Dispose();
		_stream = null;
		HidDeviceWin hidDeviceWin = ResolveDevice();
		if (hidDeviceWin == null)
		{
			LastError = "未找到兼容的 ITE8291/BetterRGB 接口（VID 048D，FF03/MI_01）";
			return ConnectOutcome.NoDevice;
		}
		if (!hidDeviceWin.Open())
		{
			LastError = "打开 HID 失败（设备被占用或权限不足）";
			return ConnectOutcome.Failed;
		}
		_stream = hidDeviceWin;
		DeviceInfo = hidDeviceWin.DeviceInfo;
		Thread.Sleep(20);
		IdentifyLightingFirmware(hidDeviceWin);
		if (!EnterCustomMode())
		{
			_stream.Dispose();
			_stream = null;
			LastError = "初始化 RGB 模式失败（feature report 被拒）";
			Logger.WriteLine("RGB connect FAIL: " + LastError);
			return ConnectOutcome.Failed;
		}
		LastError = "";
		// 连上就重探一次逐键接口：EC 可能到这一步才把 048D iface=1 放出来。
		InvalidatePerKeyHidProbe();
		Logger.WriteLine("RGB connect OK: " + DeviceInfo);
		return ConnectOutcome.Success;
	}

	private bool EnterCustomMode()
	{
		_firmwarePlayback = false;
		if (!_stream.SetFeature(Step1))
		{
			return false;
		}
		if (!_stream.Write(new byte[65]))
		{
			return false;
		}
		if (!_stream.SetFeature(Step2))
		{
			return false;
		}
		return true;
	}

	public async Task<bool> EnsureHidReadyAsync()
	{
		if (ControllerAvailability != FeatureAvailability.Unknown)
		{
			return ControllerAvailability == FeatureAvailability.Supported;
		}
		FeatureAvailability featureAvailability;
		try
		{
			featureAvailability = await Task.Run((Func<FeatureAvailability>)ProbeController).WaitAsync(TimeSpan.FromMilliseconds(3000L)).ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (Exception ex)
		{
			Logger.WriteLine("RGB probe 超时或异常: " + ex.Message);
			featureAvailability = FeatureAvailability.Unknown;
		}
		if (featureAvailability != FeatureAvailability.Supported)
		{
			lock (_lock)
			{
				_stream?.Dispose();
				_stream = null;
			}
		}
		if (featureAvailability != FeatureAvailability.Unknown)
		{
			ControllerAvailability = featureAvailability;
		}
		return featureAvailability == FeatureAvailability.Supported;
	}

	private FeatureAvailability ProbeController()
	{
		lock (_probeLock)
		{
			if (ControllerAvailability != FeatureAvailability.Unknown)
			{
				return ControllerAvailability;
			}
			Interlocked.Increment(ref _controllerProbeCount);
			try
			{
				ConnectOutcome connectOutcome;
				lock (_lock)
				{
					connectOutcome = ConnectCoreLocked();
				}
				switch (connectOutcome)
				{
				case ConnectOutcome.Success:
					return FeatureAvailability.Supported;
				case ConnectOutcome.NoDevice:
					return FeatureAvailability.Unsupported;
				default:
					Thread.Sleep(100);
					lock (_lock)
					{
						connectOutcome = ConnectCoreLocked();
					}
					return (connectOutcome != ConnectOutcome.Success) ? FeatureAvailability.Unsupported : FeatureAvailability.Supported;
				}
			}
			catch (Exception ex)
			{
				Logger.WriteLine("RGB probe FAIL: " + ex.Message);
				return FeatureAvailability.Unknown;
			}
		}
	}

	private bool Reconnect()
	{
		if (ReconnectProbe != null)
		{
			return ReconnectProbe();
		}
		lock (_lock)
		{
			if (_disposed || _ending || _firmwareWriting) return false;
			_stream?.Dispose();
			_stream = null;
		}
		Thread.Sleep(100);
		HidDeviceWin hidDeviceWin = ResolveDevice();
		if (hidDeviceWin == null || !hidDeviceWin.Open())
		{
			return false;
		}
		Thread.Sleep(20);
		lock (_lock)
		{
			if (_disposed || _ending || _firmwareWriting)
			{
				hidDeviceWin.Dispose();
				return false;
			}
			_stream?.Dispose();
			_stream = hidDeviceWin;
			IdentifyLightingFirmware(hidDeviceWin);
			return EnterCustomMode();
		}
	}

	private void RequestReconnect()
	{
		lock (_reconnectLock)
		{
			if (_disposed || _ending || _firmwareWriting)
			{
				return;
			}
			if (_reconnecting)
			{
				if (Stopwatch.GetElapsedTime(_reconnectStartedTicks).TotalMilliseconds < 3000.0)
				{
					return;
				}
				Logger.WriteLine($"RGB reconnect 超时（>{3000}ms），重置单飞标志后重试");
			}
			_reconnecting = true;
			_reconnectStartedTicks = Stopwatch.GetTimestamp();
		}
		Task.Run(() =>
		{
			bool flag = false;
			try
			{
				flag = Reconnect();
			}
			catch (Exception ex)
			{
				Logger.WriteLine("RGB reconnect fail: " + ex.Message);
			}
			finally
			{
				_reconnecting = false;
			}
			if (!flag && !_ending && !_firmwareWriting)
			{
				RegisterFail();
			}
		});
	}

	public bool SendFrame(byte[] buf) => SendFrame(buf, null);

	private bool SendFrame(byte[] buf, int? effectGeneration, int? brightness = null)
	{
		bool flag;
		if (_firmwareWriting || _disposed || _ending) return false;
		lock (_lock)
		{
			if (_firmwareWriting || _disposed || _ending || _reconnecting || _stream == null
				|| (effectGeneration is int generation && (_stop || generation != _generation)))
			{
				return false;
			}
			flag = WriteFrameLocked(buf, brightness ?? Brightness);
			if (flag)
			{
				_failCount = 0;
				_successFrames++;
				Heartbeat();
			}
		}
		if (flag)
		{
			return true;
		}
		if (effectGeneration is int stoppedGeneration && (_stop || stoppedGeneration != _generation)) return false;
		RegisterFail();
		RequestReconnect();
		return false;
	}

	private bool WriteFrameLocked(byte[] buf, int brightness)
	{
		if (_stream == null)
		{
			return false;
		}
		byte[] array = buf;
		if (brightness < 100)
		{
			array = _scaledFrame;
			for (int i = 0; i < 512; i++)
			{
				array[i] = (byte)(buf[i] * brightness / 100);
			}
		}
		if (!_stream.SetFeature(Step3))
		{
			LogSendFail("step3");
			return false;
		}
		for (int j = 0; j < 8; j++)
		{
			byte[] array2 = _frameChunks[j];
			Array.Copy(array, j * 64, array2, 1, 64);
			if (!_stream.Write(array2))
			{
				LogSendFail($"chunk{j}");
				return false;
			}
		}
		return true;
	}

	private void RegisterFail()
	{
		if (Interlocked.Increment(ref _failCount) >= 10)
		{
			_failCount = 0;
			_stop = true;
			LastError = "键盘 RGB 设备异常（连续发送失败），灯效已停止";
			Logger.WriteLine("RGB device lost: " + LastError);
			Task.Run(() =>
			{
				DeviceLost?.Invoke();
			});
		}
	}

	private static void SetKey(byte[] buf, int offset, byte r, byte g, byte b)
	{
		if (offset >= 0 && offset + 2 < 512)
		{
			buf[offset] = r;
			buf[offset + 1] = g;
			buf[offset + 2] = b;
			int num = offset switch
			{
				349 => 345, 
				5 => 29, 
				_ => -1, 
			};
			if (num >= 0 && num + 2 < 512)
			{
				buf[num] = r;
				buf[num + 1] = g;
				buf[num + 2] = b;
			}
		}
	}

	private static void HsvToRgb(double h, out byte r, out byte g, out byte b)
	{
		h %= 360.0;
		if (h < 0.0)
		{
			h += 360.0;
		}
		double num = 1.0 - Math.Abs(h / 60.0 % 2.0 - 1.0);
		(double, double, double) tuple;
		if (h < 60.0)
		{
			tuple = (1.0, num, 0.0);
		}
		else if (h < 120.0)
		{
			tuple = (num, 1.0, 0.0);
		}
		else if (h < 180.0)
		{
			tuple = (0.0, 1.0, num);
		}
		else if (h < 240.0)
		{
			tuple = (0.0, num, 1.0);
		}
		else
		{
			tuple = ((!(h < 300.0)) ? (1.0, 0.0, num) : (num, 0.0, 1.0));
		}
		(double, double, double) tuple2 = tuple;
		double item = tuple2.Item1;
		double item2 = tuple2.Item2;
		double item3 = tuple2.Item3;
		r = (byte)(item * 255.0);
		g = (byte)(item2 * 255.0);
		b = (byte)(item3 * 255.0);
	}

	private static double GetKeyX(KeyEntry k) => k.X;

	private static double GetKeyY(KeyEntry k) => k.Y;

	// 键心物理坐标（键距单位），与 BetterRGB get_key_x/get_key_y 一致。
	internal static double ComputeKeyX(string name, int row, int col)
	{
		return name switch
		{
			"NumLock" or "Numpad7" or "Numpad4" or "Numpad1" => 15.5,
			"NumpadDiv" or "Numpad8" or "Numpad5" or "Numpad2" => 16.5,
			"NumpadMul" or "Numpad9" or "Numpad6" or "Numpad3" or "NumpadDecimal" => 17.5,
			"NumpadMinus" or "NumpadPlus" or "NumpadEnter" => 18.5,
			"Numpad0" => 16.0,
			"Backspace" or "Enter" => 13.5,
			"ShiftL" => 0.125,
			"ShiftR" => 13.375,
			"CtrlL" => 0.125,
			"Fn" => 1.25,
			"Windows" => 2.25,
			"AltL" => 3.25,
			"Space" => 6.25,
			"AltGr" => 9.5,
			"CopilotKey" => 10.75,
			"ArrowUp" or "ArrowDown" => 12.75,
			"ArrowLeft" => 12.25,
			"ArrowRight" => 13.25,
			_ => row switch
			{
				2 => col + 0.25,
				3 => col + 0.375,
				4 => col + 0.25,
				_ => col
			}
		};
	}

	internal static double ComputeKeyY(string name, int row)
	{
		return name switch
		{
			"Enter" or "NumpadPlus" => 2.5,
			"NumpadEnter" => 4.5,
			"ArrowUp" => 4.75,
			"ArrowLeft" or "ArrowDown" or "ArrowRight" => 5.25,
			_ => row
		};
	}

	internal static double WrapUnit(double value)
	{
		value %= 1.0;
		return value < 0.0 ? value + 1.0 : value;
	}

	internal static double SmoothUnit(double value)
	{
		if (value <= 0.0) return 0.0;
		if (value >= 1.0) return 1.0;
		return value * value * (3.0 - 2.0 * value);
	}

	internal static double SrgbToLinear(byte value)
	{
		double c = value / 255.0;
		return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
	}

	internal static byte LinearToSrgb(double value)
	{
		if (value <= 0.0) return 0;
		if (value >= 1.0) return 255;
		double c = value <= 0.0031308 ? value * 12.92 : 1.055 * Math.Pow(value, 1.0 / 2.4) - 0.055;
		int result = (int)(c * 255.0 + 0.5);
		return (byte)Math.Clamp(result, 0, 255);
	}

	private static void SetKeyLinear(byte[] buf, int offset, double r, double g, double b) =>
		SetKey(buf, offset, LinearToSrgb(r), LinearToSrgb(g), LinearToSrgb(b));

	/// <summary>
	/// ⭐ 2026-10-19（同方单键 RGB 开机闪烁诊断）：HID 帧流 start/stop 时序日志（仅开机前 15s、非宝龙达）✅。
	/// </summary>
	private static void LogBootHid(string message)
	{
		if (Environment.TickCount64 - BootTick > 15000)
		{
			return;
		}
		MechrevoHw mechrevoHw = Program.hw;
		if (mechrevoHw != null && mechrevoHw.UsesBaolongda)
		{
			return; // ⛔ 宝龙达不走 HID 帧流路径（彩虹/只读另有日志）
		}
		try
		{
			System.Diagnostics.StackTrace stackTrace = new System.Diagnostics.StackTrace(2, fNeedFileInfo: false);
			string chain = "";
			int count = Math.Min(3, stackTrace.FrameCount);
			for (int i = 0; i < count; i++)
			{
				var method = stackTrace.GetFrame(i)?.GetMethod();
				if (method == null)
				{
					continue;
				}
				if (chain.Length > 0)
				{
					chain += " ← ";
				}
				chain += method.DeclaringType?.Name + "." + method.Name;
			}
			Logger.WriteError($"[light-boot] HID 帧流：{message} · 调用链={chain}");
		}
		catch
		{
			Logger.WriteError("[light-boot] HID 帧流：" + message);
		}
	}

	public void StartMode(int mode, bool persist = false)
	{
		lock (_startLock)
		{
			if (_disposed || _ending) return;
			if (_firmwareWriting && mode >= 0)
			{
				_deferredFirmwareMode = mode;
				return;
			}
			// 模式号无效时既不建线程也不改状态：建起来只会空转一圈退出，还会把 _activeMode 写成 -1，
			// 之后的重放/热切换全按无效模式处理。
			if (mode < 0)
			{
				LogBootHid($"skip(mode={mode} · 模式号无效 · activeMode={_activeMode} · threadAlive={_effectThread?.IsAlive ?? false})");
				return;
			}
			// 帧线程还在跑：只登记目标效果，由它自己在当前帧结束后切换。
			// 不再「停止 → 刷单色常亮 → 重建线程」：那一步会把灯刷成单色，看起来像换效果没反应。
			if (HidStreamerEffects.IsFirmware(mode))
			{
				StopEffectInternal(sendOffFrame: false);
				lock (_lock)
				{
					if (PlayFirmware(mode, persist)) _activeMode = mode;
					else Logger.WriteError("[hid-fx] 固件灯效下发失败 mode=" + mode);
				}
				return;
			}
			if (_firmwarePlayback && !ReInitCustomMode()) return;
			if (!_stop && _effectThread != null && _effectThread.IsAlive)
			{
				if (mode == _activeMode)
				{
					Interlocked.Exchange(ref _pendingMode, -1);
					return;
				}
				Interlocked.Exchange(ref _pendingMode, mode);
				LogBootHid($"hot-switch(mode={mode} · activeMode={_activeMode} · threadAlive={_effectThread.IsAlive})");
				Logger.WriteError("[hid-fx] 热切换请求 mode=" + mode + "（线程不重启 · 当前=" + _activeMode + "）");
				return;
			}
			if (ShouldRestartEffect(mode, _activeMode, _stop, _effectThread?.IsAlive ?? false))
			{
				LogBootHid($"start(mode={mode} · activeMode={_activeMode} · stopping={_stop} · threadAlive={_effectThread?.IsAlive ?? false})");
				Logger.WriteError("[hid-fx] start(mode=" + mode + " · previous=" + _activeMode + ")");
				// 重新起帧不发熄灯帧：发了固件就把显示关掉，新效果推上去也不亮。
				StopEffectInternal(sendOffFrame: false);
				int gen = Interlocked.Increment(ref _generation);
				_activeMode = mode;
				Interlocked.Exchange(ref _pendingMode, -1);
				_stop = false;
				_stopSignal.Reset();
				_effectThread = new Thread(() =>
				{
					RunEffectLoop(mode, gen);
				})
				{
					IsBackground = true,
					Name = "MROToolkit RGB",
					Priority = ThreadPriority.Normal
				};
				_effectThread.Start();
			}
		}
	}

	/// <summary>
	/// 重新起帧流：画面刚被固件效果顶掉（回自定义模式）时用。
	/// <para>只调 StartMode 的话，同模式会被当成「已在跑」直接返回，静态效果要等 5 秒保活才补帧，
	/// 中间那几秒键盘停在固件效果上。</para>
	/// </summary>
	public bool RestartMode(int mode, bool persist = false)
	{
		lock (_startLock)
		{
			if (_disposed || _ending) return false;
			if (_firmwareWriting)
			{
				if (mode < 0) return false;
				_deferredFirmwareMode = mode;
				return true;
			}
			StopEffectInternal(sendOffFrame: false);
			StartMode(mode, persist);
			return _activeMode == mode;
		}
	}

	internal static bool ShouldRestartEffect(int requestedMode, int activeMode, bool stopping, bool threadAlive)
	{
		if (!((requestedMode != activeMode) | stopping))
		{
			return !threadAlive;
		}
		return true;
	}

	public void StartModeForced(int mode) => RestartMode(mode);

	public bool ApplyBrightnessToDevice()
	{
		if (_firmwareWriting || _disposed || _ending) return false;
		lock (_lock)
		{
			if (_stream == null)
			{
				return false;
			}
			if (_firmwarePlayback && HidStreamerEffects.IsFirmware(_activeMode)) return PlayFirmware(_activeMode);
			return _stream.SetFeature(Step3);
		}
	}

    /// <summary>
    /// 系统唤醒后重放灯效：休眠会让 HID 句柄失效（写入不报错但设备不响应），
    /// 所以必须先释放并重新打开设备，再按原模式重放。
    /// </summary>
    public bool ReconnectForResumeReplay(bool resumeMode = true)
    {
        lock (_firmwareWriteGate)
        {
            if (_disposed || _ending) return false;
            int mode = _activeMode;
            StopCurrentEffect();
            bool connected = Connect();
            if (connected && resumeMode && mode >= 0)
            {
                StartModeForced(mode);
            }
            Logger.WriteError("[hid-fx] 唤醒重连：connect=" + connected + " · replayMode=" + (resumeMode ? mode : -1));
            return connected;
        }
    }

	public bool ReInitCustomMode()
	{
		if (_firmwareWriting || _disposed || _ending) return false;
		lock (_lock)
		{
			if (_stream == null || !EnterCustomMode())
			{
				return false;
			}
			Interlocked.Increment(ref _customModeReinitCount);
			return true;
		}
	}

	/// <summary>
	/// 程序退出前的收尾：动态刷帧效果切回「单色常亮」，避免帧流一停就停在半帧/乱色。
	/// 非 HID 单键通道（没有帧流）直接跳过，不碰 EC / 单区固件灯效。
	/// </summary>
	/// <returns>是否真的做了切换。</returns>
	public bool ParkOnStaticBeforeExit()
	{
		try
		{
			if (_stream == null)
			{
				return false;
			}
			int num = _activeMode;
			if (num < 0 || num == 9 || HidStreamerEffects.IsFirmware(num))
			{
				return false;
			}
			StartMode(9);
			// 等静态帧真的写出去：帧循环第一圈就会发，这里只做一次短等待，不拖慢退出。
			Thread.Sleep(150);
			Logger.WriteError("[hid-fx] 退出前切回单色常亮（原效果=" + num + "）");
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteError("[hid-fx] 退出前切回单色常亮失败：" + ex.Message);
			return false;
		}
	}

	/// <summary>暂停帧流，串行发送固件帧，再按最新意图恢复。</summary>
	internal bool RunFirmwareSession(Func<HidDeviceWin, bool> command, bool resumePreviousMode, int holdMs = 1500)
	{
		if (!Monitor.TryEnter(_firmwareWriteGate)) return false;
		try
		{
			int previousMode;
			HidDeviceWin? commandStream = null;
			lock (_startLock)
			{
				if (_disposed || _ending || _stream == null || _reconnecting) return false;
				int pendingMode = Volatile.Read(ref _pendingMode);
				previousMode = pendingMode >= 0 ? pendingMode : _activeMode;
				_deferredFirmwareMode = null;
				_firmwareWriting = true;
			}
			try
			{
				// 帧线程也用 _lock。必须先停帧，再锁传输。
				StopEffectInternal(sendOffFrame: false);
				bool sent;
				lock (_lock)
				{
					commandStream = _stream;
					sent = !_ending && !_reconnecting && commandStream != null && command(commandStream);
				}
				// Keep software frames paused while the keyboard handles the welcome command.
				if (sent && holdMs > 0) Thread.Sleep(holdMs);
				return sent;
			}
			catch (Exception ex)
			{
				Logger.WriteError("[firmware-session] 固件命令失败：" + ex.GetType().Name + " " + ex.Message);
				return false;
			}
			finally
			{
				lock (_startLock)
				{
					int? requested = _deferredFirmwareMode;
					_deferredFirmwareMode = null;
					_firmwareWriting = false;
					if (!_disposed && !_ending && _stream != null)
					{
						if (resumePreviousMode && requested == -1) StopEffectInternal(sendOffFrame: true);
						else if (resumePreviousMode && !_reconnecting && ReferenceEquals(_stream, commandStream) && KbPowerOn
							&& (requested ?? previousMode) >= 0) StartMode(requested ?? previousMode);
					}
				}
			}
		}
		finally
		{
			Monitor.Exit(_firmwareWriteGate);
		}
	}

	/// <summary>
	/// 退出前把键盘交还固件：先停帧流，再发一条固件效果帧。
	/// <para>只停帧流不够 —— 键盘还停在主机接管状态，会一直保持最后一帧（看起来像冻住的颜色），
	/// 固件自己的灯效不会回来。发一条静态效果帧才能退出接管状态，之后由固件维持。</para>
	/// </summary>
	/// <returns>是否真的把交还帧写出去了。</returns>
	public bool HandBackToFirmware()
	{
		_ending = true;
		lock (_firmwareWriteGate)
		lock (_startLock)
		{
			if (_disposed) return false;
			if (_handedBackToFirmware) return true;
			// 有存档时即使当前跑的是固件效果也要切到存档：存档才是「退出后留下的那套」。
			if (_firmwarePlayback && _archiveMode <= 0) return true;
			bool handedBack = HandBackToFirmwareCore();
			if (handedBack) _handedBackToFirmware = true;
			return handedBack;
		}
	}

	private bool HandBackToFirmwareCore()
	{
		try
		{
			int previous = _activeMode;
			// 用户已经关灯（没在推帧、电源意图也是关）⇒ 不再发效果帧，否则退出时灯又亮起来。
			if (!KbPowerOn && previous < 0)
			{
				Logger.WriteError("[hid-fx] 退出交还跳过（灯是关的 · activeMode=" + previous + "）");
				return false;
			}
			// 亮度按固件的 0..100 量纲填写，由帧构造统一换算到 0..50。
			int light = Math.Clamp(Brightness, 1, 100);
			StopEffectInternal(sendOffFrame: false);
			if (_stream == null)
			{
				return false;
			}
			// 交还的是固件自带动画（呼吸 + 内置配色），不依赖用户色槽，避免退出后停在某个被改过的单色上。
			bool ok;
			lock (_lock)
			{
				if (_stream == null) return false;
				if (Archive is { } archive && FirmwareArchive.Resolve(archive, _lightingFirmware) is { } validArchive)
				{
					// 存档优先：退出后键盘自己跑存档的那套。带保存位，保证关机再开机也是它。
					FirmwareFrameSet set = FirmwareFrameSet.FromArchive(validArchive, _lightingFirmware, persist: true);
					int written = set.WriteTo(_stream.SetFeature, _stream.Write, detail => Logger.WriteError("[kb-archive] " + detail));
					Logger.WriteError($"[kb-archive] 退出交还存档（mode={set.Mode} · 保存=1 · 帧 {written}/{set.Writes.Count}）");
					return written == set.Writes.Count;
				}
				if (HidStreamerEffects.IsFirmwareAllowed(previous, _lightingFirmware))
				{
					// 退出后键盘自己跑当前固件效果：重发一次（闪存在应用时已保存，这里不写 eFlash）。
					FirmwareFrameSet set = BuildLiveFirmwareSet(previous, persist: false);
					int written = set.WriteTo(_stream.SetFeature, _stream.Write, detail => Logger.WriteError("[hid-fx] " + detail));
					ok = written == set.Writes.Count;
					Logger.WriteError($"[hid-fx] 退出交还固件效果（mode={previous} · control=2 · 保存=0 · light={light}）⇒ " + (ok ? "OK" : "FAIL"));
					return ok;
				}
				// 本地渲染效果无法留驻：回落为固件呼吸（不写 eFlash）。
				byte[] fallback = HidStreamerEffects.FirmwareFrame(HidStreamerEffects.FirmwareBase + 2, _lightingFirmware, light, 5, 0);
				ok = _stream.SetFeature(fallback);
			}
			Logger.WriteError("[hid-fx] 退出交还固件（原效果=" + previous + " · 呼吸 · light=" + light + "）⇒ " + (ok ? "OK" : "FAIL"));
			return ok;
		}
		catch (Exception ex)
		{
			Logger.WriteError("[hid-fx] 退出交还固件失败：" + ex.GetType().Name + " " + ex.Message);
			return false;
		}
	}

	/// <summary>停帧流并熄灯（关灯/锁盖/退出用）。</summary>
	public void StopCurrentEffect()
	{
		lock (_startLock)
		{
			if (_disposed || _ending) return;
			if (_firmwareWriting)
			{
				_deferredFirmwareMode = -1;
				return;
			}
			StopEffectInternal(sendOffFrame: true);
		}
	}

	/// <summary>
	/// 停帧流本身。<paramref name="sendOffFrame" />=false 用于「换个效果重新起帧」：
	/// 那一帧全 0 会把固件显示关掉，之后新帧流推上去也不亮，只有电源切换才回来。
	/// </summary>
	private void StopEffectInternal(bool sendOffFrame)
	{
		LogBootHid($"stop(stream={(this._stream != null ? "connected" : "null")} · activeMode={_activeMode} · threadAlive={_effectThread?.IsAlive ?? false} · offFrame={sendOffFrame})");
		Logger.WriteError("[hid-fx] stop(activeMode=" + _activeMode + " · threadAlive=" + (_effectThread?.IsAlive ?? false) + " · offFrame=" + sendOffFrame + ")");
		_stop = true;
		Interlocked.Increment(ref _generation);
		_stopSignal.Set();
		Interlocked.Exchange(ref _pendingMode, -1);
		// 有了唤醒信号，线程会在一个节拍内退出；万一卡在 HID 写里，再按旧的 500ms 兜底，
		// 不能留下旧线程和新线程同时下发（共用同一份帧缓冲，会出半帧/花屏）。
		if (_effectThread != null && !_effectThread.Join(100))
		{
			_effectThread.Join(400);
		}
		_stopSignal.Reset();
		_effectThread = null;
		_activeMode = -1;
		if (sendOffFrame && _stream != null)
		{
			if (_firmwarePlayback && !ReInitCustomMode()) return;
			SendFrame(new byte[512]);
		}
	}

	/// <summary>帧线程主体：效果切换在本线程内完成，不重建线程，避免切换瞬间的收尾空帧。</summary>
	private void RunEffectLoop(int initialMode, int generation)
	{
		int mode = initialMode;
		while (!_stop && generation == _generation)
		{
			RunEffect(mode, generation);
			int next = Interlocked.Exchange(ref _pendingMode, -1);
			if (_stop || generation != _generation || next < 0)
			{
				break;
			}
			_activeMode = next;
			mode = next;
			Logger.WriteError("[hid-fx] 热切换生效 mode=" + mode);
		}
	}

	private void RunEffect(int mode, int generation)
	{
		bool preciseTimer = mode != 9;   // 静态灯效不需要 1ms 定时器：省电、省 CPU
		if (preciseTimer)
		{
			AcquirePreciseTimer();
		}
		try
		{
			switch (mode)
			{
			case 0:
				EffectBreath(generation);
				break;
			case 1:
				EffectWave(generation);
				break;
			case 2:
				EffectSparkle(generation);
				break;
			case 3:
				EffectReactive(generation);
				break;
			case 4:
				EffectWheel(generation);
				break;
			case 5:
				EffectLightning(generation);
				break;
			case 6:
				EffectFlame(generation);
				break;
			case 7:
				EffectRain(generation);
				break;
			case 8:
				EffectMatrix(generation);
				break;
			case 9:
				EffectStatic(generation);
				break;
			case 10:
				EffectColorfulRipple(generation);
				break;
			case 11:
				EffectAudioReactive(generation);
				break;
			case 18:
				EffectLocalWave(generation);
				break;
			case 19:
				EffectLocalRipple(generation);
				break;
			case 20:
				EffectMarquee(generation);
				break;
			case 21:
				EffectAurora(generation);
				break;
			case 23:
				EffectRandomDot(generation);
				break;
			case 24:
				EffectRogStrobe(generation);
				break;
			case 25:
				EffectRogStatic(generation);
				break;
			case 26:
				EffectRogRainbowWave(generation);
				break;
			case 27:
				EffectRogComet(generation);
				break;
			case 28:
				EffectRogKeyReact(generation);
				break;
			case 31:
				EffectRogRainbowBreathe(generation);
				break;
			case 32:
				EffectRogRaindrops(generation);
				break;
			case 33:
				EffectRogStarfield(generation);
				break;
			case 34:
				EffectRogLaser(generation);
				break;
			case 35:
				EffectRogDualWave(generation);
				break;
			case 37:
				EffectRogSnake(generation);
				break;
			case 38:
				EffectRogSpectrum(generation);
				break;
			case 40:
				EffectRogFlame(generation);
				break;
			case 41:
				EffectRogIce(generation);
				break;
			case 44:
				EffectRogCrosshair(generation);
				break;
			case 45:
				EffectRogScreenSync(generation);
				break;
			case 46:
				EffectRogNeon(generation);
				break;
			case 47:
				EffectRogHueSpectrum(generation);
				break;
			case 48:
				EffectRogTypeWarm(generation);
				break;
			case 49:
				EffectRogPulse(generation);
				break;
			case 50:
				EffectRogRainbowRotate(generation);
				break;
			case 29:
				EffectFullRainbow(generation);
				break;
			case 30:
				EffectTouchRipple(generation);
				break;
			case 36:
				EffectQuicksand(generation);
				break;
			case 39:
				EffectCurrent(generation);
				break;
			case 42:
				EffectTouchCurrent(generation);
				break;
			case 43:
				EffectScreenAmbient(generation);
				break;
			}
		}
		finally
		{
			if (preciseTimer)
			{
				ReleasePreciseTimer();
			}
		}
	}

	[DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
	private static extern uint TimeBeginPeriod(uint period);

	[DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
	private static extern uint TimeEndPeriod(uint period);

	private static void AcquirePreciseTimer()
	{
		lock (_timerPeriodLock)
		{
			if (_timerPeriodUsers++ == 0)
			{
				_timerPeriodActive = TimeBeginPeriod(1u) == 0;
			}
		}
	}

	private static void ReleasePreciseTimer()
	{
		lock (_timerPeriodLock)
		{
			if (_timerPeriodUsers > 0 && --_timerPeriodUsers == 0 && _timerPeriodActive)
			{
				TimeEndPeriod(1u);
				_timerPeriodActive = false;
			}
		}
	}

	private void FrameLoop(int generation, Action<byte[]> fill, Action<double> tick, bool staticFrame = false)
	{
		byte[] cur = new byte[BufSize];
		byte[] prev = new byte[BufSize];
		bool hasPrev = false;
		int lastBrightness = -1;
		int frames = 0;
		long lastSendTicks = Stopwatch.GetTimestamp();
		long lastTick = lastSendTicks;
		while (!_stop && generation == _generation && Volatile.Read(ref _pendingMode) < 0)
		{
			Array.Clear(cur);
			fill(cur);
			int brightness = Brightness;
			bool brightnessChanged = brightness != lastBrightness;
			if (staticFrame)
			{
				// 静态灯效：画面不变就不重发，最多每 5 秒补一帧防设备休眠/重连丢帧；不空转、不占精确定时器。
				bool changed = !hasPrev || !cur.AsSpan().SequenceEqual(prev);
				bool keepAlive = Stopwatch.GetElapsedTime(lastSendTicks).TotalSeconds >= 5.0;
				if (changed || brightnessChanged || keepAlive)
				{
					SendFrame(cur, generation, brightness);
					if (changed)
					{
						Swap(ref prev, ref cur);
						hasPrev = true;
					}
					lastBrightness = brightness;
					lastSendTicks = Stopwatch.GetTimestamp();
					frames++;
				}
				// 静态效果的重发间隔；被停帧流唤醒时立刻退出，不做满 250ms。
				if (_stopSignal.Wait(250))
				{
					break;
				}
				continue;
			}
			// 动画灯效：与上一帧完全一致就不重复下发，省 USB 与 CPU，画面无差别。
			if (brightnessChanged || !hasPrev || !cur.AsSpan().SequenceEqual(prev))
			{
				SendFrame(cur, generation, brightness);
				lastBrightness = brightness;
				Swap(ref prev, ref cur);
				hasPrev = true;
			}
			frames++;
			long now = Stopwatch.GetTimestamp();
			// 步进统一按 30fps 基线归一：与 TargetFps 无关，掉帧时按实际间隔补齐。
			double step = frames == 1 ? 1.0 : Math.Clamp((double)(now - lastTick) / Stopwatch.Frequency * 30.0, 0.25, 3.0);
			lastTick = now;
			tick(step);
			PaceFrame(TargetFps);
		}
		// 帧流退出 = 灯效停在最后一帧/变黑：记清是谁让它停的（区别于 generation 换代）
		Logger.WriteError("[hid-fx] frame-loop-exit(mode=" + _activeMode + " · gen=" + generation + " · stopping=" + _stop + " · frames=" + frames + ")");
	}

	private static void Swap(ref byte[] a, ref byte[] b) => (a, b) = (b, a);

	// ROG 族共享节奏：原程序每帧 sleep = clamp(10*sleepP/speed, 5, 80) ms，相位按 speed/10 步进。
	private double RogPhase(double perFrame, double sleepP, double step)
	{
		double rate = Math.Clamp(RogSpeed, 1, 20) / 10.0;
		double ms = Math.Clamp(sleepP / rate, 5.0, 80.0);
		return perFrame * rate * step * (1000.0 / ms) / 30.0;
	}

	private double RogFrames(double sleepP, double step)
	{
		double rate = Math.Clamp(RogSpeed, 1, 20) / 10.0;
		double ms = Math.Clamp(sleepP / rate, 5.0, 80.0);
		return step * (1000.0 / ms) / 30.0;
	}

	// 非随机色分支：out_c = pix_c*(1-base_c/255) + luma*(base_c/255)（BT.601 luma）。
	private void RogWrite(byte[] buf, int offset, double r, double g, double b)
	{
		byte pr = (byte)(int)r;
		byte pg = (byte)(int)g;
		byte pb = (byte)(int)b;
		if (RogRandom)
		{
			SetKey(buf, offset, pr, pg, pb);
			return;
		}
		double y = 0.299 * pr + 0.587 * pg + 0.114 * pb;
		Color c = RogColor;
		double kr = c.R / 255.0;
		double kg = c.G / 255.0;
		double kb = c.B / 255.0;
		SetKey(buf, offset,
			(byte)(int)(pr * (1.0 - kr) + y * kr),
			(byte)(int)(pg * (1.0 - kg) + y * kg),
			(byte)(int)(pb * (1.0 - kb) + y * kb));
	}

	private void EffectRogStrobe(int gen)
	{
		double frame = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			int n = Math.Max(1, (int)(12.0 / (Math.Clamp(RogSpeed, 1, 20) / 10.0)));
			long f = (long)Math.Floor(frame);
			double hue = 45.0 * (f / n) % 360.0;
			double level = f % 5 <= 2 ? 0.3 * Math.Sin(f * 0.8) + 0.7 : 0.06;
			HsvToRgb(hue, out byte r, out byte g, out byte b);
			foreach (KeyEntry key in Keymap)
			{
				RogWrite(buf, key.Offset, r * level, g * level, b * level);
			}
		}, step =>
		{
			frame += RogFrames(35.0, step);
		});
	}

	private void EffectRogStatic(int gen)
	{
		double t = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double v = 0.08 * Math.Sin(0.7 * t + 2.0) + 0.12 * Math.Sin(t) + 0.25 * Math.Sin(2.3 * t + 1.0) + 0.55;
			double r;
			double g;
			double b;
			if (v < 0.15)
			{
				r = 38.0;
				g = 4.0;
				b = 12.0;
			}
			else if (v > 1.0)
			{
				r = 255.0;
				g = 45.0;
				b = 120.0;
			}
			else
			{
				r = 255.0 * v;
				g = 15.0 * v * v + 30.0 * v;
				b = 40.0 * v * v + 80.0 * v;
			}
			foreach (KeyEntry key in Keymap)
			{
				RogWrite(buf, key.Offset, r, g, b);
			}
		}, step =>
		{
			t += RogPhase(0.035, 10.0, step);
		});
	}

	private void EffectRogRainbowWave(int gen)
	{
		double t = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				double x = GetKeyX(key);
				double hue = 20.0 * Math.Sin(0.5 * x + 0.5 * t) + 14.0 * x + 3.0 * t + 9.0 * key.Row;
				HsvToRgb(hue, out byte r, out byte g, out byte b);
				RogWrite(buf, key.Offset, r, g, b);
			}
		}, step =>
		{
			t += RogPhase(0.8, 10.0, step);
		});
	}

	private void EffectRogHueSpectrum(int gen)
	{
		double t = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				double x = GetKeyX(key);
				double hue = 16.0 * x + t + 10.0 * Math.Sin(0.8 * key.Row + 0.3 * t);
				HsvToRgb(hue, out byte r, out byte g, out byte b);
				RogWrite(buf, key.Offset, r, g, b);
			}
		}, step =>
		{
			t += RogPhase(0.4, 20.0, step);
		});
	}

	private void EffectRogComet(int gen)
	{
		double t = 0.0;
		double pos = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double px = t % 24.0;
			double px2 = 24.0 - pos % 24.0;
			foreach (KeyEntry key in Keymap)
			{
				double x = GetKeyX(key);
				double dy = key.Row - 3.0;
				double d1 = Math.Sqrt((x - px) * (x - px) + dy * dy);
				double f1 = d1 < 5.5 ? (1.0 - d1 / 5.5) * (1.0 - d1 / 5.5) : 0.0;
				double d2 = Math.Sqrt((x - px2) * (x - px2) + dy * dy);
				double f2 = d2 < 5.5 ? (1.0 - d2 / 5.5) * (1.0 - d2 / 5.5) : 0.0;
				RogWrite(buf, key.Offset,
					100.0 * f1 + 255.0 * f2,
					200.0 * f1 + 120.0 * f2,
					255.0 * f1 + 30.0 * f2);
			}
		}, step =>
		{
			t += RogPhase(0.22, 10.0, step);
			pos += RogPhase(0.18, 10.0, step);
		});
	}

	private void EffectRogKeyReact(int gen)
	{
		int count = Keymap.Length;
		double[] age = new double[count];
		double[] hue = new double[count];
		double[] px = new double[count];
		double[] py = new double[count];
		int[] vk = new int[count];
		for (int i = 0; i < count; i++) vk[i] = VirtualKeyFor(Keymap[i].Name);
		double t = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			for (int i = 0; i < count; i++)
			{
				if (vk[i] <= 0) continue;
				bool down = UseGlobalInput || BuiltInKeyDownProvider == null
					? (GetAsyncKeyState(vk[i]) & 0x8000) != 0
					: BuiltInKeyDownProvider(vk[i]);
				if (!down) continue;
				hue[i] = t;
				age[i] = 1.0;
				px[i] = GetKeyX(Keymap[i]);
				py[i] = Keymap[i].Row;
			}
			for (int i = 0; i < count; i++)
			{
				double a = age[i];
				if (a <= 0.01) continue;
				double x = GetKeyX(Keymap[i]);
				double d = Math.Sqrt((x - px[i]) * (x - px[i]) + (Keymap[i].Row - py[i]) * (Keymap[i].Row - py[i]));
				double delta = Math.Abs(d - (1.0 - a) * 6.0);
				double level;
				if (delta < 1.2 && a > 0.1)
				{
					double j = (1.0 - delta / 1.2) * a;
					if (d < 1.5) j += (1.0 - d / 1.5) * a;
					level = Math.Min(1.0, j);
				}
				else if (d < 1.5)
				{
					level = (1.0 - d / 1.5) * a;
				}
				else
				{
					level = 0.0;
				}
				HsvToRgb(hue[i] + d * 8.0, out byte r, out byte g, out byte b);
				RogWrite(buf, Keymap[i].Offset, r * level, g * level, b * level);
			}
		}, step =>
		{
			t = (t + RogPhase(0.3, 10.0, step)) % 360.0;
			double decay = RogPhase(0.025, 10.0, step);
			for (int i = 0; i < count; i++)
			{
				if (age[i] <= 0.01) continue;
				age[i] = Math.Max(age[i] - decay, 0.0);
			}
		});
	}

	private void EffectRogRainbowBreathe(int gen)
	{
		double t = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double v = 0.45 + 0.15 * Math.Sin(0.7 * t + 1.2) + 0.4 * Math.Sin(t);
			double level = Math.Clamp(v, 0.08, 1.0);
			HsvToRgb(6.0 * t, out byte r, out byte g, out byte b);
			foreach (KeyEntry key in Keymap)
			{
				RogWrite(buf, key.Offset, r * level, g * level, b * level);
			}
		}, step =>
		{
			t += RogPhase(0.03, 10.0, step);
		});
	}

	private void EffectRogRaindrops(int gen)
	{
		const int MaxDrops = 15;
		double[] row = new double[MaxDrops];
		double[] xPos = new double[MaxDrops];
		double[] hue = new double[MaxDrops];
		double[] speed = new double[MaxDrops];
		int count = 0;
		long clockStart = Stopwatch.GetTimestamp();
		double lastSpawn = 0.0;
		bool spawnedOnce = false;
		FrameLoop(gen, (byte[] buf) =>
		{
			double rate = Math.Clamp(RogSpeed, 1, 20) / 10.0;
			double interval = 90.0 / rate;
			double now = Stopwatch.GetElapsedTime(clockStart).TotalMilliseconds;
			if (!spawnedOnce)
			{
				spawnedOnce = true;
				lastSpawn = now - interval;
			}
			while (count < MaxDrops && now - lastSpawn > interval)
			{
				lastSpawn += interval;
				row[count] = -Random.Shared.Next(6);
				xPos[count] = Random.Shared.Next(18);
				hue[count] = Random.Shared.Next(360);
				speed[count] = (0.08 + Random.Shared.Next(100) / 400.0) * rate;
				count++;
			}
			for (int d = 0; d < count; d++)
			{
				for (int i = 0; i < Keymap.Length; i++)
				{
					KeyEntry key = Keymap[i];
					double dx = Math.Abs(GetKeyX(key) - xPos[d]);
					double level = 0.0;
					if (dx < 0.7)
					{
						double dy = Math.Abs((double)key.Row - row[d]);
						if (dy < 0.6)
						{
							level = (1.0 - dx / 0.7) * (1.0 - dy / 0.6);
							if (dx < 0.5 && row[d] > key.Row && key.Row > row[d] - 2.5)
							{
								level = Math.Max(level, (1.0 - (row[d] - key.Row) / 2.5) * 0.35);
							}
						}
					}
					if (row[d] >= 5.5 && key.Row > 4 && dx < 2.0)
					{
						level = Math.Max(level, (1.0 - dx / 2.0) * 0.6 * (row[d] - 5.0));
					}
					if (level <= 0.02) continue;
					HsvToRgb(hue[d], out byte r, out byte g, out byte b);
					RogWrite(buf, key.Offset,
						buf[key.Offset] + r * level,
						buf[key.Offset + 1] + g * level,
						buf[key.Offset + 2] + b * level);
				}
			}
		}, step =>
		{
			double frames = RogFrames(10.0, step);
			int alive = 0;
			for (int d = 0; d < count; d++)
			{
				row[d] += speed[d] * frames;
				if (row[d] >= 8.0) continue;
				if (alive != d)
				{
					row[alive] = row[d];
					xPos[alive] = xPos[d];
					hue[alive] = hue[d];
					speed[alive] = speed[d];
				}
				alive++;
			}
			count = alive;
		});
	}

	private void EffectRogStarfield(int gen)
	{
		int count = Keymap.Length;
		double[] phase = new double[count];
		double[] hue = new double[count];
		double[] level = new double[count];
		for (int i = 0; i < count; i++)
		{
			phase[i] = Random.Shared.Next(1000) / 40.0;
			hue[i] = Random.Shared.Next(360);
		}
		FrameLoop(gen, (byte[] buf) =>
		{
			for (int i = 0; i < count; i++)
			{
				HsvToRgb(hue[i], out byte r, out byte g, out byte b);
				RogWrite(buf, Keymap[i].Offset, r * level[i], g * level[i], b * level[i]);
			}
		}, step =>
		{
			double frames = RogFrames(15.0, step);
			double advance = 0.04 * (Math.Clamp(RogSpeed, 1, 20) / 10.0) * frames;
			double pFlash = 1.0 - Math.Pow(1.0 - 1.0 / 200.0, frames);
			double pHue = 1.0 - Math.Pow(1.0 - 1.0 / 400.0, frames);
			double smooth = 1.0 - Math.Pow(0.75, frames);
			for (int i = 0; i < count; i++)
			{
				phase[i] += advance;
				double target = 1.0;
				if (Random.Shared.NextDouble() >= pFlash)
				{
					double s = 0.5 * Math.Sin(phase[i]) + 0.5;
					target = s * s;
				}
				if (Random.Shared.NextDouble() < pHue) hue[i] = Random.Shared.Next(360);
				level[i] += (target - level[i]) * smooth;
			}
		});
	}

	private void EffectRogLaser(int gen)
	{
		double xpos = -2.0;
		int dir = 1;
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				double dx = GetKeyX(key) - xpos;
				double d = Math.Abs(dx);
				double level = 0.0;
				if (d < 0.8)
				{
					double t = 1.0 - d / 0.8;
					level = t * t;
				}
				double directed = dir == 1 ? -dx : dx;
				if (directed > 0.0 && directed < 5.0)
				{
					level = Math.Max(level, (1.0 - directed / 5.0) * 0.3);
				}
				if (level <= 0.0) continue;
				double pr = (byte)(int)((byte)(int)(100.0 * level * level) * level);
				double pg = (byte)(int)((byte)(int)(220.0 * level) * level);
				double pb = (byte)(int)(255.0 * level);
				RogWrite(buf, key.Offset, pr, pg, pb);
			}
		}, step =>
		{
			xpos += dir * RogPhase(0.18, 10.0, step);
			if (xpos > 20.0)
			{
				xpos = 20.0;
				dir = -1;
			}
			else if (xpos < -2.0)
			{
				xpos = -2.0;
				dir = 1;
			}
		});
	}

	private void EffectRogDualWave(int gen)
	{
		double t = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				double x = GetKeyX(key);
				double v1 = 0.5 * Math.Sin(0.6 * (x + key.Row) + t) + 0.5;
				double v2 = 0.5 * Math.Sin(0.6 * (x - key.Row) - 1.2 * t + 1.5) + 0.5;
				RogWrite(buf, key.Offset,
					153.0 * v2 + 180.0 * v1,
					80.0 * v1 + 140.0 * v2,
					255.0 * v1 + 60.0 * v2);
			}
		}, step =>
		{
			t += RogPhase(0.06, 10.0, step);
		});
	}

	private void EffectRogSnake(int gen)
	{
		double phase = 0.0;
		double hueShift = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				double x = GetKeyX(key);
				double pos = key.Row * 20.0 + ((key.Row & 1) != 0 ? 19.0 - x : x) - phase;
				if (pos < 0.0) pos += 140.0;
				if (pos >= 140.0) pos -= 140.0;
				if (pos >= 14.0) continue;
				double fall = 1.0 - pos / 14.0;
				fall *= fall;
				if (fall <= 0.0) continue;
				HsvToRgb(pos * 12.0 + hueShift, out byte r, out byte g, out byte b);
				RogWrite(buf, key.Offset, r * fall, g * fall, b * fall);
			}
		}, step =>
		{
			phase += RogPhase(0.35, 10.0, step);
			if (phase > 140.0) phase -= 140.0;
			hueShift = (hueShift + RogPhase(0.5, 10.0, step)) % 360.0;
		});
	}

	private void EffectRogSpectrum(int gen)
	{
		const int Cols = 18;
		double[] level = new double[Cols];
		double[] smooth = new double[Cols];
		double[] target = new double[Cols];
		long frame = 0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double rate = Math.Clamp(RogSpeed, 1, 20) / 10.0;
			int n = Math.Max(1, (int)(8.0 / rate));
			frame++;
			if (frame % n == 0)
			{
				for (int c = 0; c < Cols; c++)
				{
					double v = 2.0 * Math.Sin(0.5 * c + 0.1 * frame) + 1.0;
					if (Random.Shared.Next(100) <= 34) v += Random.Shared.Next(100) / 20.0;
					target[c] = Math.Min(v, 6.0);
				}
			}
			for (int c = 0; c < Cols; c++)
			{
				smooth[c] = 0.6 * smooth[c] + 0.3 * (target[c] - level[c]);
				level[c] = Math.Max(0.0, level[c] + rate * smooth[c]);
				target[c] *= 0.95;
			}
			for (int c = 0; c < Cols; c++)
			{
				int whole = (int)Math.Floor(level[c]);
				double frac = level[c] - whole;
				int minRow = 6 - whole;
				for (int row = 6; row >= 0 && row >= minRow; row--)
				{
					double intensity = row == minRow ? Math.Max(0.15, frac) : 1.0;
					HsvToRgb(120.0 - 18.0 * (6 - row), out byte r, out byte g, out byte b);
					foreach (KeyEntry key in Keymap)
					{
						if (key.Row != row) continue;
						if (Math.Abs(GetKeyX(key) - c - 0.5) >= 0.6) continue;
						RogWrite(buf, key.Offset, r * intensity, g * intensity, b * intensity);
					}
				}
			}
		}, _ => { });
	}

	private void EffectRogNeon(int gen)
	{
		double t = 0.0;
		byte[,] palette =
		{
			{ 255, 20, 147 },
			{ 0, 255, 255 },
			{ 180, 0, 255 },
			{ 50, 255, 120 },
			{ 255, 100, 0 }
		};
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				double x = GetKeyX(key);
				double q = (key.Row * 0.3 + x / 3.5 + t) % 5.0;
				if (q < 0.0) q += 5.0;
				int idx = (int)q;
				if (idx > 4) idx = 4;
				double frac = q - idx;
				int next = (idx + 1) % 5;
				double cr = palette[idx, 0] * (1.0 - frac) + palette[next, 0] * frac;
				double cg = palette[idx, 1] * (1.0 - frac) + palette[next, 1] * frac;
				double cb = palette[idx, 2] * (1.0 - frac) + palette[next, 2] * frac;
				double sin1 = Math.Sin(0.6 * x + 2.0 * t);
				double sin2 = Math.Sin(1.2 * key.Row - 1.5 * t);
				double level = 0.3 * sin1 + 0.15 * sin2 + 0.7;
				if (level < 0.3) level = 0.3;
				else if (level > 1.0) level = 1.0;
				RogWrite(buf, key.Offset,
					(byte)(int)cr * level,
					(byte)(int)cg * level,
					(byte)(int)cb * level);
			}
		}, step =>
		{
			t += RogPhase(0.018, 10.0, step);
		});
	}

	private void EffectRogFlame(int gen)
	{
		double[] heat = new double[140];
		double[] lives = new double[15];
		double[] ax = new double[15];
		double[] by = new double[15];
		double[] cv = new double[15];
		int active = 0;
		double simMs = 0.0;
		double lastSpawnMs = -1000000.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				int col = (int)(GetKeyX(key) + 0.5);
				int row = key.Row;
				if (col < 0 || col > 19 || row < 0 || row > 6) continue;
				double h = heat[row * 20 + col];
				if (h < 0.3) continue;
				double r;
				double g;
				double b;
				if (h < 0.6)
				{
					double u = (h - 0.3) / 0.3;
					r = (byte)(200 + (int)(55.0 * u));
					g = (byte)(int)(120.0 * u);
					b = 0.0;
				}
				else if (h < 0.9)
				{
					double u = (h - 0.6) / 0.3;
					r = 255.0;
					g = (byte)(120 + (int)(135.0 * u));
					b = (byte)(int)(50.0 * u);
				}
				else
				{
					double u = (h - 0.9) / 0.3;
					r = 255.0;
					g = 255.0;
					b = (byte)(50 + (int)(150.0 * u));
				}
				RogWrite(buf, key.Offset, r, g, b);
			}
			for (int i = 0; i < 15; i++)
			{
				if (lives[i] <= 0.0) continue;
				foreach (KeyEntry key in Keymap)
				{
					double dx = GetKeyX(key) - ax[i];
					double dy = key.Row - by[i];
					double d = Math.Sqrt(dx * dx + dy * dy);
					if (d >= 0.8) continue;
					double bright = (1.0 - d / 0.8) * lives[i];
					RogWrite(buf, key.Offset,
						buf[key.Offset] + 255.0 * bright,
						buf[key.Offset + 1] + 200.0 * bright,
						buf[key.Offset + 2] + 50.0 * bright);
				}
			}
		}, step =>
		{
			double rate = Math.Clamp(RogSpeed, 1, 20) / 10.0;
			double ms = Math.Clamp(15.0 / rate, 5.0, 80.0);
			double frames = RogFrames(15.0, step);
			int sub = Math.Max(1, (int)Math.Round(frames));
			int interval = (int)(80.0 / rate);
			for (int n = 0; n < sub; n++)
			{
				simMs += ms;
				for (int c = 0; c < 20; c++)
				{
					double v = heat[120 + c] + (Random.Shared.Next(100) / 40.0) * rate;
					heat[120 + c] = Math.Min(v, 1.5);
				}
				for (int r = 5; r >= 0; r--)
				{
					for (int c = 0; c < 20; c++)
					{
						double left = c > 0 ? heat[(r + 1) * 20 + c - 1] * 0.15 : 0.0;
						double right = c < 19 ? heat[(r + 1) * 20 + c + 1] * 0.15 : 0.0;
						double v = 0.4 * heat[r * 20 + c]
							+ 0.35 * heat[(r + 1) * 20 + c]
							+ left + right - 0.12;
						if (v < 0.0) v = 0.0;
						else if (v > 1.2) v = 1.2;
						heat[r * 20 + c] = v;
					}
				}
				if (active <= 14 && simMs - lastSpawnMs > interval)
				{
					for (int i = 0; i < 15; i++)
					{
						if (lives[i] > 0.0) continue;
						ax[i] = Random.Shared.Next(18) + 1;
						by[i] = 6.0;
						cv[i] = (Random.Shared.Next(100) - 50) / 200.0;
						lives[i] = 1.0;
						active++;
						lastSpawnMs = simMs;
						break;
					}
				}
				for (int i = 0; i < 15; i++)
				{
					if (lives[i] <= 0.0) continue;
					by[i] -= 0.15 * rate;
					ax[i] += cv[i];
					lives[i] -= 0.015 * rate;
					if (lives[i] <= 0.0) active--;
				}
				for (int c = 0; c < 20; c++)
				{
					heat[120 + c] *= 0.65;
				}
			}
		});
	}

	private void EffectRogIce(int gen)
	{
		int count = Keymap.Length;
		double[] phase = new double[count];
		for (int i = 0; i < count; i++)
		{
			phase[i] = Random.Shared.Next(100) / 50.0;
		}
		double t = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			for (int i = 0; i < count; i++)
			{
				KeyEntry key = Keymap[i];
				double x = GetKeyX(key);
				double row = key.Row;
				double v = 0.35
					+ 0.25 * Math.Sin(0.35 * x + 0.8 * t)
					+ 0.2 * Math.Sin(0.6 * row - 0.5 * t + 1.0)
					+ 0.2 * Math.Sin(0.25 * (x + row) + 0.3 * t);
				if (v < 0.1) v = 0.1;
				else if (v > 1.0) v = 1.0;
				double m = 0.5 * Math.Sin(phase[i]) + 0.5;
				double s = v + 0.2 * m * m;
				double r;
				double g;
				double b;
				if (s <= 1.0)
				{
					r = (byte)(int)((byte)(int)(80.0 * s + 100.0 * s * s) * s);
					g = (byte)(int)((byte)(int)(160.0 * s + 60.0 * s * s) * s);
					b = (byte)(int)(255.0 * s);
				}
				else
				{
					r = 180.0;
					g = 220.0;
					b = 255.0;
				}
				RogWrite(buf, key.Offset, r, g, b);
			}
		}, step =>
		{
			double rate = Math.Clamp(RogSpeed, 1, 20) / 10.0;
			double frames = RogFrames(10.0, step);
			t += 0.04 * rate * frames;
			double dp = 0.02 * rate * frames;
			for (int i = 0; i < count; i++)
			{
				phase[i] += dp;
			}
		});
	}

	private void EffectRogTypeWarm(int gen)
	{
		int count = Keymap.Length;
		double[] life = new double[count];
		int[] vk = new int[count];
		for (int i = 0; i < count; i++)
		{
			vk[i] = VirtualKeyFor(Keymap[i].Name);
		}
		FrameLoop(gen, (byte[] buf) =>
		{
			for (int i = 0; i < count; i++)
			{
				if (vk[i] <= 0) continue;
				bool down = UseGlobalInput || BuiltInKeyDownProvider == null
					? (GetAsyncKeyState(vk[i]) & 0x8000) != 0
					: BuiltInKeyDownProvider(vk[i]);
				if (down) life[i] = 1.0;
			}
			for (int i = 0; i < count; i++)
			{
				double l = life[i];
				if (l > 0.01)
				{
					byte r = (byte)(int)(255.0 * l);
					byte g = (byte)(int)((byte)(int)(220.0 * l + 30.0) * l);
					byte b = (byte)(int)((byte)(int)(100.0 * l * l) * l);
					RogWrite(buf, Keymap[i].Offset, r, g, b);
				}
				else if (RogRandom)
				{
					SetKey(buf, Keymap[i].Offset, 3, 5, 18);
				}
				else
				{
					double br = RogColor.R / 255.0;
					double bg = RogColor.G / 255.0;
					double bb = RogColor.B / 255.0;
					byte r = (byte)(int)(br * 5.884 + (1.0 - br) * 3.0);
					byte g = (byte)(int)(bg * 5.884 + (1.0 - bg) * 5.0);
					byte b = (byte)(int)(bb * 5.884 + (1.0 - bb) * 18.0);
					SetKey(buf, Keymap[i].Offset, r, g, b);
				}
			}
		}, step =>
		{
			double rate = Math.Clamp(RogSpeed, 1, 20) / 10.0;
			double decay = 0.018 * rate * RogFrames(10.0, step);
			for (int i = 0; i < count; i++)
			{
				if (life[i] <= 0.0) continue;
				life[i] = Math.Max(0.0, life[i] - decay);
			}
		});
	}

	private void EffectRogRainbowRotate(int gen)
	{
		double cx = 0.0;
		double cy = 0.0;
		foreach (KeyEntry key in Keymap)
		{
			cx += GetKeyX(key);
			cy += key.Row;
		}
		cx /= Keymap.Length;
		cy /= Keymap.Length;
		double t = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				double dx = GetKeyX(key) - cx;
				double dy = key.Row - cy;
				double dist = Math.Sqrt(dx * dx + dy * dy);
				double angle = Math.Atan2(dy, dx) * 180.0 / Math.PI;
				double deg = (angle + 2.0 * t + 360.0) % 360.0;
				if (deg < 0.0) deg += 360.0;
				double b = Math.Max(0.4, 0.7 + 0.3 * (1.0 - dist / 10.0));
				HsvToRgb(deg, out byte r, out byte g, out byte hb);
				RogWrite(buf, key.Offset,
					(byte)(int)(r * b),
					(byte)(int)(g * b),
					(byte)(int)(hb * b));
			}
		}, step =>
		{
			t += RogPhase(1.5, 10.0, step);
		});
	}

	private void EffectRogCrosshair(int gen)
	{
		double t = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				double dx = GetKeyX(key) - 10.0;
				double dy = key.Row - 3.0;
				double adx = Math.Abs(dx);
				double ady = Math.Abs(dy);
				double d = Math.Sqrt(dx * dx + dy * dy);
				double level = 0.0;
				double ring = Math.Abs(d - t);
				if (ring < 1.0) level = 1.0 - ring;
				double lim = t + 1.0;
				if (ady < 0.5 && adx < lim)
				{
					level = Math.Max(level, 0.7 * (1.0 - adx / lim));
				}
				if (adx < 0.5 && ady < lim)
				{
					level = Math.Max(level, 0.7 * (1.0 - ady / lim));
				}
				if (d < 1.2) level = Math.Max(level, 0.9 * (1.0 - d / 1.2));
				if (d > 4.5 && d < 6.0 && (adx < 1.5 || ady < 1.5))
				{
					level = Math.Max(level, 0.5 * (1.0 - Math.Abs(d - 5.25) / 0.75));
				}
				if (level <= 0.0) continue;
				byte r = (byte)(int)(255.0 * level);
				byte g = (byte)(int)((byte)(int)(60.0 * level + 40.0 * (1.0 - level)) * level);
				byte b = (byte)(int)((byte)(int)(20.0 * level) * level);
				RogWrite(buf, key.Offset, r, g, b);
			}
		}, step =>
		{
			t += RogPhase(0.12, 10.0, step);
			if (t > 8.0) t = 0.0;
		});
	}

	private void EffectRogScreenSync(int gen)
	{
		using var capture = new ScreenAmbientCapture();
		FrameLoop(gen, (byte[] buf) =>
		{
			if (capture.Ready && capture.Capture())
			{
				foreach (KeyEntry key in Keymap)
				{
					int r0 = key.Row, c0 = key.Col;
					int sumR = 0, sumG = 0, sumB = 0, n = 0;
					for (int dr = -1; dr <= 1; dr++)
					{
						int r = r0 + dr;
						if (r < 0 || r > 6) continue;
						int sy = Math.Clamp((int)((r + 0.5) * ScreenAmbientCapture.Height / 7.0), 0, ScreenAmbientCapture.Height - 1);
						for (int dc = -1; dc <= 1; dc++)
						{
							int c = c0 + dc;
							if (c < 0 || c > 19) continue;
							int sx = Math.Clamp((int)((c + 0.5) * ScreenAmbientCapture.Width / 20.0), 0, ScreenAmbientCapture.Width - 1);
							capture.Sample(sx, sy, out byte sb0, out byte sg0, out byte sr0);
							sumR += sr0;
							sumG += sg0;
							sumB += sb0;
							n++;
						}
					}
					RogWrite(buf, key.Offset, sumR / n, sumG / n, sumB / n);
				}
				return;
			}
			double s = 0.3 * (1.0 + Math.Sin(Environment.TickCount64 / 1000.0));
			byte sr = (byte)(int)(20.0 * s);
			byte sg = (byte)(int)(60.0 * s);
			byte sb = (byte)(int)(180.0 * s);
			foreach (KeyEntry key in Keymap)
			{
				RogWrite(buf, key.Offset, sr, sg, sb);
			}
		}, _ => { });
	}

	private void EffectRogPulse(int gen)
	{
		double cx = 0.0;
		double cy = 0.0;
		foreach (KeyEntry key in Keymap)
		{
			cx += GetKeyX(key);
			cy += key.Row;
		}
		cx /= Keymap.Length;
		cy /= Keymap.Length;
		double[] radii = { 0.0, 4.0, 8.0 };
		double t = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				double dx = GetKeyX(key) - cx;
				double dy = key.Row - cy;
				double dist = Math.Sqrt(dx * dx + dy * dy);
				for (int k = 0; k < 3; k++)
				{
					double delta = Math.Abs(dist - radii[k]);
					if (delta >= 1.5) continue;
					double b = 1.0 - delta / 1.5;
					b = b * b * 0.8;
					HsvToRgb(5.0 * t + 120.0 * k, out byte hr, out byte hg, out byte hb);
					RogWrite(buf, key.Offset,
						buf[key.Offset] + hr * b,
						buf[key.Offset + 1] + hg * b,
						buf[key.Offset + 2] + hb * b);
				}
				if (dist < 2.5)
				{
					double b = (1.0 - dist / 2.5) * 0.25;
					RogWrite(buf, key.Offset,
						buf[key.Offset] + 255.0 * b,
						buf[key.Offset + 1] + 200.0 * b,
						buf[key.Offset + 2] + 100.0 * b);
				}
			}
		}, step =>
		{
			double inc = RogPhase(0.12, 10.0, step);
			for (int k = 0; k < 3; k++)
			{
				radii[k] += inc;
				if (radii[k] > 10.0) radii[k] -= 12.0;
			}
			t += RogPhase(0.3, 10.0, step);
		});
	}

	private void EffectBreath(int gen)
	{
		FrameLoop(gen, (byte[] buf) =>
		{
			double raw = (Math.Sin(BreathState) + 1.0) / 2.0;
			int levels = Math.Max(2, BreathSmooth);
			double level = Math.Floor(raw * levels) / levels;
			byte r = (byte)(BreathColor.R * level);
			byte g = (byte)(BreathColor.G * level);
			byte b = (byte)(BreathColor.B * level);
			foreach (KeyEntry keyEntry in Keymap)
			{
				SetKey(buf, keyEntry.Offset, r, g, b);
			}
		}, step =>
		{
			BreathState += (double)BreathSpeed / 100.0 * step;
		});
	}

	private void EffectWave(int gen)
	{
		FrameLoop(gen, (byte[] buf) =>
		{
			double angle = (double)WaveAngle * Math.PI / 180.0;
			double dirX = Math.Cos(angle);
			double dirY = Math.Sin(angle);
			foreach (KeyEntry keyEntry in Keymap)
			{
				double proj = GetKeyX(keyEntry) * dirX + GetKeyY(keyEntry) * dirY;
				HsvToRgb(WaveState + proj * 15.0, out byte r, out byte g, out byte b);
				SetKey(buf, keyEntry.Offset, r, g, b);
			}
		}, step =>
		{
			WaveState += WaveSpeed * step;
		});
	}

	/// <summary>随机单点：整块键盘上同一时刻只亮一个随机键，短促渐灭后换下一个。</summary>
	private void EffectRandomDot(int gen)
	{
		var life = new double[Keymap.Length];
		var colors = new Color[Keymap.Length];
		int current = -1;
		_reactiveTick = 0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double progress = ReactiveProgress();
			if (current < 0 || life[current] <= 0.05)
			{
				if (current >= 0) life[current] = 0.0;
				current = Random.Shared.Next(Keymap.Length);
				colors[current] = HueToColor(Random.Shared.NextDouble() * 360.0);
				life[current] = 1.0;
			}
			double decay = (0.03 + (WaveSpeed - 4) * 0.004) * progress;
			for (int i = 0; i < Keymap.Length; i++)
			{
				if (life[i] <= 0.01) continue;
				SetKey(buf, Keymap[i].Offset, colors[i], life[i]);
				life[i] = Math.Max(0.0, life[i] - decay);
			}
		}, _ => { });
	}

	/// <summary>整板单色色相旋转（BetterRGB mode 11）。</summary>
	private void EffectFullRainbow(int gen)
	{
		double hue = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				HsvToRgb(hue, out byte r, out byte g, out byte b);
				SetKey(buf, key.Offset, r, g, b);
			}
		}, step =>
		{
			hue = (hue + step / 30.0 * (4.0 + RainbowSpeed * 2.0)) % 360.0;
		});
	}

	private sealed class TouchRippleEvent
	{
		internal bool Active;
		internal double X;
		internal double Y;
		internal byte R;
		internal byte G;
		internal byte B;
		internal double Elapsed;
	}

	/// <summary>按键触发环带扩散并随寿命淡出（BetterRGB mode 10）。</summary>
	private void EffectTouchRipple(int gen)
	{
		const int MaxEvents = 20;
		var events = new TouchRippleEvent[MaxEvents];
		for (int i = 0; i < MaxEvents; i++) events[i] = new TouchRippleEvent();
		var vk = new int[Keymap.Length];
		for (int i = 0; i < Keymap.Length; i++) vk[i] = VirtualKeyFor(Keymap[i].Name);
		var wasDown = new bool[Keymap.Length];
		int nextSlot = 0;
		double speed = 0.006 + TouchRippleSpeed * 0.0015;
		double width = 0.35 + TouchRippleWidth * 0.25;
		double lifetime = Math.Max(0.2, (2300.0 - TouchRippleSpeed * 120.0) / 1000.0);
		FrameLoop(gen, (byte[] buf) =>
		{
			for (int i = 0; i < Keymap.Length; i++)
			{
				if (vk[i] <= 0) continue;
				bool down = UseGlobalInput || BuiltInKeyDownProvider == null
					? (GetAsyncKeyState(vk[i]) & 0x8000) != 0
					: BuiltInKeyDownProvider(vk[i]);
				if (down && !wasDown[i])
				{
					TouchRippleEvent ev = events[nextSlot];
					ev.Active = true;
					ev.X = GetKeyX(Keymap[i]);
					ev.Y = GetKeyY(Keymap[i]);
					ev.Elapsed = 0.0;
					if (RippleRandom)
					{
						HsvToRgb(Random.Shared.Next(360), out ev.R, out ev.G, out ev.B);
					}
					else
					{
						ev.R = RippleColor.R;
						ev.G = RippleColor.G;
						ev.B = RippleColor.B;
					}
					nextSlot = (nextSlot + 1) % MaxEvents;
				}
				wasDown[i] = down;
			}
			for (int i = 0; i < Keymap.Length; i++)
			{
				double keyX = GetKeyX(Keymap[i]);
				double keyY = GetKeyY(Keymap[i]);
				double outR = 0.0, outG = 0.0, outB = 0.0;
				for (int e = 0; e < MaxEvents; e++)
				{
					TouchRippleEvent ev = events[e];
					if (!ev.Active) continue;
					if (ev.Elapsed >= lifetime)
					{
						ev.Active = false;
						continue;
					}
					double dx = keyX - ev.X;
					double dy = keyY - ev.Y;
					double radius = ev.Elapsed * speed;
					double band = 1.0 - Math.Abs(Math.Sqrt(dx * dx + dy * dy) - radius) / width;
					if (band <= 0.0) continue;
					double fade = 1.0 - ev.Elapsed / lifetime;
					double intensity = band * fade;
					outR += ev.R * intensity;
					outG += ev.G * intensity;
					outB += ev.B * intensity;
				}
				SetKey(buf, Keymap[i].Offset,
					(byte)Math.Min(255.0, outR), (byte)Math.Min(255.0, outG), (byte)Math.Min(255.0, outB));
			}
		}, step =>
		{
			double dt = step / 30.0;
			for (int e = 0; e < MaxEvents; e++)
			{
				if (events[e].Active) events[e].Elapsed += dt;
			}
		});
	}

	internal static void SamplePaletteLinear(Color[] colors, double phase, out double r, out double g, out double b)
	{
		double scaled = WrapUnit(phase) * 3.0;
		int first = (int)Math.Floor(scaled);
		if (first > 2) first = 2;
		int second = (first + 1) % 3;
		double mix = SmoothUnit(scaled - Math.Floor(scaled));
		Color a = colors[first];
		Color z = colors[second];
		r = SrgbToLinear(a.R) * (1.0 - mix) + SrgbToLinear(z.R) * mix;
		g = SrgbToLinear(a.G) * (1.0 - mix) + SrgbToLinear(z.G) * mix;
		b = SrgbToLinear(a.B) * (1.0 - mix) + SrgbToLinear(z.B) * mix;
	}

	private void EffectQuicksand(int gen)
	{
		const int Samples = 4;
		double[] sampleX = { -0.28, 0.28, -0.28, 0.28 };
		double[] sampleY = { -0.22, -0.22, 0.22, 0.22 };
		double seconds = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double speed = 0.22 + QuicksandSpeed * 0.16;
			double wavelength = 1.15 + QuicksandScale * 0.42;
			double flow = seconds * speed;
			for (int i = 0; i < Keymap.Length; i++)
			{
				double sumR = 0.0, sumG = 0.0, sumB = 0.0;
				for (int s = 0; s < Samples; s++)
				{
					double x = GetKeyX(Keymap[i]) + sampleX[s];
					double y = GetKeyY(Keymap[i]) + sampleY[s];
					double warpedY = y - flow
						+ 0.24 * Math.Sin(x * 0.68 + flow * 0.55)
						+ 0.10 * Math.Sin(x * 1.73 - flow * 0.31);
					double band = warpedY / wavelength;
					double phase = band + x * 0.035;
					double curtain = (Math.Sin(band * 2.0 * Math.PI) + 1.0) * 0.5;
					double intensity = 0.08 + 0.92 * SmoothUnit(curtain);
					double grain = 0.90 + 0.10 * Math.Sin(x * 2.41 + y * 3.17 + flow * 1.2);
					SamplePaletteLinear(QuicksandColors, phase, out double r, out double g, out double b);
					sumR += r * intensity * grain;
					sumG += g * intensity * grain;
					sumB += b * intensity * grain;
				}
				SetKeyLinear(buf, Keymap[i].Offset, sumR / Samples, sumG / Samples, sumB / Samples);
			}
		}, step =>
		{
			seconds += step / 30.0;
		});
	}

	private static int EffectVisualRow(KeyEntry key)
	{
		return key.Name switch
		{
			"Enter" => 3,
			"Backslash" => 2,
			"ArrowLeft" or "ArrowDown" or "ArrowRight" => 6,
			_ => key.Row
		};
	}

	private sealed class TouchCurrentEvent
	{
		internal bool Active;
		internal int Row;
		internal double OriginX;
		internal double PalettePhase;
		internal double Elapsed;
	}

	/// <summary>按行并行的电流条带（BetterRGB mode 13）。</summary>
	private void EffectCurrent(int gen)
	{
		double[] sampleX = { -0.44, -0.31, -0.19, -0.06, 0.06, 0.19, 0.31, 0.44 };
		var prevR = new double[Keymap.Length];
		var prevG = new double[Keymap.Length];
		var prevB = new double[Keymap.Length];
		double seconds = 0.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double travelSpeed = 0.50 + CurrentSpeed * 0.40;
			double width = CurrentWidth;
			double cycle = 22.0 + width;
			for (int i = 0; i < Keymap.Length; i++)
			{
				int row = EffectVisualRow(Keymap[i]);
				double sumR = 0.0, sumG = 0.0, sumB = 0.0;
				for (int s = 0; s < 8; s++)
				{
					double x = GetKeyX(Keymap[i]) + sampleX[s];
					double travelX = (row & 1) != 0 ? 19.0 - x : x;
					double head = (seconds * travelSpeed + row * 3.35) % cycle - width;
					double behind = head - travelX;
					double intensity = 0.0;
					if (behind > -0.75 && behind < width + 0.75)
					{
						double headCover = behind < 0.0 ? SmoothUnit((behind + 0.75) / 0.75) : 1.0;
						double tailCover = behind > width ? SmoothUnit((width + 0.75 - behind) / 0.75) : 1.0;
						double decay = behind > 0.0 ? behind : 0.0;
						intensity = Math.Exp(-decay / (0.42 * width + 0.45)) * headCover * tailCover;
					}
					double phase = (double)row / 7.0 + travelX * 0.045 + seconds * 0.075;
					SamplePaletteLinear(CurrentColors, phase, out double r, out double g, out double b);
					sumR += r * intensity;
					sumG += g * intensity;
					sumB += b * intensity;
				}
				double targetR = sumR / 8.0;
				double targetG = sumG / 8.0;
				double targetB = sumB / 8.0;
				double targetLevel = targetR + targetG + targetB;
				double previousLevel = prevR[i] + prevG[i] + prevB[i];
				double smoothing = targetLevel > previousLevel ? 0.30 : 0.14;
				prevR[i] += (targetR - prevR[i]) * smoothing;
				prevG[i] += (targetG - prevG[i]) * smoothing;
				prevB[i] += (targetB - prevB[i]) * smoothing;
				SetKeyLinear(buf, Keymap[i].Offset, prevR[i], prevG[i], prevB[i]);
			}
		}, step =>
		{
			seconds += step / 30.0;
		});
	}

	/// <summary>按键所在行向两侧扩散的电流（BetterRGB mode 14）。</summary>
	private void EffectTouchCurrent(int gen)
	{
		const int MaxEvents = 20;
		const int Samples = 4;
		double[] sampleX = { -0.28, 0.28, -0.28, 0.28 };
		var events = new TouchCurrentEvent[MaxEvents];
		for (int i = 0; i < MaxEvents; i++) events[i] = new TouchCurrentEvent();
		var vk = new int[Keymap.Length];
		for (int i = 0; i < Keymap.Length; i++) vk[i] = VirtualKeyFor(Keymap[i].Name);
		var wasDown = new bool[Keymap.Length];
		int nextSlot = 0;
		FrameLoop(gen, (byte[] buf) =>
		{
			for (int i = 0; i < Keymap.Length; i++)
			{
				if (vk[i] <= 0) continue;
				bool down = UseGlobalInput || BuiltInKeyDownProvider == null
					? (GetAsyncKeyState(vk[i]) & 0x8000) != 0
					: BuiltInKeyDownProvider(vk[i]);
				if (down && !wasDown[i])
				{
					TouchCurrentEvent ev = events[nextSlot];
					ev.Active = true;
					ev.Row = EffectVisualRow(Keymap[i]);
					ev.OriginX = GetKeyX(Keymap[i]);
					ev.PalettePhase = Random.Shared.NextDouble();
					ev.Elapsed = 0.0;
					nextSlot = (nextSlot + 1) % MaxEvents;
				}
				wasDown[i] = down;
			}
			double travelSpeed = 0.75 + TouchCurrentSpeed * 0.58;
			double sigma = 0.20 + TouchCurrentWidth * 0.20;
			double lifetime = (21.0 + sigma * 3.0) / travelSpeed;
			for (int i = 0; i < Keymap.Length; i++)
			{
				double sumR = 0.0, sumG = 0.0, sumB = 0.0;
				int row = EffectVisualRow(Keymap[i]);
				for (int s = 0; s < Samples; s++)
				{
					double sampleR = 0.0, sampleG = 0.0, sampleB = 0.0;
					double x = GetKeyX(Keymap[i]) + sampleX[s];
					for (int e = 0; e < MaxEvents; e++)
					{
						TouchCurrentEvent ev = events[e];
						if (!ev.Active || ev.Row != row) continue;
						if (ev.Elapsed >= lifetime)
						{
							ev.Active = false;
							continue;
						}
						double radius = ev.Elapsed * travelSpeed;
						double delta = Math.Abs(Math.Abs(x - ev.OriginX) - radius);
						double intensity = Math.Exp(-(delta * delta) / (2.0 * sigma * sigma));
						double edgeFade = 1.0 - SmoothUnit(ev.Elapsed / lifetime);
						double phase = ev.PalettePhase + (x - ev.OriginX) * 0.045 + ev.Elapsed * 0.12;
						SamplePaletteLinear(TouchCurrentColors, phase, out double r, out double g, out double b);
						sampleR += r * intensity * edgeFade;
						sampleG += g * intensity * edgeFade;
						sampleB += b * intensity * edgeFade;
					}
					sumR += Math.Min(1.0, sampleR);
					sumG += Math.Min(1.0, sampleG);
					sumB += Math.Min(1.0, sampleB);
				}
				SetKeyLinear(buf, Keymap[i].Offset, sumR / Samples, sumG / Samples, sumB / Samples);
			}
		}, step =>
		{
			double dt = step / 30.0;
			for (int e = 0; e < MaxEvents; e++)
			{
				if (events[e].Active) events[e].Elapsed += dt;
			}
		});
	}

	private void EffectScreenAmbient(int gen)
	{
		using var capture = new ScreenAmbientCapture();
		var prevR = new double[Keymap.Length];
		var prevG = new double[Keymap.Length];
		var prevB = new double[Keymap.Length];
		bool initialized = false;
		if (!capture.Ready)
		{
			_stream?.SetFeature(new byte[512]);
			return;
		}
		int radius = Math.Clamp(AmbientBlur, 1, 8);
		double response = 0.08 + Math.Clamp(AmbientResponse, 1, 10) * 0.052;
		FrameLoop(gen, (byte[] buf) =>
		{
			if (!capture.Capture())
			{
				return;
			}
			for (int i = 0; i < Keymap.Length; i++)
			{
				double keyX = GetKeyX(Keymap[i]);
				double keyY = GetKeyY(Keymap[i]);
				int centerX = (int)(keyX / 19.0 * (ScreenAmbientCapture.Width - 1) + 0.5);
				int centerY = (int)(keyY / 5.25 * (ScreenAmbientCapture.Height - 1) + 0.5);
				centerX = Math.Clamp(centerX, 0, ScreenAmbientCapture.Width - 1);
				centerY = Math.Clamp(centerY, 0, ScreenAmbientCapture.Height - 1);
				double sumR = 0.0, sumG = 0.0, sumB = 0.0, sumWeight = 0.0;
				for (int dy = -radius; dy <= radius; dy++)
				{
					int sy = centerY + dy;
					if (sy < 0 || sy >= ScreenAmbientCapture.Height) continue;
					for (int dx = -radius; dx <= radius; dx++)
					{
						int sx = centerX + dx;
						if (sx < 0 || sx >= ScreenAmbientCapture.Width) continue;
						double weight = 1.0 - Math.Sqrt(dx * dx + dy * dy) / (radius + 1.0);
						if (weight <= 0.0) continue;
						capture.Sample(sx, sy, out byte b, out byte g, out byte r);
						sumR += SrgbToLinear(r) * weight;
						sumG += SrgbToLinear(g) * weight;
						sumB += SrgbToLinear(b) * weight;
						sumWeight += weight;
					}
				}
				double targetR = sumWeight > 0.0 ? sumR / sumWeight : 0.0;
				double targetG = sumWeight > 0.0 ? sumG / sumWeight : 0.0;
				double targetB = sumWeight > 0.0 ? sumB / sumWeight : 0.0;
				if (!initialized)
				{
					prevR[i] = targetR;
					prevG[i] = targetG;
					prevB[i] = targetB;
				}
				else
				{
					prevR[i] += (targetR - prevR[i]) * response;
					prevG[i] += (targetG - prevG[i]) * response;
					prevB[i] += (targetB - prevB[i]) * response;
				}
				SetKeyLinear(buf, Keymap[i].Offset, prevR[i], prevG[i], prevB[i]);
			}
			initialized = true;
		}, _ => { });
	}

	private (double X, double Row) GetKeyboardCenter()
	{
		double x = 0.0;
		double row = 0.0;
		foreach (KeyEntry key in Keymap)
		{
			x += GetKeyX(key);
			row += key.Row;
		}
		int count = Math.Max(1, Keymap.Length);
		return (x / count, row / count);
	}

	/// <summary>波浪：单色波峰沿 Angle 方向扫过，亮度起伏。</summary>
	private void EffectLocalWave(int gen)
	{
		FrameLoop(gen, (byte[] buf) =>
		{
			double angle = (double)WaveAngle * Math.PI / 180.0;
			double along = Math.Cos(angle);
			double across = Math.Sin(angle);
			Color color = StaticColor;
			foreach (KeyEntry key in Keymap)
			{
				double phase = (GetKeyX(key) * along + (double)key.Row * across) * 0.5 - WaveState;
				double level = 0.3 + 0.7 * (Math.Sin(phase) + 1.0) / 2.0;
				SetKey(buf, key.Offset, color, level);
			}
		}, step =>
		{
			WaveState += WaveSpeed * 0.07 * step;
		});
	}

	/// <summary>涟漪：沿左右方向排开多个环心，每个环心只有一圈在扩，彼此错开（固件 6 的形态）。</summary>
	/// <remarks>不是从两侧边缘起环，也不是单点叠三环 —— 多个环心横排、各自单环连续外扩，
	/// 到边缘淡出后从本环心重来，视觉上才是「一片水面多点涟漪」。</remarks>
	private void EffectLocalRipple(int gen)
	{
		const int Sources = 4;
		const double MaxRadius = 9.0;
		double leftX = double.MaxValue;
		double rightX = double.MinValue;
		double midRow = 0.0;
		foreach (KeyEntry key in Keymap)
		{
			double x = GetKeyX(key);
			leftX = Math.Min(leftX, x);
			rightX = Math.Max(rightX, x);
			midRow += key.Row;
		}
		midRow /= Math.Max(1, Keymap.Length);
		double[] centers = new double[Sources];
		double[] radii = new double[Sources];
		for (int i = 0; i < Sources; i++)
		{
			// 环心横排在 x 的 1/8…7/8 处，避开左右边缘（贴边起环会像两条竖线）。
			centers[i] = (leftX + (rightX - leftX) * (i + 0.5) / Sources) * 0.62;
			// 初相位错开，避免所有环同时归零造成「一跳一跳」。
			radii[i] = MaxRadius * i / Sources;
		}
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				double dx = GetKeyX(key) * 0.62;
				double dy = (double)key.Row - midRow;
				double best = 0.0;
				for (int i = 0; i < Sources; i++)
				{
					double delta = Math.Sqrt((dx - centers[i]) * (dx - centers[i]) + dy * dy) - radii[i];
					double fade = 1.0 - radii[i] / MaxRadius;
					if (fade <= 0.0) continue;
					double level = Math.Exp(-delta * delta / 4.5) * fade;
					if (level > best) best = level;
				}
				if (best <= 0.02) continue;
				SetKey(buf, key.Offset, StaticColor, best);
			}
		}, step =>
		{
			double delta = 0.12 * (1.0 + (RippleOSpeed - 4) * 0.12) * step;
			for (int i = 0; i < Sources; i++)
			{
				radii[i] += delta;
				if (radii[i] > MaxRadius) radii[i] -= MaxRadius;
			}
		});
	}

	/// <summary>跑马：彩色彗尾从 Esc 起按键序（行优先）推进，带外留淡彩虹底色。</summary>
	private void EffectMarquee(int gen)
	{
		int count = Keymap.Length;
		// 色相沿键序绕 3 圈：102 键正好 1080°，走完一轮回到 Esc 时不跳色。
		const double TurnsPerSweep = 1080.0;
		double hueStep = TurnsPerSweep / count;
		FrameLoop(gen, (byte[] buf) =>
		{
			double phase = MarqueeState % count;
			if (phase < 0.0) phase += count;
			for (int i = 0; i < count; i++)
			{
				KeyEntry key = Keymap[i];
				double behind = i - phase;
				if (behind < 0.0) behind += count;
				double level = behind < 3.0 ? 1.0 : 0.14 + 0.9 * Math.Exp(-(behind - 3.0) / 4.5);
				HsvToRgb((i - phase) * hueStep, out byte r, out byte g, out byte b);
				SetKey(buf, key.Offset, Color.FromArgb(r, g, b), Math.Clamp(level, 0.0, 1.0));
			}
		}, step =>
		{
			MarqueeState += (0.6 + (WaveSpeed - 4) * 0.08) * step;
		});
	}

	/// <summary>极光：青绿到蓝紫的宽色带沿对角缓慢漂移。</summary>
	private void EffectAurora(int gen)
	{
		FrameLoop(gen, (byte[] buf) =>
		{
			foreach (KeyEntry key in Keymap)
			{
				double x = GetKeyX(key);
				double row = (double)key.Row;
				double band = Math.Sin(x * 0.18 + row * 0.35 - AuroraState);
				double drift = Math.Sin(x * 0.07 - row * 0.22 + AuroraState * 0.6);
				HsvToRgb(150.0 + band * 30.0 + drift * 25.0, out byte r, out byte g, out byte b);
				SetKey(buf, key.Offset, Color.FromArgb(r, g, b), 0.35 + 0.45 * (drift * 0.5 + 0.5));
			}
		}, step =>
		{
			AuroraState += (0.025 + (WaveSpeed - 4) * 0.004) * step;
		});
	}

	private void EffectWheel(int gen)
	{
		var (cx, cy) = GetWheelCenter();
		FrameLoop(gen, (byte[] buf) =>
		{
			double dirMul = WheelReverse ? -1.0 : 1.0;
			foreach (KeyEntry keyEntry in Keymap)
			{
				double x = GetKeyX(keyEntry) - cx;
				double y = GetKeyY(keyEntry) - cy;
				double angleDeg = Math.Atan2(y, x) * 180.0 / Math.PI;
				HsvToRgb(WheelState * dirMul + angleDeg, out byte r, out byte g, out byte b);
				SetKey(buf, keyEntry.Offset, r, g, b);
			}
		}, step =>
		{
			WheelState += WheelSpeed * step;
		});
	}

	internal static (double X, double Y) GetWheelCenter()
	{
		double x = 0.0;
		double y = 0.0;
		foreach (KeyEntry key in Keymap)
		{
			x += GetKeyX(key);
			y += GetKeyY(key);
		}
		return (x / Keymap.Length, y / Keymap.Length);
	}

	private void EffectSparkle(int gen)
	{
		double[] age = new double[Keymap.Length];
		double[] duration = new double[Keymap.Length];
		byte[] rr = new byte[Keymap.Length];
		byte[] gg = new byte[Keymap.Length];
		byte[] bb = new byte[Keymap.Length];
		FrameLoop(gen, (byte[] buf) =>
		{
			int target = Math.Clamp(SparkleDensity, 0, 20);
			int speed = SparkleSpeed;
			double lifeDuration = 70.0 - speed * 5.0;
			if (lifeDuration < 18.0) lifeDuration = 18.0;
			int aliveCount = 0;
			for (int i = 0; i < Keymap.Length; i++)
			{
				if (age[i] > 0.0) aliveCount++;
			}
			for (int n = 0; n < target - aliveCount; n++)
			{
				int idx = -1;
				for (int attempt = 0; attempt < 20; attempt++)
				{
					int c = Random.Shared.Next(Keymap.Length);
					if (age[c] == 0.0)
					{
						idx = c;
						break;
					}
				}
				if (idx < 0) break;
				age[idx] = 1.0;
				duration[idx] = lifeDuration + Random.Shared.Next(12);
				HsvToRgb(Random.Shared.Next(360), out rr[idx], out gg[idx], out bb[idx]);
			}
			for (int i = 0; i < Keymap.Length; i++)
			{
				if (age[i] <= 0.0) continue;
				double progress = age[i] / duration[i];
				double envelope = Math.Sin(Math.PI * progress);
				envelope *= envelope;
				SetKeyLinear(buf, Keymap[i].Offset,
					SrgbToLinear(rr[i]) * envelope,
					SrgbToLinear(gg[i]) * envelope,
					SrgbToLinear(bb[i]) * envelope);
			}
		}, step =>
		{
			for (int i = 0; i < Keymap.Length; i++)
			{
				if (age[i] <= 0.0) continue;
				age[i] += step;
				if (age[i] >= duration[i]) age[i] = 0.0;
			}
		});
	}

	private void EffectReactive(int gen)
	{
		var wasDown = new bool[Keymap.Length];
		var vk = new int[Keymap.Length];
		for (int i = 0; i < Keymap.Length; i++)
		{
			vk[i] = VirtualKeyFor(Keymap[i].Name);
		}
		var fadeLife = new double[Keymap.Length];
		var rr = new byte[Keymap.Length];
		var gg = new byte[Keymap.Length];
		var bb = new byte[Keymap.Length];
		double curStep = 1.0;
		_reactiveTick = 0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double duration = Math.Max(1, ReactiveDuration);
			for (int i = 0; i < Keymap.Length; i++)
			{
				if (vk[i] <= 0) continue;
				bool keyDown = UseGlobalInput || BuiltInKeyDownProvider == null
					? (GetAsyncKeyState(vk[i]) & 0x8000) != 0
					: BuiltInKeyDownProvider(vk[i]);
				if (keyDown)
				{
					if (!wasDown[i])
					{
						if (ReactiveRandom)
						{
							rr[i] = (byte)Random.Shared.Next(256);
							gg[i] = (byte)Random.Shared.Next(256);
							bb[i] = (byte)Random.Shared.Next(256);
						}
						else
						{
							rr[i] = ReactiveColor.R;
							gg[i] = ReactiveColor.G;
							bb[i] = ReactiveColor.B;
						}
					}
					wasDown[i] = true;
					fadeLife[i] = duration;
				}
				else
				{
					wasDown[i] = false;
				}
			}
			for (int i = 0; i < Keymap.Length; i++)
			{
				if (vk[i] <= 0) continue;
				if (wasDown[i])
				{
					SetKey(buf, Keymap[i].Offset, rr[i], gg[i], bb[i]);
				}
				else if (fadeLife[i] > 0.0)
				{
					double fade = fadeLife[i] / duration;
					SetKey(buf, Keymap[i].Offset, (byte)(rr[i] * fade), (byte)(gg[i] * fade), (byte)(bb[i] * fade));
					fadeLife[i] = Math.Max(0.0, fadeLife[i] - curStep);
				}
			}
		}, step =>
		{
			curStep = step;
		});
	}

	private long _reactiveTick;

	private double ReactiveProgress()
	{
		long now = Stopwatch.GetTimestamp();
		if (_reactiveTick == 0L)
		{
			_reactiveTick = now;
			return 1.0;
		}
		double seconds = (double)(now - _reactiveTick) / Stopwatch.Frequency;
		_reactiveTick = now;
		return Math.Clamp(seconds * Math.Max(1, TargetFps), 0.5, 2.0);
	}

	/// <summary>按键位置起彩色涟漪：半宽 2.2、全亮半径 20、衰减 6、gamma 0.65。</summary>
	private void EffectColorfulRipple(int gen)
	{
		const int RippleSpeed = 5;
		var vk = new int[Keymap.Length];
		for (int i = 0; i < Keymap.Length; i++)
		{
			vk[i] = VirtualKeyFor(Keymap[i].Name);
		}
		var held = new bool[Keymap.Length];
		var ripples = new List<RippleMark>(8);
		_reactiveTick = 0;
		int frames = 0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double progress = ReactiveProgress();
			int pressed = 0;
			for (int i = 0; i < Keymap.Length; i++)
			{
				if (vk[i] <= 0) continue;
				bool keyDown = UseGlobalInput || BuiltInKeyDownProvider == null
					? (GetAsyncKeyState(vk[i]) & 0x8000) != 0
					: BuiltInKeyDownProvider(vk[i]);
				if (!keyDown)
				{
					held[i] = false;
					continue;
				}
				pressed++;
				if (held[i]) continue;
				held[i] = true;
				ripples.Add(new RippleMark(GetKeyX(Keymap[i]), Keymap[i].Row, Random.Shared.NextDouble() * 360.0));
				if (ripples.Count > 8) ripples.RemoveAt(0);
			}
			double frameMax = 0.0;
			for (int i = 0; i < Keymap.Length; i++)
			{
				double x = GetKeyX(Keymap[i]);
				double best = 0.0;
				Color color = Color.Black;
				foreach (RippleMark ripple in ripples)
				{
					double dx = x - ripple.X;
					double dy = ((double)Keymap[i].Row - ripple.Y) * 2.1;
					double distance = Math.Sqrt(dx * dx + dy * dy);
					double lit = RippleIntensity(distance, ripple.Radius, ripple.Opacity);
					if (lit <= best) continue;
					best = lit;
					color = HueToColor(ripple.Hue + distance * 18.0 + ripple.Radius * 7.0);
				}
				if (best > 0.01)
				{
					SetKey(buf, Keymap[i].Offset, color, best);
					if (best > frameMax) frameMax = best;
				}
			}
			if (++frames <= 3 || pressed > 0)
			{
				Logger.WriteError($"[ripple] frame={frames} pressed={pressed} rings={ripples.Count} max={frameMax:0.00}");
			}
			double expansion = RippleExpansion(RippleSpeed, progress);
			for (int i = ripples.Count - 1; i >= 0; i--)
			{
				ripples[i].Radius += expansion;
				ripples[i].Opacity = RippleOpacity(ripples[i].Radius);
				if (ripples[i].Opacity <= 0.01) ripples.RemoveAt(i);
			}
		}, _ => { });
	}

	internal static double RippleExpansion(int speed, double progress) =>
		(0.09 + Math.Clamp(speed, 1, 20) * 0.045) * progress;

	internal static double RippleOpacity(double radius) =>
		radius <= 20.0 ? 1.0 : Math.Max(0.0, 1.0 - (radius - 20.0) / 6.0);

	internal static double RippleIntensity(double distance, double radius, double opacity)
	{
		double ring = Math.Abs(distance - radius);
		double falloff = Math.Max(0.0, 1.0 - ring / 2.2) * opacity;
		return falloff > 0.0 ? Math.Pow(falloff, 0.65) : 0.0;
	}

	private sealed class RippleMark(double x, double y, double hue)
	{
		internal double X { get; } = x;
		internal double Y { get; } = y;
		internal double Hue { get; } = hue;
		internal double Radius { get; set; }
		internal double Opacity { get; set; } = 1.0;
	}

	/// <summary>音频联动：输出回环频谱按列映射到键位高度。</summary>
	private void EffectAudioReactive(int gen)
	{
		AudioSpectrumSource? spectrum;
		try
		{
			spectrum = new AudioSpectrumSource();
		}
		catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or NotSupportedException)
		{
			Logger.WriteError("[audio-fx] 回环不可用：" + ex.Message);
			spectrum = null;
		}
		if (spectrum == null)
		{
			_stream?.SetFeature(new byte[512]);
			return;
		}
		using (spectrum)
		{
			if (!spectrum.IsActive)
			{
				_stream?.SetFeature(new byte[512]);
				return;
			}
			double[] columns = Keymap.Select(item => GetKeyX(item)).Distinct().OrderBy(item => item).ToArray();
			int bandCount = columns.Length;
			int[] bandOf = new int[Keymap.Length];
			for (int i = 0; i < Keymap.Length; i++)
			{
				bandOf[i] = Array.IndexOf(columns, GetKeyX(Keymap[i]));
			}
			var shown = new double[bandCount];
			var previous = new double[bandCount];
			var target = new double[bandCount];
			var bands = new float[bandCount];
			double peak = 0.0;
			double average = 0.0;
			double strength = Math.Clamp(AppConfig.Get("audio_strength", 50) / 100.0, 0.1, 2.0);
			Color[] palette = AudioPalette();
			_reactiveTick = 0;
			int audioFrames = 0;
			Logger.WriteError($"[audio-fx] start bands={bandCount} active={spectrum.IsActive}");
			FrameLoop(gen, (byte[] buf) =>
			{
				double progress = ReactiveProgress();
				spectrum.ReadSpectrum(bands);
				if (++audioFrames <= 5 || audioFrames % 300 == 0)
				{
					float maxBand = 0f;
					for (int i = 0; i < bandCount; i++) maxBand = Math.Max(maxBand, bands[i]);
					Logger.WriteError($"[audio-fx] frame={audioFrames} max={maxBand:0.00}");
				}
				for (int i = 0; i < bandCount; i++)
				{
					target[i] = AudioColumnShape(bands, i, strength);
				}
				double mean = 0.0;
				double delta = 0.0;
				for (int i = 0; i < bandCount; i++)
				{
					mean += target[i];
					delta += Math.Max(0.0, target[i] - previous[i]);
					previous[i] = target[i];
				}
				mean /= Math.Max(1, bandCount);
				delta /= Math.Max(1, bandCount);
				double energy = Math.Clamp(delta * 5.0 + Math.Abs(mean - average) * 3.0, 0.0, 1.0);
				average = mean;
				peak += (energy - peak) * (1.0 - Math.Pow(energy > peak ? 0.72 : 0.94, progress));
				double rise = (0.075 + peak * 0.12) * progress * (strength * 1.35);
				double fall = (0.025 + peak * 0.065) * progress * (strength * 1.35);
				for (int i = 0; i < bandCount; i++)
				{
					shown[i] = target[i] > shown[i]
						? Math.Min(target[i], shown[i] + rise)
						: Math.Max(target[i], shown[i] - fall);
				}
				for (int i = 0; i < Keymap.Length; i++)
				{
					int band = bandOf[i];
					if (band < 0) continue;
					double lit = AudioKeyLit(shown[band], Keymap[i].Row);
					if (lit > 0.01)
					{
						SetKey(buf, Keymap[i].Offset, palette[band % palette.Length], lit);
					}
				}
			}, _ => { });
		}
	}

	/// <summary>音频列配色：audio_colors = 逗号分隔 RRGGBB，缺省用内置八色。</summary>
	private static Color[] AudioPalette()
	{
		var colors = new List<Color>();
		foreach (string item in (AppConfig.GetString("audio_colors", "") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
		{
			string hex = item.Trim();
			if (hex.Length != 6 || !int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out int rgb)) continue;
			colors.Add(Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255));
		}
		return colors.Count > 0 ? colors.ToArray() : AudioColumnColors;
	}

	private static readonly Color[] AudioColumnColors =
	{
		Color.FromArgb(0, 160, 255), Color.FromArgb(0, 220, 220), Color.FromArgb(120, 255, 120),
		Color.FromArgb(255, 220, 80), Color.FromArgb(255, 140, 60), Color.FromArgb(255, 80, 140),
		Color.FromArgb(190, 90, 255), Color.FromArgb(80, 150, 255)
	};

	/// <summary>单列频谱整形：邻带加权、列位渐亮、中段微凸、末端提亮，再按强度压曲线。</summary>
	internal static double AudioColumnShape(float[] bands, int index, double strength)
	{
		int count = bands.Length;
		double weighted = bands[index] * 0.68;
		double weight = 0.68;
		if (index > 0)
		{
			weighted += bands[index - 1] * 0.16;
			weight += 0.16;
		}
		if (index + 1 < count)
		{
			weighted += bands[index + 1] * 0.16;
			weight += 0.16;
		}
		double position = (double)index / Math.Max(1, count - 1);
		double ramp = 0.92 + position * 0.08;
		double centered = (position - 0.52) / 0.24;
		double bump = 1.0 + 0.07 * Math.Exp(-centered * centered);
		double edge = index >= count - 2 ? 1.08 : 1.0;
		double value = Math.Clamp(weighted / weight * ramp * bump * edge, 0.0, 1.0);
		if (value > 0.0 && value < 1.0)
		{
			double gamma = 0.75 + Math.Clamp(strength, 0.1, 2.0) * 0.25;
			double raised = Math.Pow(value, gamma);
			double lowered = Math.Pow(1.0 - value, gamma);
			value = raised / (raised + lowered);
		}
		return value;
	}

	/// <summary>列能量 → 键位亮度：按行高从上往下点亮。</summary>
	internal static double AudioKeyLit(double level, int row)
	{
		double lit = Math.Clamp(level * 8.6 - (6.0 - row), 0.0, 1.0);
		return lit > 0.01 ? Math.Pow(lit, 0.82) : 0.0;
	}

	private void EffectLightning(int gen)
	{
		double[] headPos = new double[4];
		double[] boltX = new double[4];
		double[] bendSeed = new double[4];
		double[] countdown = new double[4];
		for (int i = 0; i < 4; i++)
		{
			headPos[i] = 100.0;
			boltX[i] = 10.0;
			bendSeed[i] = Random.Shared.Next(628) / 100.0;
			countdown[i] = 10 + Random.Shared.Next(30);
		}
		double[] bright = new double[Keymap.Length];
		double[] previous = new double[Keymap.Length];
		double curStep = 1.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double speed = 0.05 + (double)LightningSpeed * 0.08;
			double bandWidth = 0.4 + (double)LightningSmooth * 0.15;
			double tailLen = bandWidth * 2.5;
			double finishPos = 6.0 + tailLen + 0.5;
			double xSigma = 0.18 + (double)LightningWidth * 0.10;
			int concurrent = Math.Clamp(LightningConcurrent, 1, 4);
			Array.Clear(bright);
			for (int s = 0; s < concurrent; s++)
			{
				if (headPos[s] > finishPos)
				{
					countdown[s] -= curStep;
					if (countdown[s] <= 0.0)
					{
						headPos[s] = -2.0;
						boltX[s] = (double)Random.Shared.Next(1900) / 100.0;
						bendSeed[s] = (double)Random.Shared.Next(628) / 100.0;
						countdown[s] = 20 + Random.Shared.Next(40);
					}
				}
				if (headPos[s] > finishPos) continue;
				for (int i = 0; i < Keymap.Length; i++)
				{
					double y = GetKeyY(Keymap[i]);
					double dv = headPos[s] - y;
					double centerX = boltX[s] + Math.Sin(y * 2.35 + bendSeed[s]) * 0.32;
					double dh = GetKeyX(Keymap[i]) - centerX;
					double front = dv < 0.0 ? SmoothUnit((dv + 0.85) / 0.85) : 1.0;
					double tail = dv > 0.0 ? Math.Exp(-dv / (tailLen * 0.52)) : 1.0;
					double h = dh / xSigma;
					double horizontal = Math.Exp(-0.5 * h * h);
					if (horizontal < 0.02) continue;
					double b = front * tail * horizontal;
					if (b > bright[i]) bright[i] = b;
				}
				headPos[s] += speed * curStep;
			}
			double smooth = LightningSmooth;
			double attack = 0.62 / (1.0 + smooth * 0.065);
			double release = 0.24 / (1.0 + smooth * 0.055);
			for (int i = 0; i < Keymap.Length; i++)
			{
				double target = bright[i] < 0.002 ? 0.0 : bright[i];
				double coefficient = target > previous[i] ? attack : release;
				double alpha = 1.0 - Math.Pow(1.0 - coefficient, curStep);
				previous[i] += (target - previous[i]) * alpha;
				double glow = previous[i];
				SetKeyLinear(buf, Keymap[i].Offset, 0.0012 + glow * 0.90, 0.0012 + glow * 0.90, 0.0044 + glow);
			}
		}, step =>
		{
			curStep = step;
		});
	}

	private void EffectFlame(int gen)
	{
		double[] heat = new double[Keymap.Length];
		for (int i = 0; i < Keymap.Length; i++)
		{
			heat[i] = 100.0 + (double)Random.Shared.Next(60);
		}
		double flameAcc = 0.0;
		double flameStep = 1.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double num = 1.0 / (1.0 + (double)FlameSmooth * 0.6);
			double num2 = 40.0 + (double)FlameSpeed * 18.0;
			int num3 = Math.Max(1, 11 - FlameSpeed);
			flameAcc += flameStep;
			while (flameAcc >= num3)
			{
				flameAcc -= num3;
				for (int j = 0; j < Keymap.Length; j++)
				{
					double num4 = (double)Keymap[j].Row / 6.0;
					double num5 = 40.0 * num4;
					double num6 = 90.0 + num5 + ((double)Random.Shared.Next((int)num2) - num2 / 2.0);
					heat[j] = Math.Clamp(heat[j] * (1.0 - num) + num6 * num, 0.0, 255.0);
				}
			}
			for (int k = 0; k < Keymap.Length; k++)
			{
				int num7 = (int)heat[k];
				byte r;
				byte g;
				byte b;
				if (num7 < 85)
				{
					r = (byte)(num7 * 3);
					g = 0;
					b = 0;
				}
				else if (num7 < 170)
				{
					r = byte.MaxValue;
					g = (byte)((num7 - 85) * 3);
					b = 0;
				}
				else
				{
					r = byte.MaxValue;
					g = byte.MaxValue;
					b = (byte)((num7 - 170) * 3);
				}
				SetKey(buf, Keymap[k].Offset, r, g, b);
			}
		}, scale =>
		{
			flameStep = scale;
		});
	}

	private void EffectRain(int gen)
	{
		const int MaxDrops = 20;
		double[] dropX = new double[MaxDrops];
		double[] dropRow = new double[MaxDrops];
		int[] dropColorIdx = new int[MaxDrops];
		for (int i = 0; i < MaxDrops; i++)
		{
			dropX[i] = Random.Shared.Next(20);
			dropRow[i] = -Random.Shared.Next(8);
			dropColorIdx[i] = Random.Shared.Next(Math.Max(1, RainColorCount));
		}
		double[] previousR = new double[Keymap.Length];
		double[] previousG = new double[Keymap.Length];
		double[] previousB = new double[Keymap.Length];
		double[] targetR = new double[Keymap.Length];
		double[] targetG = new double[Keymap.Length];
		double[] targetB = new double[Keymap.Length];
		double curStep = 1.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			double speed = 0.05 + (double)RainSpeed * 0.03;
			int colorCount = Math.Clamp(RainColorCount, 1, 5);
			int activeDrops = Math.Min(MaxDrops, Math.Clamp(RainDensity, 1, 5) * 3);
			Array.Clear(targetR);
			Array.Clear(targetG);
			Array.Clear(targetB);
			for (int d = 0; d < activeDrops; d++)
			{
				Color col = RainColors[dropColorIdx[d] % colorCount];
				double cr = SrgbToLinear(col.R);
				double cg = SrgbToLinear(col.G);
				double cb = SrgbToLinear(col.B);
				for (int i = 0; i < Keymap.Length; i++)
				{
					double dx = (GetKeyX(Keymap[i]) - dropX[d]) / 0.46;
					double dy = dropRow[d] - GetKeyY(Keymap[i]);
					double horizontal = Math.Exp(-0.5 * dx * dx);
					double head = Math.Exp(-0.5 * (dy / 0.34) * (dy / 0.34));
					double tail = dy > 0.0 ? 0.52 * Math.Exp(-dy / 1.15) : 0.0;
					double intensity = horizontal * (head + tail);
					targetR[i] += cr * intensity;
					targetG[i] += cg * intensity;
					targetB[i] += cb * intensity;
				}
				dropRow[d] += speed * curStep;
				if (dropRow[d] > 8.0)
				{
					dropRow[d] = -Random.Shared.Next(5);
					dropX[d] = Random.Shared.Next(20);
					dropColorIdx[d] = Random.Shared.Next(colorCount);
				}
			}
			for (int i = 0; i < Keymap.Length; i++)
			{
				double targetLevel = targetR[i] + targetG[i] + targetB[i];
				double previousLevel = previousR[i] + previousG[i] + previousB[i];
				double coefficient = targetLevel > previousLevel ? 0.42 : 0.19;
				double alpha = 1.0 - Math.Pow(1.0 - coefficient, curStep);
				previousR[i] += (targetR[i] - previousR[i]) * alpha;
				previousG[i] += (targetG[i] - previousG[i]) * alpha;
				previousB[i] += (targetB[i] - previousB[i]) * alpha;
				SetKeyLinear(buf, Keymap[i].Offset, previousR[i], previousG[i], previousB[i]);
			}
		}, step =>
		{
			curStep = step;
		});
	}

	private void EffectMatrix(int gen)
	{
		double[] angle = new double[5];
		double[] pos = new double[5];
		double[] spd = new double[5];
		int[] streakColor = new int[5];
		for (int i = 0; i < 5; i++)
		{
			angle[i] = (double)Random.Shared.Next(360) * Math.PI / 180.0;
			pos[i] = -30.0;
			spd[i] = 0.2 + (double)Random.Shared.Next(100) / 100.0;
			streakColor[i] = Random.Shared.Next(Math.Max(1, MatrixColorCount));
		}
		double[] colPos = new double[24];
		double[] colSpeed = new double[24];
		int[] colColor = new int[24];
		for (int j = 0; j < 24; j++)
		{
			colPos[j] = -Random.Shared.Next(8);
			colSpeed[j] = 0.05 + (double)Random.Shared.Next(100) / 300.0;
			colColor[j] = Random.Shared.Next(Math.Max(1, MatrixColorCount));
		}
		double[] laserAngle = new double[3];
		double[] laserPos = new double[3];
		double[] laserSpd = new double[3];
		int[] laserColor = new int[3];
		for (int k = 0; k < 3; k++)
		{
			laserAngle[k] = (double)Random.Shared.Next(4) * (Math.PI / 2.0);
			laserPos[k] = -30.0 - (double)k * 8.0;
			laserSpd[k] = 0.6 + (double)Random.Shared.Next(100) / 100.0;
			laserColor[k] = Random.Shared.Next(Math.Max(1, MatrixColorCount));
		}
		double[] rippleX = new double[3];
		double[] rippleY = new double[3];
		double[] rippleR = new double[3];
		int[] rippleColor = new int[3];
		for (int l = 0; l < 3; l++)
		{
			rippleX[l] = Random.Shared.Next(20);
			rippleY[l] = Random.Shared.Next(7);
			rippleR[l] = (double)l * 8.0;
			rippleColor[l] = Random.Shared.Next(Math.Max(1, MatrixColorCount));
		}
		int activeStreaks = Math.Clamp(MatrixDensity, 1, 5);
		double rerollCounter = 0.0;
		double matrixStep = 1.0;
		FrameLoop(gen, (byte[] buf) =>
		{
			int num = Math.Clamp(MatrixColorCount, 1, 3);
			int num2 = Math.Clamp(MatrixStyle, 0, 3);
			double num3 = (0.3 + (double)MatrixSpeed * 0.15) * matrixStep;
			switch (num2)
			{
			case 0:
			{
				rerollCounter += matrixStep;
				if (rerollCounter >= 60.0)
				{
					activeStreaks = ComputeProbCount(Math.Clamp(MatrixDensity, 1, 5), 1, 5);
					rerollCounter -= 60.0;
				}
				for (int num23 = 0; num23 < Keymap.Length; num23++)
				{
					double keyX3 = GetKeyX(Keymap[num23]);
					double num24 = Keymap[num23].Row;
					double num25 = 0.0;
					int num26 = 0;
					for (int num27 = 0; num27 < activeStreaks; num27++)
					{
						double num28 = Math.Cos(angle[num27]);
						double num29 = Math.Sin(angle[num27]);
						double num30 = Math.Abs(keyX3 * num28 + num24 * num29 - pos[num27]);
						if (num30 < 1.5)
						{
							double num31 = 1.0 - num30 / 1.5;
							if (num31 > num25)
							{
								num25 = num31;
								num26 = streakColor[num27] % num;
							}
						}
					}
					if (num25 > 1.0)
					{
						num25 = 1.0;
					}
					Color color3 = MatrixColors[num26];
					SetKey(buf, Keymap[num23].Offset, (byte)((double)(int)color3.R * num25), (byte)((double)(int)color3.G * num25), (byte)((double)(int)color3.B * num25));
				}
				for (int num32 = 0; num32 < activeStreaks; num32++)
				{
					pos[num32] += spd[num32] * num3;
					if (pos[num32] > 30.0)
					{
						pos[num32] = -30.0;
						angle[num32] = (double)Random.Shared.Next(360) * Math.PI / 180.0;
						spd[num32] = 0.2 + (double)Random.Shared.Next(100) / 100.0;
						streakColor[num32] = Random.Shared.Next(num);
					}
				}
				break;
			}
			case 1:
			{
				for (int num33 = 0; num33 < Keymap.Length; num33++)
				{
					int num34 = Math.Clamp((int)(GetKeyX(Keymap[num33]) + 0.5), 0, 23);
					double num35 = colPos[num34] - (double)Keymap[num33].Row;
					double num36 = 0.0;
					if (num35 >= -0.3 && num35 < 4.0)
					{
						num36 = ((num35 < 0.0) ? 1.0 : (1.0 - num35 / 4.0));
					}
					if (num36 < 0.0)
					{
						num36 = 0.0;
					}
					Color color4 = MatrixColors[colColor[num34] % num];
					SetKey(buf, Keymap[num33].Offset, (byte)((double)(int)color4.R * num36), (byte)((double)(int)color4.G * num36), (byte)((double)(int)color4.B * num36));
				}
				for (int num37 = 0; num37 < 24; num37++)
				{
					colPos[num37] += colSpeed[num37] * num3;
					if (colPos[num37] > 10.0)
					{
						colPos[num37] = -Random.Shared.Next(6);
						colSpeed[num37] = 0.05 + (double)Random.Shared.Next(100) / 300.0;
						colColor[num37] = Random.Shared.Next(num);
					}
				}
				break;
			}
			case 2:
			{
				int num12 = ((Math.Clamp(MatrixDensity, 1, 5) >= 4) ? 3 : 2);
				for (int num13 = 0; num13 < Keymap.Length; num13++)
				{
					double keyX2 = GetKeyX(Keymap[num13]);
					double num14 = Keymap[num13].Row;
					double num15 = 0.0;
					int num16 = 0;
					for (int num17 = 0; num17 < num12; num17++)
					{
						double num18 = Math.Cos(laserAngle[num17]);
						double num19 = Math.Sin(laserAngle[num17]);
						double num20 = Math.Abs(keyX2 * num18 + num14 * num19 - laserPos[num17]);
						if (num20 < 0.6)
						{
							double num21 = 1.0 - num20 / 0.6;
							if (num21 > num15)
							{
								num15 = num21;
								num16 = laserColor[num17] % num;
							}
						}
					}
					if (num15 > 1.0)
					{
						num15 = 1.0;
					}
					Color color2 = MatrixColors[num16];
					SetKey(buf, Keymap[num13].Offset, (byte)((double)(int)color2.R * num15), (byte)((double)(int)color2.G * num15), (byte)((double)(int)color2.B * num15));
				}
				for (int num22 = 0; num22 < num12; num22++)
				{
					laserPos[num22] += laserSpd[num22] * num3 * 1.5;
					if (laserPos[num22] > 30.0)
					{
						laserPos[num22] = -30.0 - (double)Random.Shared.Next(20);
						laserAngle[num22] = (double)Random.Shared.Next(4) * (Math.PI / 2.0);
						laserSpd[num22] = 0.6 + (double)Random.Shared.Next(100) / 100.0;
						laserColor[num22] = Random.Shared.Next(num);
					}
				}
				break;
			}
			default:
			{
				for (int m = 0; m < Keymap.Length; m++)
				{
					double keyX = GetKeyX(Keymap[m]);
					double num4 = Keymap[m].Row;
					double num5 = 0.0;
					int num6 = 0;
					for (int n = 0; n < 3; n++)
					{
						double num7 = keyX - rippleX[n];
						double num8 = num4 - rippleY[n];
						double num9 = Math.Abs(Math.Sqrt(num7 * num7 + num8 * num8) - rippleR[n]);
						if (num9 < 1.2)
						{
							double num10 = 1.0 - num9 / 1.2;
							if (num10 > num5)
							{
								num5 = num10;
								num6 = rippleColor[n] % num;
							}
						}
					}
					if (num5 > 1.0)
					{
						num5 = 1.0;
					}
					Color color = MatrixColors[num6];
					SetKey(buf, Keymap[m].Offset, (byte)((double)(int)color.R * num5), (byte)((double)(int)color.G * num5), (byte)((double)(int)color.B * num5));
				}
				for (int num11 = 0; num11 < 3; num11++)
				{
					rippleR[num11] += num3 * 0.25;
					if (rippleR[num11] > 24.0)
					{
						rippleX[num11] = Random.Shared.Next(20);
						rippleY[num11] = Random.Shared.Next(7);
						rippleR[num11] = 0.0;
						rippleColor[num11] = Random.Shared.Next(num);
					}
				}
				break;
			}
			}
		}, scale =>
		{
			matrixStep = scale;
		});
	}

	private static int ComputeProbCount(int target, int minCount, int maxCount)
	{
		if (target >= maxCount)
		{
			return maxCount;
		}
		int num = Random.Shared.Next(100);
		if (num < 25)
		{
			return Math.Max(minCount, target - 1);
		}
		if (num < 75)
		{
			return target;
		}
		return Math.Min(maxCount, target + 1);
	}

	private void EffectStatic(int gen)
	{
		if (_xRank == null)
		{
			List<(double, int)> list = (from t in Keymap.Select((KeyEntry k, int i) => (x: GetKeyX(k), i: i))
				orderby t.x
				select t).ToList();
			_xRank = new int[Keymap.Length];
			for (int num = 0; num < list.Count; num++)
			{
				_xRank[list[num].Item2] = num;
			}
		}
		FrameLoop(gen, (byte[] buf) =>
		{
			int max = ((StaticLayout == 0) ? 6 : 10);
			int num2 = Math.Clamp(StaticZones, 1, max);
			for (int i = 0; i < Keymap.Length; i++)
			{
				int num3 = 0;
				if (num2 > 1)
				{
					if (StaticLayout == 0)
					{
						num3 = HorizontalZoneForRow(Keymap[i].Row, num2);
					}
					else
					{
						num3 = _xRank[i] * num2 / Keymap.Length;
						if (num3 >= num2)
						{
							num3 = num2 - 1;
						}
					}
				}
				Color color = StaticColors[num3];
				SetKey(buf, Keymap[i].Offset, color.R, color.G, color.B);
			}
		}, _ => { }, staticFrame: true);
	}

	private static int HorizontalZoneForRow(int row, int zoneCount)
	{
		return zoneCount switch
		{
			1 => 0, 
			2 => (row > 3) ? 1 : 0, 
			3 => (row > 1) ? ((row <= 4) ? 1 : 2) : 0, 
			4 => (row != 0) ? ((row <= 2) ? 1 : ((row <= 4) ? 2 : 3)) : 0, 
			5 => (row != 0) ? ((row == 1) ? 1 : ((row == 2) ? 2 : ((row <= 4) ? 3 : 4))) : 0, 
			6 => row switch
			{
				4 => 4, 
				3 => 3, 
				2 => 2, 
				1 => 1, 
				0 => 0, 
				_ => 5, 
			}, 
			_ => 0, 
		};
	}

	private static int VkToKeymapIndex(int vk)
	{
		for (int i = 0; i < Keymap.Length; i++)
		{
			string name = Keymap[i].Name;
			if (((vk >= 65 && vk <= 90) || (vk >= 48 && vk <= 57)) && name.Length == 1 && name[0] == (ushort)vk)
			{
				return i;
			}
		}
		(int, string)[] array = new (int, string)[61]
		{
			(32, "Space"),
			(13, "Enter"),
			(8, "Backspace"),
			(9, "Tab"),
			(160, "ShiftL"),
			(161, "ShiftR"),
			(20, "CapsLock"),
			(162, "CtrlL"),
			(164, "AltL"),
			(165, "AltGr"),
			(37, "ArrowLeft"),
			(39, "ArrowRight"),
			(38, "ArrowUp"),
			(40, "ArrowDown"),
			(226, "ISO_Backslash"),
			(91, "Windows"),
			(219, "BracketL"),
			(221, "BracketR"),
			(186, "Semicolon"),
			(222, "Quote"),
			(220, "Backslash"),
			(188, "Comma"),
			(190, "Period"),
			(191, "Slash"),
			(189, "Minus"),
			(187, "Equals"),
			(192, "Grave"),
			(27, "Esc"),
			(112, "F1"),
			(113, "F2"),
			(114, "F3"),
			(115, "F4"),
			(116, "F5"),
			(117, "F6"),
			(118, "F7"),
			(119, "F8"),
			(120, "F9"),
			(121, "F10"),
			(122, "F11"),
			(123, "F12"),
			(44, "PrtSc"),
			(46, "Del"),
			(36, "Home"),
			(33, "PgUp"),
			(34, "PgDn"),
			(35, "End"),
			(96, "Numpad0"),
			(97, "Numpad1"),
			(98, "Numpad2"),
			(99, "Numpad3"),
			(100, "Numpad4"),
			(101, "Numpad5"),
			(102, "Numpad6"),
			(103, "Numpad7"),
			(104, "Numpad8"),
			(105, "Numpad9"),
			(110, "NumpadDecimal"),
			(107, "NumpadPlus"),
			(109, "NumpadMinus"),
			(106, "NumpadMul"),
			(111, "NumpadDiv")
		};
		for (int j = 0; j < array.Length; j++)
		{
			var (num, text) = array[j];
			if (vk != num)
			{
				continue;
			}
			for (int k = 0; k < Keymap.Length; k++)
			{
				if (Keymap[k].Name == text)
				{
					return k;
				}
			}
		}
		return -1;
	}

	/// <summary>键名 → Win32 虚拟键；无独立按键返回 0。</summary>
	internal static int VirtualKeyFor(string name)
	{
		if (name.Length == 1 && name[0] is (>= 'A' and <= 'Z') or (>= '0' and <= '9')) return name[0];
		if (name.Length is 2 or 3 && name[0] == 'F' && int.TryParse(name.AsSpan(1), out int fn) && fn is >= 1 and <= 12)
			return 111 + fn;
		return name switch
		{
			"Esc" => 27,
			"Tab" => 9,
			"CapsLock" => 20,
			"ShiftL" => 160,
			"ShiftR" => 161,
			"CtrlL" => 162,
			"AltL" => 164,
			"AltGr" => 165,
			"Windows" => 91,
			"Space" => 32,
			"Enter" => 13,
			"Backspace" => 8,
			"Del" => 46,
			"Home" => 36,
			"End" => 35,
			"PgUp" => 33,
			"PgDn" => 34,
			"PrtSc" => 44,
			"ArrowLeft" => 37,
			"ArrowUp" => 38,
			"ArrowRight" => 39,
			"ArrowDown" => 40,
			"Grave" => 192,
			"Minus" => 189,
			"Equals" => 187,
			"BracketL" => 219,
			"BracketR" => 221,
			"Backslash" => 220,
			"ISO_Backslash" => 226,
			"Semicolon" => 186,
			"Quote" => 222,
			"Comma" => 188,
			"Period" => 190,
			"Slash" => 191,
			"NumLock" => 144,
			"NumpadEnter" => 232,
			"CopilotKey" => 233,
			"Numpad0" => 96,
			"Numpad1" => 97,
			"Numpad2" => 98,
			"Numpad3" => 99,
			"Numpad4" => 100,
			"Numpad5" => 101,
			"Numpad6" => 102,
			"Numpad7" => 103,
			"Numpad8" => 104,
			"Numpad9" => 105,
			"NumpadDecimal" => 110,
			"NumpadPlus" => 107,
			"NumpadMinus" => 109,
			"NumpadMul" => 106,
			"NumpadDiv" => 111,
			_ => 0
		};
	}

	/// <summary>HSV 取色：饱和度与明度固定为满，只取色相。</summary>
	internal static Color HueToColor(double hue)
	{
		hue %= 360.0;
		if (hue < 0.0) hue += 360.0;
		double x = 1.0 - Math.Abs(hue / 60.0 % 2.0 - 1.0);
		(double r, double g, double b) = hue switch
		{
			< 60.0 => (1.0, x, 0.0),
			< 120.0 => (x, 1.0, 0.0),
			< 180.0 => (0.0, 1.0, x),
			< 240.0 => (0.0, x, 1.0),
			< 300.0 => (x, 0.0, 1.0),
			_ => (1.0, 0.0, x)
		};
		return Color.FromArgb((int)(r * 255.0), (int)(g * 255.0), (int)(b * 255.0));
	}

	private static void SetKey(byte[] buf, int offset, Color color, double intensity)
	{
		double k = Math.Clamp(intensity, 0.0, 1.0);
		SetKey(buf, offset, (byte)(color.R * k), (byte)(color.G * k), (byte)(color.B * k));
	}

	[DllImport("user32.dll")]
	private static extern short GetAsyncKeyState(int vKey);

	internal string SerializeConfig()
	{
		StringBuilder stringBuilder2;
		StringBuilder stringBuilder = (stringBuilder2 = new StringBuilder());
		StringBuilder stringBuilder3 = stringBuilder2;
		StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(5, 1, stringBuilder2);
		handler.AppendLiteral("mode=");
		handler.AppendFormatted((_activeMode >= 0) ? _activeMode : Math.Max(0, _lastSavedMode));
		stringBuilder3.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder4 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(11, 1, stringBuilder2);
		handler.AppendLiteral("brightness=");
		handler.AppendFormatted(Brightness);
		stringBuilder4.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder5 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(10, 1, stringBuilder2);
		handler.AppendLiteral("targetFps=");
		handler.AppendFormatted(TargetFps);
		stringBuilder5.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder6 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(12, 1, stringBuilder2);
		handler.AppendLiteral("breathColor=");
		handler.AppendFormatted(BreathColor.ToArgb());
		stringBuilder6.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder7 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(12, 1, stringBuilder2);
		handler.AppendLiteral("breathSpeed=");
		handler.AppendFormatted(BreathSpeed);
		stringBuilder7.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder8 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(13, 1, stringBuilder2);
		handler.AppendLiteral("breathSmooth=");
		handler.AppendFormatted(BreathSmooth);
		stringBuilder8.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder9 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(10, 1, stringBuilder2);
		handler.AppendLiteral("waveAngle=");
		handler.AppendFormatted(WaveAngle);
		stringBuilder9.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder10 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(10, 1, stringBuilder2);
		handler.AppendLiteral("waveSpeed=");
		handler.AppendFormatted(WaveSpeed);
		stringBuilder10.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilderMix = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(10, 1, stringBuilder2);
		handler.AppendLiteral("mixSpeed=");
		handler.AppendFormatted(MixSpeed);
		stringBuilderMix.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilderRippleO = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder2);
		handler.AppendLiteral("rippleOSpeed=");
		handler.AppendFormatted(RippleOSpeed);
		stringBuilderRippleO.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilderThink = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(12, 1, stringBuilder2);
		handler.AppendLiteral("thinkSpeed=");
		handler.AppendFormatted(ThinkSpeed);
		stringBuilderThink.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder11 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(13, 1, stringBuilder2);
		handler.AppendLiteral("sparkleSpeed=");
		handler.AppendFormatted(SparkleSpeed);
		stringBuilder11.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder12 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder2);
		handler.AppendLiteral("sparkleDensity=");
		handler.AppendFormatted(SparkleDensity);
		stringBuilder12.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder13 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(14, 1, stringBuilder2);
		handler.AppendLiteral("reactiveColor=");
		handler.AppendFormatted(ReactiveColor.ToArgb());
		stringBuilder13.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder14 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder2);
		handler.AppendLiteral("reactiveRandom=");
		handler.AppendFormatted(ReactiveRandom ? 1 : 0);
		stringBuilder14.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder15 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(17, 1, stringBuilder2);
		handler.AppendLiteral("reactiveDuration=");
		handler.AppendFormatted(ReactiveDuration);
		stringBuilder15.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder16 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(13, 1, stringBuilder2);
		handler.AppendLiteral("wheelReverse=");
		handler.AppendFormatted(WheelReverse ? 1 : 0);
		stringBuilder16.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder17 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(11, 1, stringBuilder2);
		handler.AppendLiteral("wheelSpeed=");
		handler.AppendFormatted(WheelSpeed);
		stringBuilder17.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder18 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder2);
		handler.AppendLiteral("lightningSpeed=");
		handler.AppendFormatted(LightningSpeed);
		stringBuilder18.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder19 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(16, 1, stringBuilder2);
		handler.AppendLiteral("lightningSmooth=");
		handler.AppendFormatted(LightningSmooth);
		stringBuilder19.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder20 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder2);
		handler.AppendLiteral("lightningWidth=");
		handler.AppendFormatted(LightningWidth);
		stringBuilder20.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder21 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(20, 1, stringBuilder2);
		handler.AppendLiteral("lightningConcurrent=");
		handler.AppendFormatted(LightningConcurrent);
		stringBuilder21.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder22 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(11, 1, stringBuilder2);
		handler.AppendLiteral("flameSpeed=");
		handler.AppendFormatted(FlameSpeed);
		stringBuilder22.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder23 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(12, 1, stringBuilder2);
		handler.AppendLiteral("flameSmooth=");
		handler.AppendFormatted(FlameSmooth);
		stringBuilder23.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder24 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(10, 1, stringBuilder2);
		handler.AppendLiteral("rainSpeed=");
		handler.AppendFormatted(RainSpeed);
		stringBuilder24.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder25 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(12, 1, stringBuilder2);
		handler.AppendLiteral("rainDensity=");
		handler.AppendFormatted(RainDensity);
		stringBuilder25.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder26 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(15, 1, stringBuilder2);
		handler.AppendLiteral("rainColorCount=");
		handler.AppendFormatted(RainColorCount);
		stringBuilder26.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder27 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(11, 1, stringBuilder2);
		handler.AppendLiteral("rainColors=");
		handler.AppendFormatted(Colors(RainColors));
		stringBuilder27.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder28 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(12, 1, stringBuilder2);
		handler.AppendLiteral("matrixSpeed=");
		handler.AppendFormatted(MatrixSpeed);
		stringBuilder28.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder29 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(12, 1, stringBuilder2);
		handler.AppendLiteral("matrixStyle=");
		handler.AppendFormatted(MatrixStyle);
		stringBuilder29.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder30 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(14, 1, stringBuilder2);
		handler.AppendLiteral("matrixDensity=");
		handler.AppendFormatted(MatrixDensity);
		stringBuilder30.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder31 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(17, 1, stringBuilder2);
		handler.AppendLiteral("matrixColorCount=");
		handler.AppendFormatted(MatrixColorCount);
		stringBuilder31.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder32 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(13, 1, stringBuilder2);
		handler.AppendLiteral("matrixColors=");
		handler.AppendFormatted(Colors(MatrixColors));
		stringBuilder32.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder33 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(13, 1, stringBuilder2);
		handler.AppendLiteral("staticLayout=");
		handler.AppendFormatted(StaticLayout);
		stringBuilder33.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder34 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(12, 1, stringBuilder2);
		handler.AppendLiteral("staticZones=");
		handler.AppendFormatted(StaticZones);
		stringBuilder34.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder35 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(13, 1, stringBuilder2);
		handler.AppendLiteral("staticColors=");
		handler.AppendFormatted(Colors(StaticColors));
		stringBuilder35.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder36 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(11, 1, stringBuilder2);
		handler.AppendLiteral("closeTimer=");
		handler.AppendFormatted(CloseTimerMinutes);
		stringBuilder36.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder37 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(10, 1, stringBuilder2);
		handler.AppendLiteral("kbHidMode=");
		handler.AppendFormatted(KbHidMode);
		stringBuilder37.AppendLine(ref handler);
		stringBuilder.AppendLine($"firmwareSpeed={FirmwareSpeed}");
		stringBuilder.AppendLine($"firmwareReverse={(FirmwareReverse ? 1 : 0)}");
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder38 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(8, 1, stringBuilder2);
		handler.AppendLiteral("kbPower=");
		handler.AppendFormatted(KbPowerOn ? 1 : 0);
		stringBuilder38.AppendLine(ref handler);
		stringBuilder2 = stringBuilder;
		StringBuilder stringBuilder39 = stringBuilder2;
		handler = new StringBuilder.AppendInterpolatedStringHandler(14, 1, stringBuilder2);
		handler.AppendLiteral("inputGlobal=");
		handler.AppendFormatted(UseGlobalInput ? 1 : 0);
		stringBuilder39.AppendLine(ref handler);
		stringBuilder.AppendLine($"rogColor={RogColor.ToArgb()}");
		stringBuilder.AppendLine($"rogRandom={(RogRandom ? 1 : 0)}");
		stringBuilder.AppendLine($"rogSpeed={RogSpeed}");
		stringBuilder.AppendLine($"rippleColor={RippleColor.ToArgb()}");
		stringBuilder.AppendLine($"rippleRandom={(RippleRandom ? 1 : 0)}");
		stringBuilder.AppendLine($"rippleSpeed={TouchRippleSpeed}");
		stringBuilder.AppendLine($"rippleWidth={TouchRippleWidth}");
		stringBuilder.AppendLine($"rainbowSpeed={RainbowSpeed}");
		stringBuilder.AppendLine($"quicksandSpeed={QuicksandSpeed}");
		stringBuilder.AppendLine($"quicksandScale={QuicksandScale}");
		stringBuilder.AppendLine($"quicksandColors={Colors(QuicksandColors)}");
		stringBuilder.AppendLine($"currentSpeed={CurrentSpeed}");
		stringBuilder.AppendLine($"currentWidth={CurrentWidth}");
		stringBuilder.AppendLine($"currentColors={Colors(CurrentColors)}");
		stringBuilder.AppendLine($"touchCurrentSpeed={TouchCurrentSpeed}");
		stringBuilder.AppendLine($"touchCurrentWidth={TouchCurrentWidth}");
		stringBuilder.AppendLine($"touchCurrentColors={Colors(TouchCurrentColors)}");
		stringBuilder.AppendLine($"ambientBlur={AmbientBlur}");
		stringBuilder.AppendLine($"ambientResponse={AmbientResponse}");
		stringBuilder.AppendLine($"archiveMode={_archiveMode}");
		stringBuilder.AppendLine($"archiveSpeed={_archiveSpeed}");
		stringBuilder.AppendLine($"archiveLight={_archiveLight}");
		stringBuilder.AppendLine($"archiveDirection={_archiveDirection}");
		stringBuilder.AppendLine("archiveColors=" + Colors(_archiveColors));
		return stringBuilder.ToString();
		static string Colors(IEnumerable<Color> values)
		{
			return string.Join(',', values.Select((Color color) => color.ToArgb()));
		}
	}

	public void QueueSaveConfig()
	{
		// 2026-10-10（① 安装后灯被熄灭）：QueueSaveConfig 的全部调用点都是用户的灯光操作
		// （RgbForm/SettingsForm 的点击、拖拽），⛔ 与本类 Dispose() 里那次无条件 SaveConfig 不同，
		// 因此这里可以安全地记下"用户明确设置过灯效"（否则纯 HID 用户永远等不到标记）。
		LightingSettingsStore.MarkUserLightingIntent("QueueSaveConfig");
		lock (_configLock)
		{
			if (_configSaveTimer == null)
			{
				_configSaveTimer = new Timer((object? _) =>
				{
					SaveConfig();
				}, null, -1, -1);
			}
			_configSaveTimer.Change(250, -1);
		}
	}

	public void SaveConfig()
	{
		try
		{
			lock (_configLock)
			{
				Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath));
				string text = ConfigPath + ".tmp";
				File.WriteAllText(text, SerializeConfig(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
				File.Move(text, ConfigPath, overwrite: true);
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLine("RGB save cfg fail: " + ex.Message);
		}
	}

	public void LoadConfig()
	{
		try
		{
			if (File.Exists(ConfigPath))
			{
				// 2026-10-10（① 安装后灯被熄灭）：加载阶段不写"用户已配置"标记
				//（rgb.cfg 会被退出时的 SaveConfig 无条件写出来，不能当作用户意图）。
				_loadingConfig = true;
				try
				{
					LoadConfigLines(File.ReadAllLines(ConfigPath));
				}
				finally
				{
					_loadingConfig = false;
				}
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLine("RGB load cfg fail: " + ex.Message);
		}
	}

	internal void LoadConfigLines(IEnumerable<string> lines)
	{
		_archiveDirectionLoaded = false;
		_archiveLegacyReverse = false;
		foreach (string line in lines)
		{
			int num = line.IndexOf('=');
			if (num <= 0)
			{
				continue;
			}
			string text = line.Substring(0, num);
			string text2 = line.Substring(num + 1).Trim();
			switch (text)
			{
			case "rainColors":
				LoadColors(text2, RainColors);
				continue;
			case "matrixColors":
				LoadColors(text2, MatrixColors);
				continue;
			case "staticColors":
				LoadColors(text2, StaticColors);
				continue;
			case "archiveColors":
				LoadColors(text2, _archiveColors);
				continue;
			case "quicksandColors":
				LoadColors(text2, QuicksandColors);
				continue;
			case "currentColors":
				LoadColors(text2, CurrentColors);
				continue;
			case "touchCurrentColors":
				LoadColors(text2, TouchCurrentColors);
				continue;
			}
			if (int.TryParse(text2, out var result))
			{
				switch (text)
				{
				case "mode":
					_lastSavedMode = result;
					break;
				case "archiveMode":
					_archiveMode = result;
					break;
				case "archiveSpeed":
					_archiveSpeed = Math.Clamp(result, 1, 10);
					break;
				case "archiveLight":
					_archiveLight = Math.Clamp(result, 1, 100);
					break;
				case "archiveDirection":
					_archiveDirection = result;
					_archiveDirectionLoaded = true;
					break;
				case "archiveReverse":
					_archiveLegacyReverse = result != 0;
					break;
				case "brightness":
					Brightness = Math.Clamp(result, 0, 100);
					// 2026-10-12（亮度 0 归一化）：这是"上一次非 0 的亮度"的**持久化来源** ——
					// rgb.cfg 里那个 brightness 键本来就是用户上次调的值（见 SerializeConfig），
					// 所以 ⛔ 不新造配置键，只在这里把非 0 的历史 latch 住。
					LatchLastNonZeroBrightness(Brightness);
					break;
				case "targetFps":
					TargetFps = Math.Clamp(result, 15, 60);
					break;
				case "breathColor":
					BreathColor = Color.FromArgb(result);
					break;
				case "breathSpeed":
					BreathSpeed = Math.Clamp(result, 1, 100);
					break;
				case "breathSmooth":
					BreathSmooth = Math.Clamp(result, 0, 100);
					break;
				case "waveAngle":
					WaveAngle = Math.Clamp(result, 0, 360);
					break;
				case "waveSpeed":
					WaveSpeed = Math.Clamp(result, 1, 20);
					break;
				case "mixSpeed":
					MixSpeed = Math.Clamp(result, 1, 20);
					break;
				case "rippleOSpeed":
					RippleOSpeed = Math.Clamp(result, 1, 20);
					break;
				case "thinkSpeed":
					ThinkSpeed = Math.Clamp(result, 1, 20);
					break;
				case "sparkleSpeed":
					SparkleSpeed = Math.Clamp(result, 1, 20);
					break;
				case "sparkleDensity":
					SparkleDensity = Math.Clamp(result, 1, 20);
					break;
				case "reactiveColor":
					ReactiveColor = Color.FromArgb(result);
					break;
				case "reactiveRandom":
					ReactiveRandom = result != 0;
					break;
				case "reactiveDuration":
					ReactiveDuration = Math.Clamp(result, 5, 60);
					break;
				case "wheelReverse":
					WheelReverse = result != 0;
					break;
				case "wheelSpeed":
					WheelSpeed = Math.Clamp(result, 1, 20);
					break;
				case "lightningSpeed":
					LightningSpeed = Math.Clamp(result, 1, 20);
					break;
				case "lightningSmooth":
					LightningSmooth = Math.Clamp(result, 1, 40);
					break;
				case "lightningWidth":
					LightningWidth = Math.Clamp(result, 1, 4);
					break;
				case "lightningConcurrent":
					LightningConcurrent = Math.Clamp(result, 1, 4);
					break;
				case "flameSpeed":
					FlameSpeed = Math.Clamp(result, 1, 20);
					break;
				case "flameSmooth":
					FlameSmooth = Math.Clamp(result, 1, 40);
					break;
				case "rainSpeed":
					RainSpeed = Math.Clamp(result, 1, 20);
					break;
				case "rainDensity":
					RainDensity = Math.Clamp(result, 1, 5);
					break;
				case "rainColorCount":
					RainColorCount = Math.Clamp(result, 1, 5);
					break;
				case "matrixSpeed":
					MatrixSpeed = Math.Clamp(result, 1, 20);
					break;
				case "matrixStyle":
					MatrixStyle = Math.Clamp(result, 0, 3);
					break;
				case "matrixDensity":
					MatrixDensity = Math.Clamp(result, 1, 5);
					break;
				case "matrixColorCount":
					MatrixColorCount = Math.Clamp(result, 1, 3);
					break;
				case "staticLayout":
					StaticLayout = Math.Clamp(result, 0, 1);
					break;
				case "staticZones":
					StaticZones = Math.Clamp(result, 1, 10);
					break;
				case "staticColor":
					StaticColor = Color.FromArgb(result);
					break;
				case "rippleColor":
					RippleColor = Color.FromArgb(result);
					break;
				case "rippleRandom":
					RippleRandom = result != 0;
					break;
				case "rippleSpeed":
					TouchRippleSpeed = Math.Clamp(result, 1, 10);
					break;
				case "rippleWidth":
					TouchRippleWidth = Math.Clamp(result, 1, 4);
					break;
				case "rainbowSpeed":
					RainbowSpeed = Math.Clamp(result, 1, 20);
					break;
				case "quicksandSpeed":
					QuicksandSpeed = Math.Clamp(result, 1, 10);
					break;
				case "quicksandScale":
					QuicksandScale = Math.Clamp(result, 1, 10);
					break;
				case "currentSpeed":
					CurrentSpeed = Math.Clamp(result, 1, 10);
					break;
				case "currentWidth":
					CurrentWidth = Math.Clamp(result, 2, 8);
					break;
				case "touchCurrentSpeed":
					TouchCurrentSpeed = Math.Clamp(result, 1, 10);
					break;
				case "touchCurrentWidth":
					TouchCurrentWidth = Math.Clamp(result, 1, 5);
					break;
				case "ambientBlur":
					AmbientBlur = Math.Clamp(result, 1, 8);
					break;
				case "ambientResponse":
					AmbientResponse = Math.Clamp(result, 1, 10);
					break;
				case "closeTimer":
					CloseTimerMinutes = Math.Clamp(result, 0, 180);
					break;
				case "kbHidMode":
				{
					int localMode = Math.Clamp(result, 0, 50);
					KbHidMode = HidStreamerEffects.IsFirmware(result)
						? HidStreamerEffects.ResolveSavedMode(result)
						: LegacyModeMap.Resolve(localMode);
					break;
				}
				case "rogColor":
					if (result == -1)
					{
						RogRandom = true;
					}
					else
					{
						RogColor = Color.FromArgb(result);
					}
					break;
				case "rogRandom":
					RogRandom = result != 0;
					break;
				case "rogSpeed":
					RogSpeed = Math.Clamp(result, 1, 20);
					break;
				case "firmwareSpeed":
					FirmwareSpeed = Math.Clamp(result, 1, 10);
					break;
				case "firmwareReverse":
					FirmwareReverse = result != 0;
					break;
				case "inputGlobal":
					UseGlobalInput = result != 0;
					break;
				case "kbPower":
					KbPowerOn = result != 0;
					// 2026-10-12（根因①）：读到的 0 就是"用户明确关过"的另一条证据来源（与 setter 同一票），
					// 必须在 _loadingConfig 期间也记上 —— 它决定"硬件报 On 也不能自动开灯"。
					KbPowerExplicitOff = result == 0;
					// 2026-10-10（① 安装后灯被熄灭）：rgb.cfg 里**明确写着 kbPower=0** 只可能来自用户的关灯动作
					// （SerializeConfig 的缺省写出恒为 1，退出时那次无条件 SaveConfig 也只会写 1），
					// 因此这是"用户明确选择"的可靠证据，而不是"文件存在"这种猜测 ⇒ 情况 C：
					// 即使用户从没碰过其它灯光 UI，也必须按他的意愿恢复成"关"，⛔ 不能被当成"从未配置"。
					// ⚠️ 只在读到的值为 0 时写标记；值为 1 与默认值不可区分，故不作证据。
					if (result == 0)
					{
						LightingSettingsStore.MarkUserLightingIntent("rgb.cfg kbPower=0（用户明确关过键盘灯）");
					}
					break;
				}
			}
		}
		SanitizeArchiveConfig();
		static void LoadColors(string text3, Color[] target)
		{
			string[] array = text3.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			for (int i = 0; i < target.Length && i < array.Length; i++)
			{
				if (int.TryParse(array[i], out var result2))
				{
					target[i] = Color.FromArgb(result2);
				}
			}
		}
	}

	private void SanitizeArchiveConfig()
	{
		if (_archiveMode <= 0) return;
		int resolved = HidStreamerEffects.ResolveArchiveMode(_archiveMode);
		if (resolved != _archiveMode)
		{
			Logger.WriteLine($"[kb-archive] 存档模式 {_archiveMode} 不可用，回落 {resolved}");
			_archiveMode = resolved;
		}
		_archiveSpeed = Math.Clamp(_archiveSpeed, 1, 10);
		_archiveLight = Math.Clamp(_archiveLight, 1, 100);
		int direction = _archiveDirectionLoaded
			? _archiveDirection
			: _archiveLegacyReverse
				? HidStreamerEffects.DirectionFromReverse(_archiveMode, true)
				: HidStreamerEffects.DefaultDirection(_archiveMode);
		_archiveDirection = HidStreamerEffects.NormalizeDirection(_archiveMode, direction);
	}

	public void Dispose()
	{
		_ending = true;
		lock (_firmwareWriteGate)
		lock (_startLock)
		{
			if (_disposed) return;
			StopEffectInternal(sendOffFrame: false);
			_disposed = true;
		}
		lock (_configLock)
		{
			_configSaveTimer?.Change(-1, -1);
			_configSaveTimer?.Dispose();
			_configSaveTimer = null;
		}
		SaveConfig();
		lock (_lock)
		{
			_stream?.Dispose();
			_stream = null;
		}
	}
}
