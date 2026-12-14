// 取代第 1 步那个空骨架。
//
// 目标机型：**机械革命 蛟龙16Pro（2022 / 2023 / 2024 年款）** 与其它宝龙达（Baolongda）模具机型。
// 它**不走同方的 GCU 服务**（GCU = MQTT 127.0.0.1:13688，那是同方/AiStone 那套）。
//

//

//

using System;

namespace MROToolkit.Hardware;

internal sealed class BaolongdaBackend : IDisposable
{

	internal const string EnableEnvVar = "LMECHREVO_BAOLONGDA_BACKEND";

	private readonly BaolongdaWmi _wmi;
	private bool _disposed;

	internal static bool IsImplemented => true;

	internal BaolongdaWmi Wmi => _wmi;

	private BaolongdaBackend(BaolongdaWmi wmi)
	{
		_wmi = wmi;
	}

	internal static BaolongdaBackend TryCreate()
	{
		BaolongdaWmi wmi = null;
		try
		{
			wmi = BaolongdaWmi.TryCreate();
			if (wmi == null)
			{
				// （机型识别排障）： 非宝龙达机型每次启动都会走到这里 ⇒ 平时静默；
				try
				{
					if (IsBaolongdaModelWhitelisted(out string boardNoteWhenNull))
					{
						Logger.WriteError("宝龙达后端：⚠️ 板号命中白名单但**未探到 MICommonInterface** ⇒ 本会话退回 GCU/legacy"
							+ "（" + boardNoteWhenNull + "）· 请检查 ACPI\\PNP0C14\\MIFS_0 与 root\\WMI:MICommonInterface 是否可用");
					}
				}
				catch
				{
				}
				return null;
			}

			string guidNote;
			if (string.Equals(wmi.ClassGuid, LegacyMifsWmi.InterfaceGuid, StringComparison.OrdinalIgnoreCase))
			{
				guidNote = "⭐ 与老同方那份**相同** ⇒ 说明 LegacyMifsWmi 在本机**本来也能探到**";
			}
			else if (wmi.ClassGuid.Length == 0)
			{
				guidNote = "⚠️ 该类**没有 GUID 限定符** ⇒ ⭐ 这正是 LegacyMifsWmi（硬校验 GUID）**探不到**的原因";
			}
			else
			{
				guidNote = "⚠️ 与老同方那份**不同** ⇒ ⭐ 这正是 LegacyMifsWmi（硬校验 GUID）**探不到**的原因";
			}
			// （30 系事故）： 按板号决定"厂商温度通道"是否可用 ——
			try
			{
				IsBaolongdaModelWhitelisted(out string boardForTemp);
				BaolongdaWmi.VendorTemperatureUnsupported = string.Equals((boardForTemp ?? string.Empty).Trim(), "MRID6", StringComparison.OrdinalIgnoreCase);
				Logger.WriteLine($"宝龙达后端：板号={(boardForTemp ?? "(空)")} · 厂商温度通道={(BaolongdaWmi.VendorTemperatureUnsupported ? "关（30 系 func22 恒 0）" : "开")}");
			}
			catch
			{
			}
			Logger.WriteLine($"宝龙达后端：⭐ 探测到接口 —— 实例=\"{wmi.InstancePath}\" · 类GUID={(wmi.ClassGuid.Length == 0 ? "(无)" : wmi.ClassGuid)} "
				+ $"· 风扇={wmi.FanCount} 个 · 模式={wmi.ModeCount} 档 ⇒ {guidNote}");

			//

			bool boardAccepted = IsBaolongdaModelWhitelisted(out string whitelistNote);
			if (!boardAccepted && T14Mold.IsMold(out string t14Note))
			{
				boardAccepted = true;
				whitelistNote = "T14 系列（" + t14Note + "）";
			}
			if (!boardAccepted)
			{
				Logger.WriteLine("宝龙达后端：⚠️ 探到 MICommonInterface，⭐ 但**机型不在白名单** ⇒ "
					+ "⭐ **不认作宝龙达** ✅（⭐ 宁可漏认、⭐ 也绝不误伤同方 ✅）—— " + whitelistNote);
				try
				{
					wmi.Dispose();
				}
				catch
				{
				}
				return null;
			}
			Logger.WriteLine("宝龙达后端：⭐ 机型白名单**通过** ✅ —— " + whitelistNote);
			if (IsDisabledByEnvVar())
			{
				Logger.WriteLine($"宝龙达后端：⭐ 已被环境变量 {EnableEnvVar}=0 显式禁用 ⇒ 跳过（⭐ 排障用）");
				wmi.Dispose();
				return null;
			}
			Logger.WriteLine("宝龙达后端：⭐ 协议已真机验证（2026-10-16）⇒ ⭐ 接管本会话（性能档；其余功能等接线）");
			return new BaolongdaBackend(wmi);
		}
		catch (Exception ex)
		{
			Logger.WriteLine("宝龙达后端探测失败（已忽略）：" + ex.Message);
			wmi?.Dispose();
			return null;
		}
	}

