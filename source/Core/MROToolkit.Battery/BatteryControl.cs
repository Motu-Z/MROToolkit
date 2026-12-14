using System;
using MROToolkit.Properties;
using System.Diagnostics;
using System.Threading.Tasks;
using MROToolkit.Hardware;
using MROToolkit.Helpers;
namespace MROToolkit.Battery;

public static class BatteryControl
{

	// charge_limit 归一，不再从 config 的 charge_full 读。

	// 开机与"显示器唤醒/合盖/休眠恢复"这些 AutoBattery() 路径会走 SetBatteryLimitFull()

	private static bool _chargeFull = AppConfig.Get("charge_limit", 100) >= 100;

	private static readonly UserGestureLease _userLimitLease = new UserGestureLease();

	public static bool chargeFull
	{
		get
		{
			return _chargeFull;
		}
		set
		{
			AppConfig.Set("charge_full", value ? 1 : 0);
			_chargeFull = value;
		}
	}

	internal static bool CaptureChargeLimitGesture()
	{
		return _userLimitLease.Capture();
	}

	internal static void ResetChargeLimitGesture()
	{
		_userLimitLease.Reset();
	}

	public static bool ApplyChargeLimitFromUserGesture(int limit)
	{
		if (!_userLimitLease.IsActive)
		{
			Logger.WriteLine($"EC 充电上限写入被拒绝：没有真实用户手势凭证（请求 {limit}%）");
			RestoreChargeLimitDisplay();
			return false;
		}
		_userLimitLease.Consume();
		return SetBatteryChargeLimit(limit);
	}

	public static void ToggleBatteryLimitFull()
	{
		if (chargeFull)
		{
			SetBatteryChargeLimit();
		}
		else
		{
			SetBatteryLimitFull();
		}
	}

	public static void SetBatteryLimitFull()
	{
		chargeFull = true;
		if (EcChargeLimit.IsAvailableOnThisMachine())
		{
			SetBatteryChargeLimit(100);
		}
		Program.settingsForm.VisualiseBatteryFull();
	}

	public static void AutoBattery(bool init = false)
	{

		// 的唯一出口 —— 开机 Program.SetAutoModes(init:true)、会话结束 SystemEvents_SessionEnding，
		// 以及 SettingsForm.HandlePowerBroadcast 的挂起恢复/合盖/显示器点亮三处。

		// ⇒ 门控判据**复用既有单一真源** BatteryControl.ReestablishArmed()（= charge_limit_lock==1 ||
		// charge_limit_slider==1）—— 与 EC 侧重确立保护 BatteryControl.EnsureChargeLimitHeld、
		// ChargeLimitMonitor.Tick 的周期兜底用的是同一个谓词（界面侧 ChargeLimitEcPathActive 是它的等价写法），

		if (!ReestablishArmed())
		{
			Logger.WriteLine($"限充门控：自动路径跳过写 EC（{LockConfigKey} 与 {SliderConfigKey} 都是关 ⇒ EC 直写方式未生效，充电上限由 GCU 官方路径负责；⛔ 本次一个字节都不写 EC）");
			return;
		}
		if (chargeFull && !init)
		{
			SetBatteryLimitFull();
		}
		else
		{
			SetBatteryChargeLimit();
		}
	}

	internal const string LockConfigKey = "charge_limit_lock";

	internal const string ModeConfigKey = "charge_limit_mode";

	/// <summary>三档上限：长效 100（＝不限制）/ 平衡 80 / 工作站 60。</summary>
	private static readonly int[] ModePercents = new int[3] { 100, 80, 60 };

	private static int NormalizeMode(int percent)
	{
		foreach (int candidate in ModePercents)
		{
			if (candidate == percent)
			{
				return percent;
			}
		}
		return 80;
	}

	/// <summary>开关（EC 限充／实验）是否打开 —— 记忆值，EC 回读在 SyncChargeLimitSwitch 里覆盖它。</summary>
	public static bool LockEnabled()
	{
		return AppConfig.Get(LockConfigKey, 0) == 1;
	}

