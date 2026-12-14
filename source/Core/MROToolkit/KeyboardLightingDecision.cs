using System;
using MROToolkit.Hardware;
using MROToolkit.Helpers;
using MROToolkit.Properties;

namespace MROToolkit;

internal static class KeyboardLightingDecision
{

	internal static bool ShouldWrite(bool hardwareConnected, bool hardwarePowerOn)
	{
		return LightingState.DecideKeyboardLighting(
			hardwareConnected,
			hardwarePowerOn,
			Program.rgb != null && Program.rgb.KbPowerOn,
			Program.rgb != null && Program.rgb.KbPowerExplicitOff,
			KeyboardCtrlPublishSwitch.Enabled).Write;
	}

	internal static bool ExplicitOffStillHonored()
	{
		if (Program.rgb == null || !Program.rgb.KbPowerExplicitOff)
		{
			return false;
		}
		return !(Program.hw != null && Program.hw.IsConnected && Program.hw.KeyboardPower);
	}

	internal static void NotifyBrightnessRestored(int restored, string reason)
	{
		try
		{
			if (restored < 1 || restored > 100 || !ShouldShow("brightness"))
			{
				return;
			}
			string text = string.Format(Strings.KeyboardBrightnessRestored, restored);
			ToastForm.ShowNotice(string.IsNullOrWhiteSpace(text) ? $"Keyboard backlight brightness was 0; raised to {restored}%" : text);
			Logger.WriteLine($"键盘灯亮度 0 已抬起并提示用户：{restored}%（{reason}）");
		}
		catch (Exception ex)
		{
			Logger.WriteLine("键盘灯亮度提示失败: " + ex.GetType().Name + " " + ex.Message);
		}
	}

	internal static void Notify(bool gcuKeyboardRouted)
	{
		try
		{
			if (Program.rgb == null)
			{
				return;
			}

			// 「标记**只在硬件也报 Off 时**才静默」—— 硬件报 On 时标记是陈旧的，照旧提示。
			if (ExplicitOffStillHonored())
			{
				return;
			}
			string kind = gcuKeyboardRouted ? "gcu" : "hid-notready";
			string message = gcuKeyboardRouted
				? (KeyboardCtrlPublishSwitch.Enabled ? "Keyboard lighting channel is not ready" : "Keyboard lighting channel is not enabled (official channel is off)")
				: "Keyboard device is not ready yet; please try again shortly";
			if (!ShouldShow(kind))
			{
				return;
			}
			// 文案与 resx 里的 Key 一一对应（中英两份 resx + Strings.cs 访问器）；
			// resx 缺失时回退到内置英文，保证"不静默"这条底线在任何资源状态下都成立。
			string localized = gcuKeyboardRouted
				? (KeyboardCtrlPublishSwitch.Enabled ? Strings.KeyboardChannelNotReady : Strings.KeyboardChannelDisabled)
				: Strings.KeyboardDeviceNotReady;
			ToastForm.ShowNotice(string.IsNullOrWhiteSpace(localized) ? message : localized);
			Logger.WriteLine("键盘灯写入被门控挡住，已提示用户: " + kind);
		}
		catch (Exception ex)
		{
			// 提示本身绝不许把 UI 路径搞崩：失败只记日志。
			Logger.WriteLine("键盘灯门控提示失败: " + ex.GetType().Name + " " + ex.Message);
		}
	}

	private static bool ShouldShow(string kind)
	{
		long now = Environment.TickCount64;
		lock (GateLock)
		{
			long last = kind == "gcu" ? _lastGcuNoticeMs : _lastNotReadyNoticeMs;
			if (last != 0L && now - last < NoticeIntervalMs)
			{
				return false;
			}
			if (kind == "gcu")
			{
				_lastGcuNoticeMs = now;
			}
			else
			{
				_lastNotReadyNoticeMs = now;
			}
			return true;
		}
	}

	private const long NoticeIntervalMs = 15000L;

	private static readonly object GateLock = new object();

	private static long _lastGcuNoticeMs;

	private static long _lastNotReadyNoticeMs;
}
