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

public partial class KeyboardRgb : IDisposable
{
	/// <summary> （同方单键 RGB 开机闪烁诊断）：进程启动时刻（只在前 15s 打 HID 时序日志）。</summary>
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
	private int _suspendedMode = -1;

	private int _generation;

	private int _customModeReinitCount;

	private readonly object _startLock = new object();
	private readonly object _firmwareWriteGate = new();
	private volatile bool _firmwareWriting;
	private volatile bool _ending;
	private bool _handedBackToFirmware;
	// -1 是明确停帧，null 表示写入期间没有新的帧流请求。受 _startLock 保护。
	private int? _deferredFirmwareMode;
	private bool _deferredFirmwareReload;
	private bool _deferredFirmwarePersist;

	private readonly object _configLock = new object();

	private Timer? _configSaveTimer;

	private readonly string? _configPathOverride;

	internal Func<bool>? ReconnectProbe;

	internal Func<HidDeviceWin?>? ResolveDeviceProbe;

	private readonly object _reconnectLock = new object();

	private volatile bool _reconnecting;

	private volatile bool _disposed;

	private bool _reconnectFailureLogged;

	private byte[]? _lastFrame;

	private readonly byte[] _blankChunk = new byte[65];

	private long _lastControllerProbeTicks;

	private const double StaticKeepAliveSeconds = 1.0;

	public volatile int Brightness = 100;

	/// <summary>
	/// 上一次非 0 的亮度
	/// （`brightness=` 这个既有配置键的历史值；见 <see cref="MROToolkit.Hardware.LightingState.NormalizeKeyboardBrightness" />）。
	/// <para>用途：亮度被（GCU 回读 / 固件接管）压成 0 时抬回用户自己选过的值。只认 <c>1..100</c>，
	/// <c>0</c>（坏读数）与 <c>-1</c>（未知）都 不 latch。</para>
	/// </summary>
	private volatile int _kbLastNonZeroBrightness = MROToolkit.Hardware.LightingState.NoKeyboardBrightnessHistory;

	/// <summary>上一次非 0 的亮度（<c>1..100</c>；无历史 = <c>-1</c>）。</summary>
	public int KbLastNonZeroBrightness => _kbLastNonZeroBrightness;

	/// <summary>
	/// 把一条亮度读数 latch 成"上一次非 0 的亮度"。非 <c>1..100</c> 一律忽略（幂等）。
	/// </summary>
	public void LatchLastNonZeroBrightness(int brightness)
	{
		if (LightingState.ShouldLatchLastNonZeroBrightness(brightness))
		{
			_kbLastNonZeroBrightness = brightness;
		}
	}