	public static void SetLockEnabled(bool on)
	{
		AppConfig.Set(LockConfigKey, on ? 1 : 0);
	}

	/// <summary>记忆的档位（不看 EC）—— 用于判断「本该存在限充」。</summary>
	public static int StoredModePercent()
	{
		return NormalizeMode(AppConfig.Get(ModeConfigKey, 80));
	}

	public static void SetSelectedModePercent(int percent)
	{
		if (NormalizeMode(percent) == percent)
		{
			AppConfig.Set(ModeConfigKey, percent);
		}
	}

	public static int SelectedModePercent()
	{
		int num = ResolveDisplayLimitPercent();
		if (EcChargeLimit.IsSupportedLimit(num) && num < 100)
		{
			return num;
		}
		return StoredModePercent();
	}

	public static int PreferredLimitPercent()
	{
		return SelectedModePercent();
	}

	public static bool SetBatteryChargeLimit(int setLimit = -1)
	{
		if (setLimit < 0)
		{
			setLimit = AppConfig.Get("charge_limit");
		}
		if (!EcChargeLimit.IsSupportedLimit(setLimit))
		{
			Logger.WriteLine($"充电上限 {setLimit}% 不在支持区间（{40}–{100}%），未写入");
			RestoreChargeLimitDisplay();
			return false;
		}

		if (!EcChargeLimit.IsEcDirectWriteAllowed())
		{
			Logger.WriteLine($"EC 充电上限在本机型未验证或已按代际禁用（10/16/20/30 系），忽略 {setLimit}% 请求（⛔ 未写 EC，GCU 路不受影响）");
			RestoreChargeLimitDisplay();
			return false;
		}
		Task.Run(() =>
		{

			//   · refusedByFirmware=false ⇒ 与改前逐字一致的普通写失败（沿用 ChargeLimitFailedRestored）。
			bool refusedByFirmware;
			if (EcChargeLimit.TrySet(setLimit, out var appliedPercent, out refusedByFirmware))
			{
				if (EcChargeLimitBitPair.InUse)
				{
					Logger.WriteLine($"EC 充电阈值已确认（位对式）：档位 {appliedPercent}%（0x{EcChargeLimitBitPair.Register:X3} 已写并回读确认，只改档位位）");
				}
				else
				{
					Logger.WriteLine($"EC 充电阈值已确认：上限 {appliedPercent}%（0x{EcChargeLimit.UpperRegister:X3} 已写并回读确认，含 bit7 掩码）；复充下限 0x{EcChargeLimit.LowerRegister:X3} 按上游判据**不再写入**、交由固件推导（期望值 {EcChargeLimit.LowerValueFor(appliedPercent)}%，只读比对见紧随的观察日志）");
				}
				CommitChargeLimit(appliedPercent);

				// 真效果 = 门控还原完成后再等 7s，读 0x0742 bit2=1。异步执行，不阻塞 UI，也不改任何状态。
				// 位对式方案没有这套门控/生效位，档位回读即结论 ⇒ 不做生效判定（否则会误报"无效"）。
				if (!EcChargeLimitBitPair.InUse)
				{
					if (!MROToolkit.Hardware.EcChargeLimit.UpperOnly) { ChargeLimitEffectEvidence.Begin(appliedPercent); }
				}
			}
			else
			{
				int num = EcChargeLimit.ReadPercent();
				if (num == setLimit)
				{
					Logger.WriteLine($"EC 充电上限回读确认延迟：请求 {setLimit}%，实际阈值已是 {num}%，按成功收尾");
					CommitChargeLimit(num);
					if (!EcChargeLimitBitPair.InUse)
					{
						if (!MROToolkit.Hardware.EcChargeLimit.UpperOnly) { ChargeLimitEffectEvidence.Begin(num); }
					}
				}
				else if (refusedByFirmware)
				{

					Logger.WriteLine($"EC 充电上限未写入：按证据判定本机 EC 固件不支持充电上限（请求 {setLimit}%，⛔ 未盲写 0x1977）");
					RestoreChargeLimitDisplay();
					ToastForm.ShowFailure(Strings.ChargeLimitFirmwareUnsupported);
				}
				else
				{
					Logger.WriteLine($"EC 充电上限写入未确认：请求 {setLimit}%，保持原值");
					RestoreChargeLimitDisplay();
					ToastForm.ShowFailure(Strings.ChargeLimitFailedRestored);
				}
			}
		});
		return true;
	}

