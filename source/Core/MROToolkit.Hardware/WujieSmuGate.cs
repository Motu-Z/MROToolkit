// **无界 APU 判据**（唯一判据，探测命令与 UI 共用；本文件**只读**）。
using System;
using System.Collections.Generic;
using System.Linq;
using MROToolkit.Gpu;

namespace MROToolkit.Hardware;

internal sealed record WujieSmuVerdict(
	string Model,
	string Board,
	string CpuName,
	string CpuVendorRaw,
	bool IsAmd,
	bool HasNvidia,
	bool ApuOk,
	bool IsWujie,
	bool IsIp3,
	bool SmuReady,
	string SmuReason,
	string HitField,
	string HitValue)
{

	internal bool Allowed => IsWujie && ApuOk && SmuReady;

	internal string UnmetReasons
	{
		get
		{
			List<string> list = new List<string>(3);
			if (!IsWujie)
			{
				list.Add(IsIp3 ? "IP3 板使用独立机型配置" : "无界 SMU 判据未命中");
			}
			if (!ApuOk)
			{
				list.Add(IsAmd ? "有 NVIDIA 独显（不是 APU-only）" : "CPU 厂商不是 AMD");
			}
			if (!SmuReady)
			{
				list.Add("SMU 通路不可用（" + SmuReason + "）");
			}
			return (list.Count == 0) ? "无" : string.Join("；", list);
		}
	}
}

internal static class WujieSmuGate
{

	private static readonly string[] WujieModelKeywords = new string[3] { "无界", "WUJIE", "WJ" };
	// 范围常量（UI/写入**同一判据**）：PL1/PL2 = [15, 90]W；温度墙沿用 60–105℃。
	internal const int PlMinWatts = 15;

	internal const int PlMaxWatts = 90;

	internal const int TccMinCelsius = 60;

	internal const int TccMaxCelsius = 105;

	internal static bool IsWujieApu()
	{
		WujieSmuVerdict verdict = Evaluate();
		return verdict.IsWujie && verdict.ApuOk;
	}

	internal static bool IsWujieSmuAllowed()
	{
		return IsWujieApu() && SmuAvailability.IsReady;
	}

	internal static bool IsXingyaoAmdApu()
	{
		try
		{
			if (!XingyaoPmc2.IsXingyaoPlatform())
			{
				return false;
			}
			WujieSmuVerdict verdict = Evaluate();
			// 无界机型保持原判据（避免 WJ 载荷同时命中时把无界当星耀）
			return !verdict.IsWujie && verdict.IsAmd && !verdict.HasNvidia;
		}
		catch
		{
			return false;
		}
	}

	internal static bool IsXingyaoSmuAllowed()
	{
		try
		{
			return IsXingyaoAmdApu() && SmuAvailability.IsReady;
		}
		catch
		{
			return false;
		}
	}

	internal static bool IsIp3SmuAllowed()
	{
		return IsIp3SmuCandidate(BackendRouter.CurrentIdentity, CpuVendor.IsAmd) && SmuAvailability.IsReady;
	}

	internal static bool IsIp3SmuCandidate(MachineIdentity identity, bool isAmd) =>
		identity.WujieIp3 && isAmd && identity.GpuGeneration == nameof(DgpuGenerationKind.NoDgpu);

	internal static bool IsT14Machine()
	{
		try
		{
			return T14Mold.IsMold(out string _);
		}
		catch
		{
			return false;
		}
	}

	internal static bool IsT14AmdApu()
	{
		try
		{
			if (!IsT14Machine())
			{
				return false;
			}
			WujieSmuVerdict verdict = Evaluate();
			return verdict.IsAmd && !verdict.HasNvidia;
		}
		catch
		{
			return false;
		}
	}

	internal static bool IsT14SmuAllowed()
	{
		try
		{
			return IsT14AmdApu() && SmuAvailability.IsReady;
		}
		catch
		{
			return false;
		}
	}