	/// <summary>
	/// （亮度 0 归一化）：把 <see cref="Brightness" /> 抬到"看得见"的值。
	/// <para>语义全部收在 <see cref="LightingState.NormalizeKeyboardBrightness" />（真值表可离线断言）：
	/// 有效电源不 On ⇒ 不动；单分区机型（<paramref name="brightnessZeroIsOff" />）⇒ 不动；
	/// 亮度 ≥ 1 ⇒ 不动；亮度 = 0 ⇒ 抬回上一次非 0 的亮度（没历史则 50%）。</para>
	///  不改 <c>KbPowerOn</c> / 不碰 <c>KbPowerExplicitOff</c> / 不发任何硬件命令（调用方决定怎么发）。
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
		if (LegacyLightingGate.DisableLegacyKeyboardRendering) return false;
		if (_stream == null || _reconnecting || !LightingFirmware.HasValue) return false;
		if (!HidStreamerEffects.IsFirmwareAllowed(mode))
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
			InvalidateLocalFrame();
			return true;
		}
		catch (Exception ex)
		{
			Logger.WriteError("[hid-fx] " + ex.Message);
			return false;
		}
	}

	private byte[]? _firmwareCustomFrame;

	/// <summary>把 512 字节逐键静态画面写到键盘（固件自定义画面 1051）；默认不写闪存，仅逐键 HID 机型可用。</summary>
	public bool PlayFirmwareCustomFrame(byte[] frame, bool persist = false)
	{
		if (LegacyLightingGate.DisableLegacyKeyboardRendering) return false;
		if (frame == null || frame.Length != 512)
		{
			Logger.WriteError("[hid-fx] 自定义画面帧长度必须为 512");
			return false;
		}
		if (!HasPerKeyHidDevice())
		{
			Logger.WriteError("[hid-fx] 当前机型无逐键 HID，不支持固件自定义画面");
			return false;
		}
		lock (_startLock)
		{
			if (_disposed || _ending) return false;
			_firmwareCustomFrame = (byte[])frame.Clone();
			if (_firmwareWriting)
			{
				_deferredFirmwareMode = FirmwareProtocol.CustomFrameMode;
				_deferredFirmwareReload = false;
				_deferredFirmwarePersist = persist;
				return true;
			}
			return ApplyMode(FirmwareProtocol.CustomFrameMode, persist);
		}
	}

	private FirmwareFrameSet BuildLiveFirmwareSet(int mode, bool persist)
	{
		if (FirmwareProtocol.IsCustomFrameMode(mode))
		{
			if (_firmwareCustomFrame == null) throw new InvalidOperationException("没有自定义画面帧");
			return FirmwareFrameSet.BuildCustom(_firmwareCustomFrame, Brightness, persist);
		}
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
		if (LegacyLightingGate.DisableLegacyKeyboardRendering) return false;
		int written = set.WriteTo(stream.SetFeature, stream.Write, detail => Logger.WriteError("[kb-archive] " + detail));
		_firmwarePlayback = true;
		Logger.WriteError($"[kb-archive] {action} mode={set.Mode} 保存={(set.Persist ? 1 : 0)} 帧 {written}/{set.Writes.Count}");
		return written == set.Writes.Count;
	}

	/// <summary>把一套固件灯效写进键盘闪存（保存位=1），写完立刻顶回当前播放帧。</summary>
	public bool SaveArchive(FirmwareArchive archive)
	{
		FirmwareArchive? valid = FirmwareArchive.Resolve(archive);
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
		FirmwareArchive? valid = FirmwareArchive.Resolve(archive);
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

	/// <summary>丢掉当前设备存档记录；键盘闪存里那份要靠下一次保存覆盖。</summary>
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

	private volatile bool _useGlobalInput = true;
	private KeyboardRgb? _inputHost;

	/// <summary>true=允许外接键盘触发按键类效果；false=只认内置键盘。自定义层引擎共用宿主设置。</summary>
	public bool UseGlobalInput
	{
		get => _inputHost?.UseGlobalInput ?? _useGlobalInput;
		set => _useGlobalInput = value;
	}

	/// <summary>内置键盘按键状态提供者；由 UI 层原始输入监听注入。</summary>
	public static Func<int, bool>? BuiltInKeyDownProvider;

	private bool _kbPowerOn = true;

	/// <summary>
	/// （键盘灯「有时候控制不了」根因①：门控背离）：用户是否明确把键盘灯关掉过
	/// （UI 开关拨到关 / 亮度拨到 0 / rgb.cfg 里明确写着 <c>kbPower=0</c>）。
	/// <para>
	/// 它是 <see cref="MROToolkit.Hardware.LightingState.ResolveEffectiveKbPower"/> 的
	/// 「硬件不能赢」那一票 —— 这一条正是"显式关灯仍然生效"的保证。
	///  但它只在硬件/GCU 也报 Off 时才算数
	/// 硬件报 On 而它还留着，说明这个标记陈旧（当前设备后来用 Fn 把灯点亮了 / 硬件自己开了）
	/// ⇒ 由 <see cref="ClearKbPowerExplicitOffFromHardware" /> 清掉，不许再压住用户的灯。
	/// </para>
	/// <para> 与"配置缺省"无关：默认值 <c>true</c> 只是"rgb.cfg 没有 kbPower 键"的兜底，
	///  也绝不因硬件回灌（<see cref="KbPowerSyncFromHardware"/>）而置位。</para>
	/// </summary>
	public bool KbPowerExplicitOff { get; private set; }

	private bool _loadingConfig;

	/// <summary>
	/// （①「安装后灯被熄灭」）：这是 HID 链路上唯一的"用户要不要键盘灯"信号。
	/// <para>
	///  缺省值 true 只是"rgb.cfg 里没有 kbPower 键"的兜底，不再等于"用户开了灯" ——
	/// 「配置缺失时该不该下发」统一由 <see cref="LightingSettingsStore.HasUserLightingIntent"/> 判定：
	/// 配置缺失（= 从未配置 / 被安装程序删掉）⇒ 一律不下发，硬件上的状态可能是官方控制台或 EC/固件设的，
	/// LM 不去覆盖才是对的。
	/// </para>
	/// <para>
	/// setter 里顺手写"已配置"标记：能走到赋值的只有用户的开关/效果操作
	/// （SettingsForm / RgbForm 的点击）。从 rgb.cfg 加载时不写 —— 那个文件在进程退出时会被
	/// 无条件 SaveConfig 写出来（Dispose），存在本身不能代表用户意图。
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
				// （根因①）：能走到这里的就是用户在 UI 上拨了「键盘」开关
				// （SettingsForm 的 CheckedChanged）⇒ 值本身就是用户意图，两个方向都记。
				KbPowerExplicitOff = !value;
				//  （当前设备：关灯后又自己开）：用户意图必须立刻落盘
				//   ⇒ rgb.cfg 的 `kbPower=0/1` 马上写出去（不再只等窗口关闭/进程退出）
				QueueSaveConfig();
			}
		}
	}

	/// <summary>
	/// （根因① 的后半句）：硬件/GCU 报键盘电源 = On 时，把它同步回 LM 状态，
	/// 让 UI 反映真实、也让下次恢复按"开"走。
	/// <para>
	///  与 <see cref="KbPowerOn"/> 的 setter 严格区分：这里不写"用户意图"标记、
	/// 不碰 <see cref="KbPowerExplicitOff"/> —— 它不是用户动作，是硬件回灌；否则会把
	/// <c>HasUserLightingIntent</c> 的语义污染成"硬件开过灯"。</para>
	/// </summary>
	internal void KbPowerSyncFromHardware(bool on)
	{
		// 显式关过 ⇒ 硬件报 On 不改写（否则"关灯后又被硬件状态拉起"）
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
	/// 只清掉"显式关过"那条陈旧标记。
	/// 用于"LM 缓存已经是 On、只有标记还在"这一种背离 —— 此时
	/// <see cref="KbPowerSyncFromHardware"/> 那条路会因为 <c>_kbPowerOn == on</c> 而无事可做。
	/// <para> 不写"用户意图"标记（<c>HasUserLightingIntent</c> 只认用户动作）；不改 <c>_kbPowerOn</c>；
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

	public Color EffectColor = Color.White;

	public volatile bool EffectRandom = true;

	public volatile int EffectSpeed = 12;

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

	private static readonly byte[] StepOff = new byte[9] { 0, 8, 1, 0, 0, 0, 0, 0, 0 };

	private readonly byte[] _scaledFrame = new byte[512];

	/// <summary>自定义层引擎的帧捕获钩子：非空时帧写进该缓冲而不是 HID。</summary>
	internal Action<byte[], int>? FrameCapture;

	/// <summary>true=作为自定义层的子渲染引擎运行（不下发 HID、不写日志/配置）。</summary>
	internal bool IsLayerEngine;

	private readonly byte[][] _frameChunks = (from _ in Enumerable.Range(0, 8)
		select new byte[65]).ToArray();

	private readonly FramePacer _pacer = new FramePacer(new SystemFrameClock());

	/// <summary>帧线程唤醒信号：静态分支的长等待靠它立刻退出或重绘，换效果和调参都不用干等。</summary>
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

	private HidDeviceWin? ResolveDevice(bool logCandidates = true)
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
			if (logCandidates)
			{
				Logger.WriteLine($"RGB HID candidate: {item.DeviceInfo} out={item.OutputReportLength} feature={item.FeatureReportLength} score={num2}");
			}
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
		if (_reconnecting) return false;
		lock (_lock)
		{
			if (_disposed || _ending || _firmwareWriting || _reconnecting) return false;
			try
			{
				return ConnectCoreLocked() == ConnectOutcome.Success;
			}
			catch (Exception ex)
			{
				CloseStreamLocked(sendOff: false);
				LastError = "连接异常: " + ex.Message;
				Logger.WriteLine("RGB connect FAIL: " + LastError);
				return false;
			}
		}
	}

	private ConnectOutcome ConnectCoreLocked()
	{
		if (LegacyLightingGate.DisableLegacyKeyboardRendering)
		{
			LastError = "键盘灯已由 TopLapRGB 宿主接管";
			return ConnectOutcome.NoDevice;
		}
		CloseStreamLocked(sendOff: false);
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
			CloseStreamLocked(sendOff: false);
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
		if (LegacyLightingGate.DisableLegacyKeyboardRendering) return false;
		if (_stream == null) return false;
		_firmwarePlayback = false;
		if (!SetFeatureWithRetry(_stream, Step1))
		{
			return false;
		}
		if (!WriteWithRetry(_stream, _blankChunk))
		{
			return false;
		}
		if (!SetFeatureWithRetry(_stream, Step2))
		{
			return false;
		}
		return true;
	}

	public async Task<bool> EnsureHidReadyAsync()
	{
		if (LegacyLightingGate.DisableLegacyKeyboardRendering) return false;
		if (ControllerAvailability == FeatureAvailability.Supported)
		{
			if (_stream != null) return true;
			lock (_reconnectLock)
			{
				if (_disposed || _ending || _firmwareWriting || _reconnecting)
				{
					return false;
				}
				_reconnecting = true;
			}
			bool reconnected = false;
			try
			{
				reconnected = await Task.Run(Reconnect)
					.WaitAsync(TimeSpan.FromMilliseconds(3000L))
					.ConfigureAwait(continueOnCapturedContext: false);
			}
			catch (Exception ex)
			{
				Logger.WriteLine("RGB reconnect 超时或异常: " + ex.Message);
			}
			finally
			{
				lock (_reconnectLock)
				{
					_reconnecting = false;
				}
			}
			if (reconnected)
			{
				_failCount = 0;
				_reconnectFailureLogged = false;
				return true;
			}
			RequestReconnect();
			return reconnected;
		}
		if (ControllerAvailability == FeatureAvailability.Unsupported)
		{
			if (_lastControllerProbeTicks != 0
				&& Stopwatch.GetElapsedTime(_lastControllerProbeTicks).TotalSeconds < 5.0)
			{
				return false;
			}
			ControllerAvailability = FeatureAvailability.Unknown;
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
				CloseStreamLocked(sendOff: false);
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
			_lastControllerProbeTicks = Stopwatch.GetTimestamp();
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
		if (LegacyLightingGate.DisableLegacyKeyboardRendering) return false;
		if (ReconnectProbe != null)
		{
			bool probeOk = ReconnectProbe();
			if (probeOk)
			{
				_failCount = 0;
				_reconnectFailureLogged = false;
			}
			return probeOk;
		}
		lock (_lock)
		{
			if (_disposed || _ending || _firmwareWriting) return false;
			CloseStreamLocked(sendOff: false);
		}
		Thread.Sleep(100);
		HidDeviceWin hidDeviceWin = ResolveDevice(logCandidates: false);
		if (hidDeviceWin == null)
		{
			LastError = "未找到兼容的键盘 HID 设备";
			return false;
		}
		if (!hidDeviceWin.Open())
		{
			LastError = "打开 HID 失败（设备被占用或权限不足）";
			hidDeviceWin.Dispose();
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
			CloseStreamLocked(sendOff: false);
			_stream = hidDeviceWin;
			DeviceInfo = hidDeviceWin.DeviceInfo;
			IdentifyLightingFirmware(hidDeviceWin);
			if (!EnterCustomMode())
			{
				LastError = "初始化 RGB 模式失败（feature report 被拒）";
				CloseStreamLocked(sendOff: false);
				return false;
			}
			LastError = "";
			InvalidatePerKeyHidProbe();
			byte[]? replay = _stop ? new byte[BufSize] : _lastFrame;
			if (replay != null && !WriteFrameCoreLocked(replay))
			{
				Logger.WriteError("[hid-fx] RGB reconnect 首帧重放失败，继续帧流重试");
			}
			return true;
		}
	}

	private bool ReconnectDesired()
	{
		if (_disposed || _ending || _firmwareWriting || LegacyLightingGate.DisableLegacyKeyboardRendering)
		{
			return false;
		}
		int pending = Volatile.Read(ref _pendingMode);
		if (_stop && pending < 0)
		{
			return false;
		}
		return _activeMode >= 0 || pending >= 0;
	}

	private void RequestReconnect()
	{
		if (!ReconnectDesired())
		{
			return;
		}
		lock (_reconnectLock)
		{
			if (_disposed || _ending || _firmwareWriting)
			{
				return;
			}
			if (_reconnecting)
			{
				return;
			}
			_reconnecting = true;
		}
		Task.Run(ReconnectLoop);
	}

	private void ReconnectLoop()
	{
		int delayMs = 500;
		try
		{
			while (ReconnectDesired())
			{
				Thread.Sleep(delayMs);
				if (!ReconnectDesired())
				{
					break;
				}
				bool ok = false;
				try
				{
					ok = Reconnect();
				}
				catch (Exception ex)
				{
					LastError = ex.Message;
				}
				if (ok)
				{
					_failCount = 0;
					_reconnectFailureLogged = false;
					Logger.WriteError("[hid-fx] RGB reconnect OK: " + DeviceInfo + " · mode=" + _activeMode);
					return;
				}
				if (!_reconnectFailureLogged)
				{
					_reconnectFailureLogged = true;
					Logger.WriteError("[hid-fx] RGB reconnect fail，等待设备恢复：" + LastError);
				}
				delayMs = Math.Min(delayMs * 2, 15000);
			}
		}
		finally
		{
			lock (_reconnectLock)
			{
				_reconnecting = false;
			}
		}
	}

	public bool SendFrame(byte[] buf) => SendFrame(buf, null);

	private bool SendFrame(byte[] buf, int? effectGeneration, int? brightness = null)
	{
		if (LegacyLightingGate.DisableLegacyKeyboardRendering) return false;
		if (effectGeneration is int captureGen && FrameCapture != null)
		{
			if (_stop || captureGen != _generation) return false;
			FrameCapture(buf, captureGen);
			return true;
		}
		bool flag = false;
		bool needReconnect = false;
		if (_firmwareWriting || _disposed || _ending) return false;
		lock (_lock)
		{
			if (_firmwareWriting || _disposed || _ending)
			{
				return false;
			}
			if (effectGeneration is int generation && (_stop || generation != _generation))
			{
				return false;
			}
			if (_reconnecting || _stream == null)
			{
				needReconnect = true;
			}
			else
			{
				flag = WriteFrameLocked(buf, brightness ?? Brightness);
				if (flag)
				{
					_failCount = 0;
					_successFrames++;
					Heartbeat();
				}
			}
		}
		if (flag)
		{
			return true;
		}
		if (effectGeneration is int stoppedGeneration && (_stop || stoppedGeneration != _generation)) return false;
		if (needReconnect)
		{
			RequestReconnect();
			return false;
		}
		RegisterFail();
		RequestReconnect();
		return false;
	}

	private bool WriteFrameLocked(byte[] buf, int brightness)
	{
		byte[] array = buf;
		if (brightness < 100)
		{
			array = _scaledFrame;
			for (int i = 0; i < 512; i++)
			{
				array[i] = (byte)(buf[i] * brightness / 100);
			}
		}
		if (!WriteFrameCoreLocked(array))
		{
			return false;
		}
		_lastFrame = (byte[])array.Clone();
		return true;
	}

	private bool WriteFrameCoreLocked(byte[] frame)
	{
		HidDeviceWin? stream = _stream;
		if (stream == null)
		{
			return false;
		}
		if (!SetFeatureWithRetry(stream, Step3))
		{
			LogSendFail("step3");
			return false;
		}
		for (int j = 0; j < 8; j++)
		{
			byte[] array2 = _frameChunks[j];
			Array.Copy(frame, j * 64, array2, 1, 64);
			if (!WriteWithRetry(stream, array2))
			{
				LogSendFail($"chunk{j}");
				return false;
			}
		}
		return true;
	}

	private static bool SetFeatureWithRetry(HidDeviceWin stream, byte[] report)
	{
		for (int attempt = 0; attempt < 3; attempt++)
		{
			if (stream.SetFeature(report))
			{
				return true;
			}
			if (attempt < 2)
			{
				Thread.Sleep(10);
			}
		}
		return false;
	}

	private static bool WriteWithRetry(HidDeviceWin stream, byte[] report)
	{
		for (int attempt = 0; attempt < 3; attempt++)
		{
			if (stream.Write(report))
			{
				return true;
			}
			if (attempt < 2)
			{
				Thread.Sleep(10);
			}
		}
		return false;
	}

	/// <summary>释放当前流；需要时先发送熄灯控制包，避免设备停在实时模式最后一帧。</summary>
	private void CloseStreamLocked(bool sendOff)
	{
		HidDeviceWin? stream = _stream;
		_stream = null;
		DeviceInfo = "未连接";
		if (stream == null)
		{
			return;
		}
		if (sendOff && !_handedBackToFirmware)
		{
			try
			{
				SetFeatureWithRetry(stream, StepOff);
			}
			catch
			{
			}
		}
		stream.Dispose();
	}

	private void RegisterFail()
	{
		if (Interlocked.Increment(ref _failCount) == 10)
		{
			LastError = "键盘 RGB 设备异常（连续发送失败），正在等待设备恢复";
			Logger.WriteError("[hid-fx] RGB device lost: " + LastError);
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
	///  （同方单键 RGB 开机闪烁诊断）：HID 帧流 start/stop 时序日志（仅开机前 15s、非宝龙达）。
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
			return; //  宝龙达不走 HID 帧流路径（彩虹/只读另有日志）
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

	/// <summary>
	/// 键盘灯帧流的唯一控制入口。相同模式只更新参数，不重建线程；切换模式由当前帧线程热切换。
	/// <paramref name="reload" /> 仅用于自定义效果定义已改、需要在同一线程内重建渲染层的情况。
	/// </summary>
	public bool ApplyMode(int mode, bool persist = false, bool reload = false)
	{
		lock (_startLock)
		{
			if (_disposed || _ending) return false;
			if (LegacyLightingGate.DisableLegacyKeyboardRendering) return false;
			if (_firmwareWriting)
			{
				if (mode < 0) return false;
				_deferredFirmwareMode = mode;
				_deferredFirmwareReload = reload;
				_deferredFirmwarePersist = persist;
				return true;
			}
			if (mode < 0)
			{
				if (!IsLayerEngine) LogBootHid($"skip(mode={mode} · 模式号无效 · activeMode={_activeMode} · threadAlive={_effectThread?.IsAlive ?? false})");
				return false;
			}
			if (IsCustomMode(mode) && UserEffectForMode(mode) == null)
			{
				Logger.WriteError($"[custom-fx] 自定义效果 mode={mode} 不可用，回落静态");
				mode = ModeStatic;
			}

			if (HidStreamerEffects.IsFirmware(mode))
			{
				if (_effectThread != null && !StopEffectInternal(turnOff: false))
				{
					LastError = "上一帧流尚未退出，已拒绝重复启动";
					return false;
				}
				lock (_lock)
				{
					bool ok = PlayFirmware(mode, persist);
					if (ok) _activeMode = mode;
					else Logger.WriteError("[hid-fx] 固件灯效下发失败 mode=" + mode);
					return ok;
				}
			}

			bool threadAlive = _effectThread is { IsAlive: true } && !_stop;
			if (threadAlive && !_firmwarePlayback)
			{
				if (mode == _activeMode && !reload)
				{
					if (Volatile.Read(ref _pendingMode) >= 0)
					{
						// 帧线程可能已经退出效果循环、正要把待切换模式取走：此时改写回当前模式让它重载，
						// 直接清空会让帧线程取到 -1 后按无待处理退出。
						Interlocked.Exchange(ref _pendingMode, mode);
					}
					_stopSignal.Set();
					return true;
				}
				Interlocked.Exchange(ref _pendingMode, mode);
				_stopSignal.Set();
				if (!IsLayerEngine)
				{
					string action = mode == _activeMode ? "热重载" : "热切换";
					LogBootHid($"{action}(mode={mode} · activeMode={_activeMode} · threadAlive=True)");
					Logger.WriteError("[hid-fx] " + action + "请求 mode=" + mode + "（线程不重启 · 当前=" + _activeMode + "）");
				}
				return true;
			}

			if (_effectThread != null && !StopEffectInternal(turnOff: false))
			{
				LastError = "上一帧流尚未退出，已拒绝重复启动";
				return false;
			}
			if (_firmwarePlayback && !ReinitCustomModeLocked())
			{
				LastError = "初始化 RGB 模式失败（feature report 被拒）";
				return false;
			}
			return StartFrameThreadLocked(mode);
		}
	}

	private bool StartFrameThreadLocked(int mode)
	{
		if (_effectThread is { IsAlive: true })
		{
			LastError = "键盘灯帧流已在运行，已拒绝重复启动";
			if (!IsLayerEngine)
			{
				Logger.WriteError("[hid-fx] 拒绝重复启动帧线程（旧线程仍在运行 · activeMode=" + _activeMode + " · 请求=" + mode + "）");
			}
			return false;
		}
		if (!IsLayerEngine)
		{
			LogBootHid($"start(mode={mode} · activeMode={_activeMode} · stopping={_stop} · threadAlive=False)");
			Logger.WriteError("[hid-fx] start(mode=" + mode + " · previous=" + _activeMode + ")");
		}
		_effectThread = null;
		_lastFrame = null;
		int gen = Interlocked.Increment(ref _generation);
		_activeMode = mode;
		Interlocked.Exchange(ref _pendingMode, -1);
		_stop = false;
		_stopSignal.Reset();
		Thread thread = new(() =>
		{
			RunEffectLoop(mode, gen);
		})
		{
			IsBackground = true,
			Name = "MROToolkit RGB",
			Priority = ThreadPriority.Normal
		};
		_effectThread = thread;
		thread.Start();
		return true;
	}

	/// <summary>兼容旧调用：所有请求仍统一进入 <see cref="ApplyMode" />。</summary>
	public void StartMode(int mode, bool persist = false) => ApplyMode(mode, persist);

	public bool ApplyBrightnessToDevice()
	{
		if (LegacyLightingGate.DisableLegacyKeyboardRendering) return false;
		if (_firmwareWriting || _disposed || _ending) return false;
		bool sent;
		lock (_lock)
		{
			if (_stream == null)
			{
				return false;
			}
			if (_firmwarePlayback && HidStreamerEffects.IsFirmware(_activeMode)) return PlayFirmware(_activeMode);
			sent = _stream.SetFeature(Step3);
		}
		if (sent)
		{
			_stopSignal.Set();
		}
		return sent;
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
                ApplyMode(mode);
            }
            Logger.WriteError("[hid-fx] 唤醒重连：connect=" + connected + " · replayMode=" + (resumeMode ? mode : -1));
            return connected;
        }
    }

	private bool ReinitCustomModeLocked()
	{
		if (LegacyLightingGate.DisableLegacyKeyboardRendering) return false;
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
		if (LegacyLightingGate.DisableLegacyKeyboardRendering) return false;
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
			ApplyMode(ModeStatic);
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
		if (LegacyLightingGate.DisableLegacyKeyboardRendering) return false;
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
				_deferredFirmwareReload = false;
				_deferredFirmwarePersist = false;
				_firmwareWriting = true;
			}
			try
			{
				// 帧线程也用 _lock。必须先停帧，再锁传输。
				StopEffectInternal(turnOff: false);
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
					bool requestedReload = _deferredFirmwareReload;
					bool requestedPersist = _deferredFirmwarePersist;
					_deferredFirmwareMode = null;
					_deferredFirmwareReload = false;
					_deferredFirmwarePersist = false;
					_firmwareWriting = false;
					if (!_disposed && !_ending && _stream != null)
					{
						if (resumePreviousMode && requested == -1) StopEffectInternal(turnOff: true);
						else if (resumePreviousMode && !_reconnecting && ReferenceEquals(_stream, commandStream) && KbPowerOn
							&& (requested ?? previousMode) >= 0) ApplyMode(requested ?? previousMode, requestedPersist, requestedReload);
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
		if (LegacyLightingGate.DisableLegacyKeyboardRendering) return false;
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
			StopEffectInternal(turnOff: false);
			if (_stream == null)
			{
				return false;
			}
			// 交还的是固件自带动画（呼吸 + 内置配色），不依赖用户色槽，避免退出后停在某个被改过的单色上。
			bool ok;
			lock (_lock)
			{
				if (_stream == null) return false;
				if (Archive is { } archive && FirmwareArchive.Resolve(archive) is { } validArchive)
				{
					// 存档优先：退出后键盘自己跑存档的那套。带保存位，保证关机再开机也是它。
					FirmwareFrameSet set = FirmwareFrameSet.FromArchive(validArchive, _lightingFirmware, persist: true);
					int written = set.WriteTo(_stream.SetFeature, _stream.Write, detail => Logger.WriteError("[kb-archive] " + detail));
					Logger.WriteError($"[kb-archive] 退出交还存档（mode={set.Mode} · 保存=1 · 帧 {written}/{set.Writes.Count}）");
					return written == set.Writes.Count;
				}
				if (HidStreamerEffects.IsFirmwareAllowed(previous) && !(FirmwareProtocol.IsCustomFrameMode(previous) && _firmwareCustomFrame == null))
				{
					// 退出后键盘自己跑当前固件效果：重发一次（闪存在应用时已保存，这里不写 eFlash）。
					FirmwareFrameSet set = BuildLiveFirmwareSet(previous, persist: false);
					int written = set.WriteTo(_stream.SetFeature, _stream.Write, detail => Logger.WriteError("[hid-fx] " + detail));
					ok = written == set.Writes.Count;
					Logger.WriteError($"[hid-fx] 退出交还固件效果（mode={previous} · control=2 · 保存=0 · light={light}）⇒ " + (ok ? "OK" : "FAIL"));
					return ok;
				}
				// 本地渲染效果无法留驻：回落为固件呼吸（不写 eFlash）。
				byte[] fallback = HidStreamerEffects.FirmwareFrame(HidStreamerEffects.FirmwareBase + 2, light, 5, 0);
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
				_deferredFirmwareReload = false;
				_deferredFirmwarePersist = false;
				return;
			}
			StopEffectInternal(turnOff: true);
		}
	}

	/// <summary>
	/// TopLapRGB 接管键盘灯：停掉 MRT 帧流，发送熄灯控制包释放实时模式并关闭 HID 句柄。
	/// <para>接管期间固件灯效由 TopLapRGB 改写，记录为「固件状态已不是 MRT 的」：
	/// 切回后再次推帧前会先重新进入自定义模式。</para>
	/// </summary>
	public void SuspendForTopLapRgb()
	{
		lock (_startLock)
		{
			if (_disposed || _ending) return;
			int pendingMode = Interlocked.Exchange(ref _pendingMode, -1);
			if (pendingMode >= 0) _suspendedMode = pendingMode;
			else if (_activeMode >= 0) _suspendedMode = _activeMode;
			if (_effectThread != null || _activeMode >= 0 || pendingMode >= 0)
				StopEffectInternal(turnOff: false);
			lock (_lock)
			{
				CloseStreamLocked(sendOff: true);
			}
			_firmwarePlayback = true;
		}
	}

	/// <summary>
	/// 切回 MRT 原生后恢复接管前的 MRT 灯效帧流。
	/// <para>TopLapRGB 交还固件时会把键盘切到固件灯效或自定义画面，恢复前先按
	/// <see cref="_firmwarePlayback" /> 重新进入自定义模式，避免帧流推上去不生效。</para>
	/// </summary>
	/// <returns>是否恢复了接管前的 MRT 灯效。</returns>
	public bool ResumeAfterTopLapRgb()
	{
		lock (_startLock)
		{
			int mode = _suspendedMode;
			_suspendedMode = -1;
			if (_disposed || _ending || mode < 0 || !KbPowerOn) return false;
			if (LegacyLightingGate.DisableLegacyKeyboardRendering) return false;
			if (_stream == null)
			{
				try
				{
					Connect();
				}
				catch (Exception ex)
				{
					Logger.WriteLine("[hid-fx] 切回 MRT 原生时连接键盘失败：" + ex.Message);
				}
			}
			bool resumed = ApplyMode(mode);
			Logger.WriteError("[hid-fx] 切回 MRT 原生：清理 TopLapRGB 交还状态并恢复 HID 灯效 mode=" + mode
				+ " ⇒ " + (resumed ? "OK" : "未生效"));
			return resumed;
		}
	}

	/// <summary>
	/// 停帧流本身。<paramref name="turnOff" />=false 只退出帧线程，用于换效果或写入固件帧；
	/// true 在停帧后再发送熄灯控制包，退出实时模式并关闭背光。
	/// </summary>
	private bool StopEffectInternal(bool turnOff)
	{
		if (!IsLayerEngine)
		{
			LogBootHid($"stop(stream={(this._stream != null ? "connected" : "null")} · activeMode={_activeMode} · threadAlive={_effectThread?.IsAlive ?? false} · turnOff={turnOff})");
			Logger.WriteError("[hid-fx] stop(activeMode=" + _activeMode + " · threadAlive=" + (_effectThread?.IsAlive ?? false) + " · turnOff=" + turnOff + ")");
		}
		_stop = true;
		if (turnOff) InvalidateLocalFrame();
		Interlocked.Increment(ref _generation);
		_stopSignal.Set();
		Interlocked.Exchange(ref _pendingMode, -1);
		// 有了唤醒信号，线程会在一个节拍内退出；万一卡在 HID 写里，再按旧的 500ms 兜底，
		// 不能留下旧线程和新线程同时下发（共用同一份帧缓冲，会出半帧/花屏）。
		Thread? thread = _effectThread;
		if (thread != null && thread.IsAlive && !thread.Join(100) && !thread.Join(400))
		{
			LastError = "键盘灯帧线程仍在退出，已拒绝重复启动";
			if (!IsLayerEngine)
			{
				Logger.WriteError("[hid-fx] frame-loop-exit timeout；保留原线程，等待其自行结束");
			}
			return false;
		}
		_stopSignal.Reset();
		_effectThread = null;
		_activeMode = -1;
		if (turnOff)
		{
			bool offOk = false;
			lock (_lock)
			{
				if (_stream != null)
				{
					offOk = SetFeatureWithRetry(_stream, StepOff);
					if (!offOk)
					{
						LogSendFail("off");
					}
					_lastFrame = null;
				}
			}
			if (!IsLayerEngine)
			{
				Logger.WriteError("[hid-fx] 停帧并熄灯 ⇒ " + (offOk ? "OK" : "FAIL"));
			}
			_firmwarePlayback = true;
		}
		return true;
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
			_stopSignal.Reset();
			if (IsCustomMode(next) && UserEffectForMode(next) == null)
			{
				Logger.WriteError($"[custom-fx] 自定义效果 mode={next} 不可用，回落静态");
				next = ModeStatic;
			}
			bool sameMode = next == mode;
			_activeMode = next;
			mode = next;
			Logger.WriteError(sameMode
				? "[hid-fx] 同模式热重载生效 mode=" + mode
				: "[hid-fx] 热切换生效 mode=" + mode);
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
			if (IsCustomMode(mode))
			{
				EffectUserCustom(mode, generation);
				return;
			}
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
				EffectStrobeSync(generation);
				break;
			case 25:
				EffectStaticLively(generation);
				break;
			case 26:
				EffectWaveRainbow(generation);
				break;
			case 27:
				EffectMarqueeComet(generation);
				break;
			case 28:
				EffectReactiveSpread(generation);
				break;
			case 31:
				EffectBreathingRainbow(generation);
				break;
			case 32:
				EffectRaindropDots(generation);
				break;
			case 33:
				EffectBlinkStarfield(generation);
				break;
			case 34:
				EffectMarqueeLaser(generation);
				break;
			case 35:
				EffectWaveDual(generation);
				break;
			case 37:
				EffectMarqueeSnake(generation);
				break;
			case 38:
				EffectAudioSpectrum(generation);
				break;
			case 40:
				EffectFlameBlaze(generation);
				break;
			case 41:
				EffectRaindropIce(generation);
				break;
			case 44:
				EffectScreenCrosshair(generation);
				break;
			case 45:
				EffectScreenSync(generation);
				break;
			case 46:
				EffectStrobeNeon(generation);
				break;
			case 47:
				EffectWaveSpectrum(generation);
				break;
			case 48:
				EffectReactiveTypeWarm(generation);
				break;
			case 49:
				EffectRipplePulse(generation);
				break;
			case 50:
				EffectRotateAllKeys(generation);
				break;
			case 51:
				EffectMarqueeAurora(generation);
				break;
			case 52:
				EffectRippleAurora(generation);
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
			SnapshotLocalFrame(cur);
			int brightness = Brightness;
			bool brightnessChanged = brightness != lastBrightness;
			if (staticFrame)
			{
				// 静态灯效：画面不变就不重发，每秒补一帧保持 HID 控制器活跃并尽早发现掉线。
				bool changed = !hasPrev || !cur.AsSpan().SequenceEqual(prev);
				bool keepAlive = Stopwatch.GetElapsedTime(lastSendTicks).TotalSeconds >= StaticKeepAliveSeconds;
				if (changed || brightnessChanged || keepAlive)
				{
					bool sent = SendFrame(cur, generation, brightness);
					if (sent)
					{
						if (changed)
						{
							Swap(ref prev, ref cur);
							hasPrev = true;
						}
						lastBrightness = brightness;
						lastSendTicks = Stopwatch.GetTimestamp();
						frames++;
					}
				}
				// 静态效果的重发间隔；被唤醒后立刻回到循环顶部重新判断：停帧流会退出，参数变化直接重绘。
				if (_stopSignal.Wait(250))
				{
					_stopSignal.Reset();
				}
				continue;
			}
			// 动画灯效：与上一帧完全一致就不重复下发，省 USB 与 CPU，画面无差别。
			if (brightnessChanged || !hasPrev || !cur.AsSpan().SequenceEqual(prev))
			{
				if (SendFrame(cur, generation, brightness))
				{
					lastBrightness = brightness;
					Swap(ref prev, ref cur);
					hasPrev = true;
				}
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
		if (!IsLayerEngine)
		{
			Logger.WriteError("[hid-fx] frame-loop-exit(mode=" + _activeMode + " · gen=" + generation + " · stopping=" + _stop + " · frames=" + frames + ")");
		}
	}

	private static void Swap(ref byte[] a, ref byte[] b) => (a, b) = (b, a);

	// 睡眠节拍共享：每帧 sleep = clamp(10*sleepP/speed, 5, 80) ms，相位按 speed/10 步进（参考 ROG 效果实现）。
	private double EffectPhase(double perFrame, double sleepP, double step)
	{
		double rate = Math.Clamp(EffectSpeed, 1, 20) / 10.0;
		double ms = Math.Clamp(sleepP / rate, 5.0, 80.0);
		return perFrame * rate * step * (1000.0 / ms) / 30.0;
	}

	private double EffectFrames(double sleepP, double step)
	{
		double rate = Math.Clamp(EffectSpeed, 1, 20) / 10.0;
		double ms = Math.Clamp(sleepP / rate, 5.0, 80.0);
		return step * (1000.0 / ms) / 30.0;
	}

	// 随机模式输出原色；固定色按亮度乘到选定颜色上，白色视为不染色。
	private void EffectMixColor(byte[] buf, int offset, double r, double g, double b)
	{
		byte pr = (byte)Math.Clamp((int)r, 0, 255);
		byte pg = (byte)Math.Clamp((int)g, 0, 255);
		byte pb = (byte)Math.Clamp((int)b, 0, 255);
		if (EffectRandom)
		{
			SetKey(buf, offset, pr, pg, pb);
			return;
		}
		Color c = EffectColor;
		if (c.R == 255 && c.G == 255 && c.B == 255)
		{
			SetKey(buf, offset, pr, pg, pb);
			return;
		}
		double peak = Math.Max(pr, Math.Max(pg, pb)) / 255.0;
		SetKey(buf, offset, (byte)(c.R * peak), (byte)(c.G * peak), (byte)(c.B * peak));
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

	private static readonly Color[] AudioColumnColors =
	{
		Color.FromArgb(0, 160, 255), Color.FromArgb(0, 220, 220), Color.FromArgb(120, 255, 120),
		Color.FromArgb(255, 220, 80), Color.FromArgb(255, 140, 60), Color.FromArgb(255, 80, 140),
		Color.FromArgb(190, 90, 255), Color.FromArgb(80, 150, 255)
	};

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
		int persistedMode = (_activeMode >= 0) ? _activeMode : Math.Max(0, _lastSavedMode);
		if (FirmwareProtocol.IsCustomFrameMode(persistedMode))
		{
			persistedMode = _lastSavedMode >= 0 && !FirmwareProtocol.IsCustomFrameMode(_lastSavedMode) ? _lastSavedMode : 0;
		}
		handler.AppendFormatted(persistedMode);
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
		stringBuilder.AppendLine($"customMode={_customModeId ?? ""}");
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
		stringBuilder.AppendLine($"effectColor={EffectColor.ToArgb()}");
		stringBuilder.AppendLine($"effectRandom={(EffectRandom ? 1 : 0)}");
		stringBuilder.AppendLine($"effectSpeed={EffectSpeed}");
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
		// （① 安装后灯被熄灭）：QueueSaveConfig 的全部调用点都是用户的灯光操作
		// （RgbForm/SettingsForm 的点击、拖拽），与本类 Dispose 里那次无条件 SaveConfig 不同，
		// 因此这里可以安全地记下"显式设置过灯效"（否则纯 HID 用户永远等不到标记）。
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
				// （① 安装后灯被熄灭）：加载阶段不写"用户已配置"标记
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
			case "customMode":
				_customModeId = text2.Length == 0 ? null : text2;
				continue;
			}
			if (int.TryParse(text2, out var result))
			{
				switch (text)
				{
				case "mode":
					if (!FirmwareProtocol.IsCustomFrameMode(result))
					{
						_lastSavedMode = result;
					}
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
					// （亮度 0 归一化）：这是"上一次非 0 的亮度"的持久化来源 ——
					// rgb.cfg 里那个 brightness 键本来就是用户上次调的值（见 SerializeConfig），
					// 所以 不新造配置键，只在这里把非 0 的历史 latch 住。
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
					if (IsCustomMode(result))
					{
						KbHidMode = result;
						break;
					}
					int localMode = Math.Clamp(result, 0, 50);
					KbHidMode = HidStreamerEffects.IsFirmware(result)
						? HidStreamerEffects.ResolveSavedMode(result)
						: LegacyModeMap.Resolve(localMode);
					break;
				}
				case "effectColor":
				case "rogColor":
					if (result == -1)
					{
						EffectRandom = true;
					}
					else
					{
						EffectColor = Color.FromArgb(result);
					}
					break;
				case "effectRandom":
				case "rogRandom":
					EffectRandom = result != 0;
					break;
				case "effectSpeed":
				case "rogSpeed":
					EffectSpeed = Math.Clamp(result, 1, 20);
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
					// （根因①）：读到的 0 就是"显式关过"的另一条证据来源（与 setter 同一票），
					// 必须在 _loadingConfig 期间也记上 —— 它决定"硬件报 On 也不能自动开灯"。
					KbPowerExplicitOff = result == 0;
					// （① 安装后灯被熄灭）：rgb.cfg 里明确写着 kbPower=0 只可能来自用户的关灯动作
					// （SerializeConfig 的缺省写出恒为 1，退出时那次无条件 SaveConfig 也只会写 1），
					// 因此这是"显式选择"的可靠证据，而不是"文件存在"这种猜测 ⇒ 情况 C：
					// 即使用户从没碰过其它灯光 UI，也必须按他的意愿恢复成"关"，不能被当成"从未配置"。
					//  只在读到的值为 0 时写标记；值为 1 与默认值不可区分，故不作证据。
					if (result == 0)
					{
						LightingSettingsStore.MarkUserLightingIntent("rgb.cfg kbPower=0（用户明确关过键盘灯）");
					}
					break;
				}
			}
		}
		SanitizeArchiveConfig();
		SanitizeCustomConfig();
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
			StopEffectInternal(turnOff: false);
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
			CloseStreamLocked(sendOff: !_handedBackToFirmware);
		}
	}
}