	private static void CommitChargeLimit(int limit)
	{
		AppConfig.Set("charge_limit", limit);
		chargeFull = limit >= 100;

		ChargeLimitMonitor.Arm(limit);
		SettingsForm form = Program.settingsForm;
		if (form == null || form.IsDisposed)
		{
			return;
		}
		if (form.InvokeRequired)
		{
			form.Invoke(() =>
			{
				form.VisualiseBattery(limit);
			});
		}
		else
		{
			form.VisualiseBattery(limit);
		}
	}

	// 可能把 LM 刚写好的限充顶掉。确认时机：LM 只在收到 GCU 上报的 `System/BatteryProtection`
	// （HealthProtectionStatus）时才会触发本方法，而那条上报发生在 GCU 自己写完 0x07A6 **之后**
	// ⇒ 天然是"GCU 动作之后"。挂载点见 Program.cs 的 hw.BatteryProtectionChanged（LM 启动后 GCU 首次
	// 上报必然触发一次，因为 BatteryProtection 初值是 -1；档位变更时也会触发）。

	//   · 事件入口 = Program.cs 的 hw.BatteryProtectionChanged（GCU 写完 0x07A6 之后）⇒ periodic:false；

	// 选 60s 节流（而不是更短）：固件每秒都在跑控制循环、0x0742 每秒更新，<30s 的反复重写会与固件/GCU
	// 抢 EC 总线且无实际收益；10s 心跳 + 60s 写入节流 ⇒ 外部覆写最迟 70s 内被纠正，且任何来源最多每分钟 1 次。
	private static DateTime _lastChargeLimitReestablish = DateTime.MinValue;

	internal static readonly TimeSpan ExternalReplayMinimumInterval = TimeSpan.FromSeconds(60L);

	// 但也不能每 10s 刷一行 —— 每 10 分钟留一行"保护仍在跑且 EC 未被改"的证据。
	private static DateTime _lastHeldHeartbeatLog = DateTime.MinValue;

	internal static readonly TimeSpan HeldHeartbeatLogInterval = TimeSpan.FromMinutes(10L);

	internal const string SliderConfigKey = "charge_limit_slider";

	internal static bool ReestablishArmed()
	{
		return LockEnabled() || AppConfig.Is(SliderConfigKey);
	}

	internal static int ReestablishTargetPercent()
	{
		return AppConfig.Is(SliderConfigKey) ? AppConfig.Get("charge_limit", 100) : StoredModePercent();
	}

	/// <summary>日志用：当前权威值来自哪一路（滑块 / 三档）。</summary>
	private static string ReestablishSourceName()
	{
		return AppConfig.Is(SliderConfigKey) ? $"无极限充滑块（{SliderConfigKey}=1 ⇒ charge_limit 权威）" : "三档记忆（charge_limit_mode）";
	}