	internal static void LogXingyaoPredicate()
	{
		try
		{
			if (!XingyaoPmc2.IsXingyaoPlatform())
			{
				return;
			}
			WujieSmuVerdict verdict = Evaluate();
			bool xingyao = !verdict.IsWujie && verdict.IsAmd && !verdict.HasNvidia;
			bool allowed = xingyao && verdict.SmuReady;
			string message = "[smu-ui] 星耀 AMD 判据：model=" + verdict.Model
				+ " · xingyao=" + xingyao + " · amd=" + verdict.IsAmd
				+ " · noNvidia=" + (!verdict.HasNvidia) + " · smuReady=" + verdict.SmuReady
				+ " ⇒ SMU自定义=" + (allowed ? "True" : "False")
				+ (allowed ? "（仅 SMU 自定义；无界专属风扇EC/限充/键盘保持关闭）" : "");
			if (Logger.TryMarkChanged("xingyao-smu-gate", message))
			{
				Logger.WriteError(message);
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[smu-ui] 星耀 AMD 判据异常（已吞掉，按不开放处理）：" + ex.Message);
		}
	}

	internal static void LogAllowed()
	{
		try
		{
			WujieSmuVerdict verdict = Evaluate();
			if (!verdict.IsWujie || !verdict.ApuOk)
			{
				return;
			}
			PawnIO.RyzenSmuService smu = null;
			try { smu = MROToolkit.Mode.ModeControl.SharedSmu; } catch { }
			string code = (smu != null) ? smu.CpuCodeName.ToString() : "读不到";
			string version = (smu != null) ? ("0x" + smu.SmuVersion.ToString("X")) : "读不到";
			string message = "[smu-ui] 无界 APU：SMU自定义=" + (SmuAvailability.IsReady ? "True" : "False")
				+ "（model=" + verdict.Model + " · 命中字段=" + verdict.HitField + " · 值=" + verdict.HitValue
				+ " · code=" + code + " · smuVer=" + version + "）· PL上限=" + PlMaxWatts + "W";
			if (Logger.TryMarkChanged("wujie-smu-allowed", message))
			{
				Logger.WriteError(message);
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[smu-ui] 无界 APU 允许日志异常（已吞掉）：" + ex.Message);
		}
	}
	// <para> 返回命中字段/值（供日志：15X 上来时一眼看出靠哪个字段命中）。</para>
	internal static bool IsWujieMachine(string model, string family, string sku, string board, out string hitField, out string hitValue)
	{
		string[] fields = new string[4] { "Name", "Family", "SKU", "Board" };
		string[] values = new string[4]
		{
			model ?? "",
			family ?? "",
			sku ?? "",
			board ?? ""
		};
		for (int i = 0; i < values.Length; i++)
		{
			string normalized = values[i].Replace(" ", "").Replace("\u3000", "");
			if (normalized.Length == 0)
			{
				continue;
			}
			foreach (string keyword in WujieModelKeywords)
			{
				if (normalized.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
				{
					hitField = fields[i];
					hitValue = values[i];
					return true;
				}
			}
		}
		hitField = "";
		hitValue = "";
		return false;
	}

	internal static bool IsWujieModel(string model)
	{
		return IsWujieMachine(model, "", "", "", out string _, out string _);
	}

	internal static WujieSmuVerdict Evaluate()
	{
		MechrevoDeviceCapabilities caps = MechrevoDeviceCapabilities.Current;
		string model = caps.Model ?? "";
		string board = caps.BaseboardProduct ?? "";
		string family = caps.SystemFamily ?? "";
		string sku = caps.SystemSku ?? "";
		string hitField;
		string hitValue;
		bool isWujie = IsWujieMachine(model, family, sku, board, out hitField, out hitValue);
		bool isIp3 = BackendRouter.CurrentIdentity.WujieIp3;
		// T14 模具的机型名里也带 WUJIE，但它没有同方那套 EC 通道：
		// 若按无界处理会打开无界专属的风扇 EC/限充/键盘，按同方地址写到别的寄存器上。
		if (isWujie && (isIp3 || IsT14Machine()))
		{
			isWujie = false;
			hitField = "";
			hitValue = "";
		}
		string cpuName = "";
		string cpuVendorRaw = "";
		bool isAmd = false;
		bool hasNvidia = false;
		try
		{
			cpuName = PawnIO.CpuInfo.Name ?? "";
		}
		catch
		{
		}
		try
		{
			cpuVendorRaw = CpuVendor.RawIdentifier;
			isAmd = CpuVendor.IsAmd;
		}
		catch
		{
		}
		try
		{
			IReadOnlyList<GpuAdapter> adapters = GpuAdapterReader.ReadFromRegistry(out bool _);
			hasNvidia = adapters.Any((GpuAdapter adapter) => adapter.IsNvidia);
		}
		catch
		{

			hasNvidia = true;
		}
		bool apuOk = isAmd && !hasNvidia;
		bool smuReady = false;
		string smuReason = "";
		try
		{
			smuReady = SmuAvailability.IsReady;
			smuReason = SmuAvailability.Reason;
		}
		catch (Exception ex)
		{
			smuReason = "探测异常：" + ex.GetType().Name;
		}
		return new WujieSmuVerdict(model, board, cpuName, cpuVendorRaw, isAmd, hasNvidia, apuOk,
			isWujie, isIp3, smuReady, smuReason, hitField, hitValue);
	}

	internal static void LogPredicate()
	{
		try
		{
			WujieSmuVerdict verdict = Evaluate();
			string message = "[smu-ui] 无界 APU 判据：model=" + verdict.Model
				+ " · amd=" + verdict.IsAmd
				+ " · apu=" + verdict.ApuOk
				+ " · smuReady=" + verdict.SmuReady
				+ " ⇒ SMU自定义=" + (verdict.Allowed ? "True" : "False")
				+ "（命中字段=" + (string.IsNullOrEmpty(verdict.HitField) ? "无" : verdict.HitField) + " · 值=" + (string.IsNullOrEmpty(verdict.HitValue) ? "-" : verdict.HitValue) + "）";
			if (!verdict.Allowed)
			{
				message += "（不满足：" + verdict.UnmetReasons + "）";
			}
			if (Logger.TryMarkChanged("wujie-smu-gate", message))
			{
				Logger.WriteError(message);
			}
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[smu-ui] 无界 APU 判据异常（已吞掉，按不开放处理）：" + ex.Message);
		}
	}
}
