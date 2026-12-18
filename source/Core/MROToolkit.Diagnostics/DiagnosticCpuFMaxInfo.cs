using System;
using System.Diagnostics;
using System.Text;
using MROToolkit.Hardware;
using MROToolkit.Mode;
using PawnIO;

namespace MROToolkit.Diagnostics;

/// <summary>CPU FMax 只读诊断：记录控制模式、SMU 通路与当前 FMax 回读。</summary>
internal static class DiagnosticCpuFMaxInfo
{
	internal const string SectionTitle = "[CPU FMax 只读诊断]";

	internal static string Build()
	{
		StringBuilder sb = new StringBuilder();
		sb.AppendLine(SectionTitle);
		sb.AppendLine("  采集时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
		AppendRuntimeContext(sb);
		AppendSmuRead(sb);
		sb.AppendLine();
		return sb.ToString();
	}

	private static void AppendRuntimeContext(StringBuilder sb)
	{
		try
		{
			bool ecMode = GcuEcMode.IsEcMode;
			MechrevoHw hw = Program.hw;
			bool gcuConnected = hw?.IsGcuConnected == true;
			string mode = ecMode ? "EC 本地控制" : (gcuConnected ? "GCU" : "未确定");

			sb.AppendLine("  ── 当前运行状态 ──");
			sb.AppendLine("    控制模式: " + mode + "（GcuEcMode.IsEcMode=" + (ecMode ? "是" : "否") + "）");
			sb.AppendLine("    路由后端: " + (BackendRouter.LastDecision?.Backend.ToString() ?? "未确定")
				+ " · GCU 已连接=" + (gcuConnected ? "是" : "否"));
			if (hw != null)
			{
				sb.AppendLine("    当前功耗与温度: PL1=" + FormatWatts(hw.Pl1)
					+ " · PL2=" + FormatWatts(hw.Pl2)
					+ " · PL4=" + FormatWatts(hw.Pl4)
					+ " · TCC=" + (hw.TccTarget > 0 ? hw.TccTarget + "℃" : "读取不到"));
			}

			HardwareControl.LocalSensorSnapshot snapshot = HardwareControl.CurrentLocalSnapshot();
			sb.AppendLine("    最近一次 CPU 频率: " + (snapshot.CpuFrequency > 0
				? snapshot.CpuFrequency + " MHz（当前采样，不代表满载峰值）"
				: "读取不到"));
			sb.AppendLine("    FMax 本地记录: 基线=" + FormatOptionalMHz(RuntimeCpuTuning.FMaxBaselineValue)
				+ " · 已保存=" + FormatOptionalMHz(RuntimeCpuTuning.LoadSavedFMax())
				+ " · 本进程已写入=" + (RuntimeCpuTuning.Instance.FMaxAppliedThisSession ? "是" : "否")
				+ " · 待恢复=" + (RuntimeCpuTuning.Instance.FMaxRestorePending ? "是" : "否"));
		}
		catch (Exception ex)
		{
			sb.AppendLine("  ⚠️ 运行状态读取失败: " + ex.GetType().Name + " " + ex.Message);
		}
	}

	private static void AppendSmuRead(StringBuilder sb)
	{
		sb.AppendLine("  ── SMU / FMax 回读 ──");
		try
		{
			if (!CpuVendor.IsAmd)
			{
				sb.AppendLine("    非 AMD CPU，FMax 不适用；未读取 SMU。");
				return;
			}

			bool ready = SmuAvailability.IsReady;
			sb.AppendLine("    SMU 可用=" + (ready ? "是" : "否") + " · " + SmuAvailability.Reason);
			if (!ready)
			{
				sb.AppendLine("    SMU 不可用，未发送 FMax 读取命令。");
				return;
			}

			RyzenSmuService smu = ModeControl.SharedSmu;
			if (smu == null || !smu.IsInitialized)
			{
				sb.AppendLine("    RyzenSMU 会话未初始化，未发送 FMax 读取命令。");
				return;
			}

			sb.AppendLine("    CPU 代号=" + smu.CpuCodeName
				+ " · 家族=" + smu.Family
				+ " · SMU 版本=0x" + smu.SmuVersion.ToString("X"));

			FMaxSpec? spec = RyzenSmuService.ResolveFMax(smu.CpuCodeName);
			if (!spec.HasValue)
			{
				sb.AppendLine("    当前代号没有 FMax 邮箱命令；未发送读取命令。");
				return;
			}

			FMaxSpec value = spec.Value;
			sb.AppendLine("    FMax 配方: Get=0x" + value.GetCommand.ToString("X2")
				+ " · Set=0x" + value.SetCommand.ToString("X2")
				+ " · Mailbox=0x" + value.MailboxCommand.ToString("X")
				+ " · Response=0x" + value.MailboxResponse.ToString("X")
				+ " · Argument=0x" + value.MailboxArgument.ToString("X")
				+ " · ReadArg=0x" + value.ReadArgument.ToString("X")
				+ " · 能力=" + value.Capability);

			if (value.GetCommand == 0)
			{
				sb.AppendLine("    当前能力没有 FMax 回读命令；未发送读取命令。");
				return;
			}

			Stopwatch stopwatch = Stopwatch.StartNew();
			SmuStatus status = smu.GetBoostLimitFrequency(out uint[] response);
			stopwatch.Stop();

			uint raw = response.Length > 0 ? response[0] : 0u;
			uint low20 = raw & 0xFFFFFu;
			uint upper = raw & ~0xFFFFFu;
			sb.AppendLine("    读取结果: status=" + status
				+ " (0x" + ((uint)status).ToString("X2") + ")"
				+ " · 耗时=" + stopwatch.ElapsedMilliseconds + "ms");
			sb.AppendLine("    response[0..5]=" + FormatResponse(response));
			sb.AppendLine("    response[0]=0x" + raw.ToString("X8")
				+ " · 低20位=" + low20
				+ " (" + low20 + " MHz)"
				+ " · 高12位=0x" + upper.ToString("X"));
			sb.AppendLine("    当前解码: 低 20 位直接作为 MHz 显示。");
		}
		catch (Exception ex)
		{
			sb.AppendLine("    ⚠️ FMax 只读探测失败: " + ex.GetType().Name + " " + ex.Message);
		}
	}

	private static string FormatResponse(uint[] response)
	{
		if (response == null || response.Length == 0)
		{
			return "（空）";
		}

		StringBuilder sb = new StringBuilder(response.Length * 11);
		for (int i = 0; i < response.Length; i++)
		{
			if (i > 0)
			{
				sb.Append(' ');
			}
			sb.Append('[').Append(i).Append("]=0x").Append(response[i].ToString("X8"));
		}
		return sb.ToString();
	}

	private static string FormatWatts(int value)
	{
		return value > 0 ? value + " W" : "读取不到";
	}

	private static string FormatOptionalMHz(int? value)
	{
		return value.HasValue ? value.Value + " MHz" : "无";
	}
}