	internal static void EnsureChargeLimitHeld(string reason, bool periodic = false)
	{
		try
		{

			if (!EcChargeLimit.IsEcDirectWriteAllowed())
			{
				return;
			}
			if (!ReestablishArmed())
			{
				if (!periodic)
				{
					Logger.WriteLine($"限充重确立（{reason}）：EC 限充开关与无极限充滑块都是关，跳过（不写 EC）");
				}
				return;
			}
			int limit = ReestablishTargetPercent();
			if (!EcChargeLimit.IsSupportedLimit(limit) || limit >= 100)
			{
				if (!periodic)
				{
					Logger.WriteLine($"限充重确立（{reason}）：权威档位 {limit}% 是长效/不支持（来源：{ReestablishSourceName()}），跳过（不写 EC）");
				}
				return;
			}
			DateTime now = DateTime.Now;
			int ecReadback = EcChargeLimit.ReadPercent();
			if (ecReadback == limit)
			{

				// 事件入口照旧记一行；周期入口只按 10 分钟节流留心跳证据。
				if (!periodic)
				{
					Logger.WriteLine($"限充重确立（{reason}）：EC 回读 {ecReadback}%（掩码后）与权威值一致（{ReestablishSourceName()}），无需重写");
				}
				else if (now - _lastHeldHeartbeatLog >= HeldHeartbeatLogInterval)
				{
					_lastHeldHeartbeatLog = now;
					Logger.WriteLine($"限充重确立（{reason}）：EC 0x{EcChargeLimit.UpperRegister:X3} 回读 {ecReadback}%（掩码后）与权威值一致，未写 EC（心跳，每 {HeldHeartbeatLogInterval.TotalMinutes:0} 分钟一行；来源：{ReestablishSourceName()}）");
				}
				return;
			}
			if (periodic && ecReadback <= 0)
			{
				// 周期入口只在**确实读到**一个不同的值时写；EC 不可读（-1）时不由周期兜底空写。
				if (now - _lastHeldHeartbeatLog >= HeldHeartbeatLogInterval)
				{
					_lastHeldHeartbeatLog = now;
					Logger.WriteLine($"限充重确立（{reason}）：EC 0x{EcChargeLimit.UpperRegister:X3} 不可读，周期入口不写（交给事件入口），仅记录");
				}
				return;
			}
			if (now - _lastChargeLimitReestablish < ExternalReplayMinimumInterval)
			{
				if (!periodic)
				{
					Logger.WriteLine($"限充重确立（{reason}）：距上次重写不足 {ExternalReplayMinimumInterval.TotalSeconds:0}s，跳过");
				}
				return;
			}
			_lastChargeLimitReestablish = now;
			Logger.WriteLine($"限充重确立（{reason}）：EC 回读 {(ecReadback < 0 ? "不可读" : ecReadback + "%")} ≠ 权威值 {limit}%（来源：{ReestablishSourceName()}；外部覆写证据），按权威值重写一次");
			SetBatteryChargeLimit(limit);
		}
		catch (Exception ex)
		{
			Logger.WriteLine("限充重确立失败（不影响其它功能）：" + ex.Message);
		}
	}

	/// <summary>事件入口（GCU 上报电池保护状态之后）—— 与周期入口共用 <see cref="EnsureChargeLimitHeld"/>。</summary>
	public static void ReplayChargeLimitAfterExternalWriter(string reason)
	{
		EnsureChargeLimitHeld(reason);
	}

	public static int ResolveDisplayLimitPercent()
	{

		if (EcChargeLimit.IsEcDirectWriteAllowed())
		{
			int num = EcChargeLimit.ReadPercent();
			if (EcChargeLimit.IsSupportedLimit(num))
			{
				return num;
			}
		}
		int num2 = AppConfig.Get("charge_limit");
		if (!EcChargeLimit.IsSupportedLimit(num2))
		{
			return -1;
		}
		return num2;
	}

	private static void RestoreChargeLimitDisplay()
	{
		int resolved = ResolveDisplayLimitPercent();
		bool flag = EcChargeLimit.IsSupportedLimit(resolved);
		SettingsForm form = Program.settingsForm;
		if (form != null && !form.IsDisposed)
		{
			Action action = (flag ? ((Action)(() =>
			{
				form.VisualiseBattery(resolved);
			})) : new Action(form.VisualiseBatteryUnknown));
			if (form.InvokeRequired)
			{
				form.Invoke(action);
			}
			else
			{
				action();
			}
		}
	}

	public static void BatteryReport()
	{
		string folderPath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		try
		{
			using Process process = new Process();
			process.StartInfo.WorkingDirectory = folderPath;
			process.StartInfo.UseShellExecute = false;
			process.StartInfo.CreateNoWindow = true;
			process.StartInfo.FileName = "powershell";
			process.StartInfo.Arguments = "powercfg /batteryreport; explorer battery-report.html";
			process.Start();
		}
		catch (Exception ex)
		{
			Logger.WriteLine(ex.Message);
		}
	}
}