	internal static bool IsBaolongdaModelWhitelisted(out string note)
	{

		BoardWhitelist.BoardProductEvidence evidence = BoardWhitelist.GetBoardProductEvidence();
		bool match = BoardWhitelist.Matches(evidence.Product);
		BoardWhitelist.LogEvidence(evidence, match);
		if (evidence.Product.Length == 0)
		{
			note = "⚠️ 板号四来源都读不到 ⇒ ⭐ **按「不是宝龙达」处理** ✅（⭐ 安全方向 ✅）";
			return false;
		}
		if (match)
		{
			note = "板号「" + evidence.Product + "」⭐ 命中宝龙达白名单 ✅（来源=" + evidence.Source + "）";
			return true;
		}
		note = "板号「" + evidence.Product + "」（来源=" + evidence.Source + "）⛔ **不在宝龙达白名单**"
			+ "（已知宝龙达为 `MRID6` 精确 / `MRID6-` 前缀 ✅）⇒ 按用户澄清「其他蛟龙都是同方模具」判定为**同方** ⇒ 走老接口/GCU ✅";
		return false;
	}
	/// <summary>排障开关：环境变量显式设为 0 时跳过宝龙达后端。</summary>
	internal static bool IsDisabledByEnv => IsDisabledByEnvVar();

	private static bool IsDisabledByEnvVar()
	{
		try
		{
			return string.Equals(Environment.GetEnvironmentVariable(EnableEnvVar)?.Trim(), "0", StringComparison.Ordinal);
		}
		catch
		{
			return false;
		}
	}

	internal MechrevoDeviceCapabilities BuildCapabilities()
	{

		bool keyboardAvailable = false;
		if (_wmi != null)
		{
			try
			{
				keyboardAvailable = _wmi.TryReadByte(BaolongdaWmi.Function.RgbKeyboardStatus, out byte _);
			}
			catch (Exception ex)
			{
				Logger.WriteLine("宝龙达：键盘灯自检异常（按不支持处理）：" + ex.Message);
			}
		}
		Logger.WriteLine($"宝龙达：键盘灯运行时自检 ⇒ {(keyboardAvailable ? "✅ 功能号 10 可读 ⇒ 开放 Keyboard 能力位" : "⚠️ 功能号 10 读不到 ⇒ Keyboard 能力位保持 false（UI 不显示，避免点了没反应）")}");

		bool powerWallAvailable = false;
		if (_wmi != null)
		{
			try
			{
				powerWallAvailable = _wmi.TryReadCpuCustomEnabled(out bool _);
			}
			catch (Exception ex2)
			{
				Logger.WriteLine("宝龙达：功耗墙自检异常（按不支持处理）：" + ex2.Message);
			}
		}
		Logger.WriteLine($"宝龙达：功耗墙运行时自检 ⇒ {(powerWallAvailable ? "✅ 功能号 23 可读 ⇒ 开放 CpuPerformanceTuning" : "⚠️ 功能号 23 读不到 ⇒ 保持 false（UI 不显示）")}");

		bool gpuModeAvailable = false;
		try
		{
			gpuModeAvailable = _wmi != null && _wmi.TryReadGpuMode(out int _);
		}
		catch (Exception exGpu)
		{
			Logger.WriteLine("宝龙达：显卡模式自检异常（按不支持处理）：" + exGpu.Message);
		}
		Logger.WriteLine($"宝龙达：显卡模式运行时自检 ⇒ {(gpuModeAvailable ? "✅ 功能号 9 可读（⭐ 混合/独显直连 ✅）" : "⚠️ 功能号 9 读不到")}"
			+ " ⇒ ⚠️ 能力位**本轮暂不开**（⭐ 待 UI 两按钮分派接好 ✅）");
		return new MechrevoDeviceCapabilities
		{
			ProjectId = "Baolongda",
			IsMechrevo = true,
			ProfileAvailable = true,
			TurboMode = true,

			LogoLight = true,

			Keyboard = keyboardAvailable,

			CpuPerformanceTuning = powerWallAvailable,

			DgpuDirect = gpuModeAvailable,
			AmdPlatform = PawnIO.CpuInfo.IsAMD
		};
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		_wmi?.Dispose();
	}
}
