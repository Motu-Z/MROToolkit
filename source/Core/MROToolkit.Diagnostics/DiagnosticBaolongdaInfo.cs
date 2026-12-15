//

//

//

//

//

//

using System;
using System.IO;
using System.Management;
using System.Text;
using MROToolkit.Hardware;

namespace MROToolkit.Diagnostics;

internal static class DiagnosticBaolongdaInfo
{

	internal static string Build()
	{
		StringBuilder sb = new StringBuilder();
		sb.AppendLine();
		sb.AppendLine("════════════════════════════════════════════════════════");
		sb.AppendLine("⭐ 宝龙达（蛟龙16Pro 等）诊断段（⭐ 临时 · ⭐ 全程只读 ⛔ 不下发任何命令）");
		sb.AppendLine("════════════════════════════════════════════════════════");
		try
		{
			AppendWhitelist(sb);
			AppendWmiClassProbe(sb);
			AppendDriverProbe(sb);
			AppendEcVersionProbe(sb);
			AppendEcPortIoProbe(sb);
			AppendEcStandardSpaceProbe(sb);
			AppendEcLpcIoProbe(sb);
			AppendFunctionProbe(sb);
			AppendHidNote(sb);
			AppendFanEcState(sb);
		}
		catch (Exception ex)
		{
			sb.AppendLine("⚠️ 宝龙达诊断段异常（已吞掉，不影响诊断包其余部分）：" + ex.Message);
		}
		return sb.ToString();
	}

	private static void AppendWhitelist(StringBuilder sb)
	{
		sb.AppendLine();
		sb.AppendLine("── ① 机型白名单（⭐ 判宝龙达**只看板号** ⛔ 不看是不是蛟龙、⛔ 不看 30/40 系）──");

		BoardWhitelist.BoardProductEvidence evidence = BoardWhitelist.GetBoardProductEvidence();
		string board = evidence.Product;
		bool hit = BoardWhitelist.Matches(board);
		BoardWhitelist.LogEvidence(evidence, hit);
		sb.AppendLine("板号取证：reg.BaseBoardProduct=" + Shown(evidence.RegBaseBoard)
			+ " · wmi.BaseBoard.Product=" + Shown(evidence.WmiBaseBoard)
			+ " · SystemProductName=" + Shown(evidence.RegSystemProduct)
			+ " · Model=" + Shown(evidence.WmiModel));
		sb.AppendLine("最终采用板号 = " + (board.Length == 0 ? "（读不到）" : board) + " · 命中来源 = " + (evidence.Source.Length == 0 ? "(无)" : evidence.Source));
		string note = hit
			? "板号「" + board + "」⭐ 命中宝龙达 MRID6 白名单 ✅（来源=" + evidence.Source + "）"
			: "板号「" + board + "」（来源=" + evidence.Source + "）未命中宝龙达 MRID6 白名单";
		sb.AppendLine("白名单判定 = " + (hit ? "✅ 命中 ⇒ 本机可认作宝龙达 MRID6 系列" : "未命中"));
		sb.AppendLine("判定说明 = " + note);
		sb.AppendLine("⭐ 判据依据：⭐ 宝龙达板号为 `MRID6`（⭐ 裸板号 · 2026-10-17 真机：蛟龙16 · 6800H＋3070Ti）、"
			+ "`MRID6-23`（⭐ 40 系 · 蛟龙16Pro · 真机证实）、`MRID6-*`（⭐ 后续变体）；"
			+ "⛔ 同方机型实测板号为 GM5HG0A / GM6IX8B / KUANGSHI-* / YAOSHI-* / Standard ⇒ ⭐ 均**不命中** ✅");
		sb.AppendLine("⚠️ 历史踩坑（⭐ 2026-10-17）：⭐ 旧判据只认「精确 `MRID6-23`」＋「前缀 `MRID6-`」"
			+ "⇒ ⭐ **裸 `MRID6` 两条都不命中** ❌ ⇒ ⭐ 整台机退回 legacy 后端 ⇒ ⭐ 一堆功能「点了没反应」⚠️"
			+ "（⭐ 现已修复：⭐ 裸 `MRID6` 精确命中 ✅）");
		sb.AppendLine("⚠️ 仍待逐台证实的：⭐ `MRID6-*` 里**除 `MRID6` / `MRID6-23` 之外**的变体"
			+ "（⭐ 这两个已真机证实 ✅）⇒ ⭐ 若某个变体其实是同方模具，⭐ 届时把它加进排除表 ✅");
	}

	private static string Shown(string value)
	{
		return value.Length == 0 ? "（空）" : value;
	}

	private static string ReadBaseBoardProduct()
	{
		try
		{
			using Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.LocalMachine
				.OpenSubKey("HARDWARE\\DESCRIPTION\\System\\BIOS", writable: false);
			return (key?.GetValue("BaseBoardProduct") as string ?? string.Empty).Trim();
		}
		catch
		{
			return string.Empty;
		}
	}

	private static void AppendWmiClassProbe(StringBuilder sb)
	{
		sb.AppendLine();
		sb.AppendLine("── ①b `root\\WMI:MICommonInterface`（⭐ 宝龙达识别链的**第一步** ⚠️）──");
		sb.AppendLine("⭐ 用途：⭐ 这个类**在不在**，直接决定我们能否认出宝龙达 ✅");
		sb.AppendLine("⚠️ 已知成因：⭐ 群里反馈 **卸载官方控制台（JiaoLong Control）后可能消失** ⚠️"
			+ "（⭐ 新增本段就是为了证实/证伪它 ✅）");
		try
		{
			using ManagementClass mc = new ManagementClass("root\\WMI:MICommonInterface");
			try
			{
				mc.Get();
			}
			catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.NotFound || ex.ErrorCode == ManagementStatus.InvalidClass)
			{
				sb.AppendLine("类存在性 = ⛔ **不存在** ❌ ⇒ ⭐ ⭐ **这就是认不出宝龙达的原因** ✅");
				sb.AppendLine("   ⇒ ⭐ 运行时也会有一条【默认级别可见】的日志（⭐ 仅板号为 `MRID6-*` 候选时打 ✅）");

				AppendSideEvidence(sb);
				return;
			}
			sb.AppendLine("类存在性 = ✅ 存在 ⇒ ⭐ 第一步通过 ✅");
			try
			{
				object guid = mc.Qualifiers["Guid"]?.Value;
				sb.AppendLine("类 GUID = " + (guid?.ToString() ?? "（⚠️ 无 GUID 限定符）"));
			}
			catch
			{
				sb.AppendLine("类 GUID = （读取失败）");
			}
			try
			{
				int count = 0;
				using ManagementObjectCollection instances = mc.GetInstances();
				foreach (ManagementBaseObject inst in instances)
				{
					string relative = (inst as ManagementObject)?.Path?.RelativePath;
					sb.AppendLine("  实例[" + count + "] = " + (string.IsNullOrEmpty(relative) ? "（无路径）" : relative));
					count++;
				}
				sb.AppendLine("实例个数 = " + count
					+ (count == 0 ? " ⚠️ ⇒ 类在但**没有任何实例**（⭐ 识别同样会失败 ⚠️）" : " ✅"));
			}
			catch (Exception ex)
			{
				sb.AppendLine("实例枚举失败 = " + ex.Message);
			}
		}
		catch (Exception ex)
		{
			sb.AppendLine("类探测异常 = " + ex.Message);
		}

		AppendSideEvidence(sb);
	}

	private static void AppendSideEvidence(StringBuilder sb)
	{

		try
		{
			string[] paths = new string[3]
			{
				"C:\\Program Files\\JiaoLongControl",
				"C:\\Program Files\\JiaoLongControl\\JiaoLongDriver64.sys",
				"C:\\Windows\\System32\\drivers\\WmiAcpi.sys"
			};
			for (int k = 0; k < paths.Length; k++)
			{
				string what = (k == 0)
					? "官方控制台目录"
					: ((k == 1) ? "官方控制台驱动" : "WmiAcpi.sys（⭐ ACPI MOF ⇒ WMI 类 的提供者 ✅）");
				bool exists = (k == 0) ? Directory.Exists(paths[k]) : File.Exists(paths[k]);
				sb.AppendLine("旁证·" + what + " = " + (exists ? "✅ 在" : "⛔ 不在"));
			}
		}
		catch (Exception ex)
		{
			sb.AppendLine("旁证探测异常 = " + ex.Message);
		}

		try
		{
			int deviceCount = 0;
			using ManagementObjectSearcher searcher = new ManagementObjectSearcher(
				"root\\CIMV2", "SELECT DeviceID,Status FROM Win32_PnPEntity WHERE DeviceID LIKE 'ACPI\\\\PNP0C14%'");
			using ManagementObjectCollection rows = searcher.Get();
			foreach (ManagementBaseObject row in rows)
			{
				sb.AppendLine("旁证·PNP0C14 设备[" + deviceCount + "] = " + row["DeviceID"]
					+ " · 状态=" + row["Status"]);
				deviceCount++;
			}
			sb.AppendLine("旁证·PNP0C14 设备个数 = " + deviceCount
				+ (deviceCount == 0
					? " ⚠️ ⇒ 连 ACPI-WMI 映射设备都没有（⭐ 少见 ⚠️）"
					: " ✅（⭐ 注意：⭐ 有设备**不代表**有 `MICommonInterface` 类 ⚠️ —— ⭐ 类由**该机 BIOS 的 ACPI MOF** 定义 ✅）"));
		}
		catch (Exception ex)
		{
			sb.AppendLine("旁证·PNP0C14 设备查询失败 = " + ex.Message);
		}
	}

	private static void AppendDriverProbe(StringBuilder sb)
	{
		sb.AppendLine();
		sb.AppendLine("── ② `\\.\\ACPIDriver`（⭐ UWACPIDriver）只读探测 ──");
		sb.AppendLine("⭐ 用途：⭐ 限充（EC 通道）与机型码读取都靠它 ✅");

		string[] candidates =
		{
			"\\\\?\\GLOBALROOT\\Device\\ACPIDriver",
			"C:\\Windows\\System32\\drivers\\UWACPIDriver.sys",
			Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MROToolkit", "UWACPIDriver", "UWACPIDriver.sys"),
			"C:\\Program Files\\L-Mechrevo\\UWACPIDriver\\UWACPIDriver.sys"
		};
		foreach (string path in candidates)
		{
			bool exists = false;
			try
			{
				exists = File.Exists(path);
			}
			catch
			{
			}
			sb.AppendLine("  " + (exists ? "✅ 在" : "⚠️ 不在") + " ： " + path);
		}
		sb.AppendLine("⭐ 说明：⭐ 设备对象那条路径用 `File.Exists` 查不到是**正常**的 ✅"
			+ "（⭐ 它要走 `CreateFile` 打开 ✅）⇒ ⭐ 限充到底可不可用，"
			+ "⭐ 以设置页「限充」那一项**能不能点**、⭐ 以及运行日志里 `EcChargeLimit` 的探测行为为准 ✅");
	}

	//   而那个项目的原理文档指出 XRAM 地址会随固件重构变化

	//   **H2RAM 0x700–0x7FF**（见 `EcChargeLimit.ProbeRegisters` 的 channelNote）

	//   · 对照读（H2RAM 已知可读的 0x07C3）也失败 ⇒ 设备/IOCTL 这条链本身不通（与地址无关）

	private static void AppendEcVersionProbe(StringBuilder sb)
	{
		sb.AppendLine();
		sb.AppendLine("── ②b EC 版本（XRAM 0x8410~0x8413）只读试读 ──");
		sb.AppendLine("⭐ 用途：限充可行性调研确认「蛟龙上能做限充」，但**只核对过 EC 00.28.00.00 这一个版本** ⚠️");
		sb.AppendLine("   ⇒ 那个项目的原理文档指出 XRAM 地址会随固件重构变化 ⇒ 做限充前必须先核对版本 ✅");
		sb.AppendLine("⚠️ 地址空间说明：0x8410 属 **XRAM**，而我们的 `\\.\\ACPIDriver` 通道按文档只覆盖 **H2RAM 0x700–0x7FF** ⚠️");
		sb.AppendLine("   ⇒ 本节**实测该地址到底读不读得到**（⛔ 只读 · ⛔ 不写任何寄存器）✅");
		sb.AppendLine();
		try
		{

			bool controlOk = EcChargeLimit.TryReadByteAt(EcChargeLimit.GateRegister, out int controlValue);
			sb.AppendLine("对照读（H2RAM 已知可读 · 0x" + EcChargeLimit.GateRegister.ToString("X3") + "）= "
				+ (controlOk ? ("✅ 可读，值 = " + ChargeLimitEcProbe.FormatRaw(controlValue)) : "⛔ 读不到"));
			sb.AppendLine("   （⭐ 对照读的作用：把「通道不通」与「地址不可达」分开 —— ⛔ 否则两种失败长得一样 ⚠️）");

			// ② 逐个试读 XRAM 0x8410~0x8413
			int[] bytes = new int[4];
			int okCount = 0;
			for (int i = 0; i < bytes.Length; i++)
			{
				int address = EcChargeLimit.XramEcVersionRegister + i;
				bool ok = EcChargeLimit.TryReadByteAt(address, out int v);
				bytes[i] = (ok ? v : (-1));
				if (ok)
				{
					okCount++;
				}
				sb.AppendLine("试读 XRAM 0x" + address.ToString("X4") + " = "
					+ (ok ? ("✅ 可读，原始字节 = " + ChargeLimitEcProbe.FormatRaw(v)) : "⛔ 读不到"));
			}
			sb.AppendLine();

			//   而 0x8410~0x8413 **四个字节全部返回 0xFF** —— 与既有的 0x0770 / 0x087F 的 0xFF 是**同一个签名**
			//   （`EcChargeLimit` 里那段注释早就写过：0xFF 更可能是「该地址未映射时的填充值」）。

			int ffCount = 0;
			for (int i = 0; i < bytes.Length; i++)
			{
				if (bytes[i] == 255)
				{
					ffCount++;
				}
			}
			bool allFf = (okCount == bytes.Length && ffCount == bytes.Length);
			if (okCount == bytes.Length && !allFf)
			{
				StringBuilder ver = new StringBuilder();
				for (int i = 0; i < bytes.Length; i++)
				{
					if (i > 0)
					{
						ver.Append('.');
					}
					ver.Append(bytes[i].ToString("X2"));
				}
				sb.AppendLine("结论 = ✅ **EC 版本可读** ⇒ EC 版本 = " + ver);
				if (ffCount > 0)
				{
					sb.AppendLine("   ⚠️ **但其中有 " + ffCount + " 个字节是 0xFF** ⇒ 疑似填充值混入，请以**原始字节**为准、⛔ 别直接当版本号用 ⚠️");
				}
				sb.AppendLine("   ⚠️ 解析判据：按 4 字节【十六进制】逐字节拼（如 00.28.00.00）—— ⛔ 不做 BCD/十进制猜测 ✅");
			}
			else if (allFf)
			{
				sb.AppendLine("结论 = ⚠️ **读到了、但四个字节全是 0xFF ⇒ 疑似「未映射填充值」，⛔ 不能当成 EC 版本** ⚠️");
				sb.AppendLine("   ⇒ ⭐ 关键结论：**IOCTL 返回成功并不代表地址可达** —— 本通道对窗口外的地址");
				sb.AppendLine("      不报错、而是回 0xFF ✅（与既有 0x0770 / 0x087F 的 0xFF 是同一个签名 ⚠️）");
				sb.AppendLine("   ⇒ ⚠️ 两种可能、**本通道分不开**：");
				sb.AppendLine("      ① 该地址在本机**未映射**（⚠️ 本机是同方翼龙15Pro，EC 未必是蛟龙的 IT5570）；");
				sb.AppendLine("      ② 该地址真实值就是 0xFF（⚠️ 四个字节全 FF 不像版本号）。");
				sb.AppendLine("   ⇒ ⭐ 因此本通道**无法回答「EC 版本是多少」**；要拿到真值需要：");
				sb.AppendLine("      ① ⭐ 在**蛟龙（宝龙达）真机**上跑本节（那才是该地址的目标机型 ✅）；");
				sb.AppendLine("      ② ⭐ 或改用**端口 I/O** 通道（0x62/0x66 · 需 PawnIO 自建模块）⚠️");
				sb.AppendLine("         ⛔ 不要为此引入 WinRing0 / inpoutx64（合规不允许）· 宝龙达用内嵌厂商驱动 ⚠️");
			}
			else if (okCount > 0)
			{
				sb.AppendLine("结论 = ⚠️ **部分可读（" + okCount + "/4 字节）** ⇒ 版本号无法可靠解析，请以上面的原始字节为准 ⚠️");
			}
			else if (controlOk)
			{
				sb.AppendLine("结论 = ⛔ **地址不可达** —— 对照读成功而 0x8410 全失败 ⚠️");
				sb.AppendLine("   ⇒ ⭐ 说明现有 `\\.\\ACPIDriver`（H2RAM 0x700–0x7FF）通道**到不了 XRAM 0x8410** ✅");
				sb.AppendLine("   ⇒ ⭐ 要读它需要【另一条通路】：EC 端口 I/O（0x62/0x66 · 需 PawnIO 自建模块）");
				sb.AppendLine("      ⛔ 不是我们现在这条 —— 也 ⛔ 不要为此引入 WinRing0/inpoutx64（合规不允许）⚠️");
			}
			else
			{
				sb.AppendLine("结论 = ⛔ **通道不可用** —— `\\.\\ACPIDriver` 打不开、或 IOCTL 读全线失败 ⚠️");
				sb.AppendLine("   ⇒ ⭐ 这与地址无关：先解决驱动（`UWACPIDriver.sys` 未装/未加载，或权限不足）✅");
				sb.AppendLine("   ⇒ ⚠️ 蛟龙（宝龙达）真机**预期就是这一条**（`CreateFile` 返回 `Win32 error 2`）✅");
			}
		}
		catch (Exception ex)
		{
			sb.AppendLine("EC 版本试读异常 = " + ex.Message);
		}

		sb.AppendLine();
		sb.AppendLine("── ②c `AcpiTest_MULong`（⭐ 架构表里「Legacy Tongfang Mulong」那条免驱 WMI）──");
		sb.AppendLine("⭐ 待答问题：⭐ 它能不能用来读写 EC 寄存器（⭐ 若能 ⇒ ⭐ 是一条比端口 I/O 干净的第三条路 ✅）");
		try
		{
			int instances = 0;
			using (ManagementObjectSearcher searcher = new ManagementObjectSearcher("root\\WMI", "SELECT * FROM AcpiTest_MULong"))
			{
				using ManagementObjectCollection rows = searcher.Get();
				foreach (ManagementBaseObject row in rows)
				{
					instances++;
				}
			}
			sb.AppendLine("实例数 = " + instances);
        try
        {
            // 只读元数据：打印方法名与入参/出参类型，用来判断 GetSetULong 是否承载“单个打包值”的信箱命令字。
            using (ManagementClass wmiClass = new ManagementClass("root\\WMI", "AcpiTest_MULong", null))
            {
                sb.AppendLine("方法签名（只读元数据 · 未调用任何方法）：");
                foreach (MethodData method in wmiClass.Methods)
                {
                    var inText = new System.Text.StringBuilder();
                    if (method.InParameters != null)
                    {
                        foreach (PropertyData p in method.InParameters.Properties)
                        {
                            if (inText.Length > 0) { inText.Append(", "); }
                            inText.Append(p.Name).Append(':').Append(p.Type);
                        }
                    }
                    var outText = new System.Text.StringBuilder();
                    if (method.OutParameters != null)
                    {
                        foreach (PropertyData p in method.OutParameters.Properties)
                        {
                            if (outText.Length > 0) { outText.Append(", "); }
                            outText.Append(p.Name).Append(':').Append(p.Type);
                        }
                    }
                    sb.AppendLine("  · " + method.Name + " (" + inText + ") → (" + outText + ")");
                }
                sb.AppendLine("逐条判读：");
                sb.AppendLine("  · 入参是单个 uint64 ⇒ 可能承载「功能号+地址+值」打包命令字（信箱），需按协议验证");
                sb.AppendLine("  · 验证判据：读 0x0740 应回 0x1A；读 0x087F 得到存储上限（本次只读元数据，未执行）");
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine("方法签名读取失败 = " + ex.Message);
        }
			if (instances == 0)
			{
				sb.AppendLine("结论 = ⛔ **不可用**：类定义在、但**实例数为 0** ⚠️");
				sb.AppendLine("   ⇒ ⭐ WMI 方法调用**必须有实例** ⇒ ⭐ 无法调用它 ⇒ ⭐ **不构成可用的 EC 通路** ✅");
			}
			else
			{
				sb.AppendLine("结论 = ⚠️ **有实例**，但**仍不建议**用它读 EC ⚠️：");
				sb.AppendLine("   ⇒ 它的方法签名（GetULong/SetULong/FireULong/GetSetULong/GetButton）**没有「地址＋值」结构** ⇒");
				sb.AppendLine("     ⭐ 那是 ACPI **通用测试钩子**、⛔ 不是 EC 读写接口 ✅");
				sb.AppendLine("   ⇒ ⚠️ 其中 `FireULong(Hack)` 是**有副作用**的钩子 ⇒ ⛔ 绝不能调用 ⚠️");
			}
			sb.AppendLine("⭐ 如实说明：⭐ 本项**只枚举实例数**（元数据），⛔ **没有调用任何方法** ✅（⭐ 避免副作用）");
		}
		catch (Exception ex)
		{
			sb.AppendLine("AcpiTest_MULong 实例查询失败 = " + ex.Message);
			sb.AppendLine("   （⭐ 类不存在也会走到这里 ⇒ ⭐ 那同样说明本机没有这条通路 ✅）");
		}
	}

	// ── ②d EC 端口 I/O（PawnIO LpcACPIEC 模块）只读试读 ──

	//     （对照读 0x07C3 得真实值 0x07，而 0x8410~0x8413 四字节全回 0xFF = 「未映射填充值」签名）
	//   ⇒ 本节走**第二条通路**：PawnIO `LpcACPIEC` 模块提供的 **ACPI EC 端口 I/O**
	//     （端口 0x62 数据 / 0x66 状态·命令；命令 0x92 读 / 0x93 写）——

	//

	//
	//   缺陷①（**读取顺序**）：交叉校验（SOC / 模式）才是**最有价值**的判据 ——

	private static void AppendEcPortIoProbe(StringBuilder sb)
	{
		sb.AppendLine();
		sb.AppendLine("── ②d EC 端口 I/O（PawnIO LpcACPIEC 模块 · 只读）──");
		sb.AppendLine("⭐ 与 ②b 的关系：②b 已实测证明既有 `\\.\\ACPIDriver`（H2RAM 0x700–0x7FF）**到不了 XRAM** ⚠️");
		sb.AppendLine("   ⇒ 本节走**第二条通路**：PawnIO `LpcACPIEC` 模块的 **ACPI EC 端口 I/O**");
		sb.AppendLine("     （0x62 数据 · 0x66 状态/命令 · 命令 0x92 读）—— ⭐ 开源限充项目与厂商控制台用的就是这类通道 ✅");
		sb.AppendLine("⚠️ 合规：PawnIO 模块 LGPL-2.1-or-later（**可分发** · 已内嵌 ＋ NOTICE ＋ LICENSES\\LGPL-2.1.txt）");
		sb.AppendLine("   ⛔ 不引入 WinRing0（签名已过期 ＋ 微软易受攻击驱动列表）· ⛔ 不引入 inpoutx64（不属于宝龙达通道）✅");
		sb.AppendLine("   ⭐ 模块本身**只放行端口 0x62/0x66**，超出即拒绝 ✅");
		sb.AppendLine("⛔ 全程只读：只发 0x92 读命令 · ⛔ 绝不发 0x93 写 · ⛔ 不改任何寄存器 ✅");
		sb.AppendLine();
		sb.AppendLine("⭐⭐ **读取顺序（2026-10-16 修正）**：⭐ **先读交叉校验（SOC / 模式）、再读版本号** ⚠️");
		sb.AppendLine("   理由：⭐ 版本号可能是任意数据，而 **SOC 必须落在 0~100、模式必须是 0/2/0x48** ——");
		sb.AppendLine("   这两个才是「**是不是真的在跟一颗 IT5570 对话**」的判据 ⇒ ⭐ 最有价值、必须最先拿到 ✅");
		sb.AppendLine("   ⚠️ 原顺序把版本号放前面：实测第 4 个版本字节超时后，两条交叉校验**全部丢失** —— 已修正 ✅");
		sb.AppendLine("⭐⭐ **中毒条件（2026-10-16 修正）**：⭐ 读的软失败**只标记该地址、继续读后面的** ✅");
		sb.AppendLine("   （⭐ 连续读失败达 " + EcPortIo.MaxConsecutiveReadFailures
			+ " 次才升级为全局中毒 ⇒ ⭐ 未达上限说明只是**个别地址**不响应，⛔ 不是通道坏了 ✅）");
		sb.AppendLine("   ⚠️ 写路径 / 白名单违规 / 异常 ⇒ **仍立即中毒**（保守，护栏不动）✅");
		sb.AppendLine("⭐⭐ **第 4 字节「间歇超时」的排查结论（2026-10-16 A/B 实测）**：");
		sb.AppendLine("   ⚠️ 曾怀疑「背靠背连发导致命令被丢弃」（ACPI 规范确有事务间隔要求）⇒ ⭐ 于是做了 A/B：");
		sb.AppendLine("      · 加 5ms 间隔：4 字节全读到 ✅（1 次）");
		sb.AppendLine("      · 不加间隔：4 字节全读到 ✅（2 次）· 第 4 字节超时 ⛔（1 次）");
		sb.AppendLine("   ⇒ ⭐ **加不加都会间歇性超时** ⇒ ⭐ 延迟**不是**成因、也**不是**有效缓解");
		sb.AppendLine("      ⇒ ⛔ **未采用**该缓解（当前事务间隔 = " + EcPortIo.InterTransactionDelayMs + "ms ⇒ 即**不做额外等待**）");
		sb.AppendLine("   ⭐ 决定性旁证：**超时那一刻 `0x66` 的状态字节 = `0x00`（OBF=0 且 IBF=0）**");
		sb.AppendLine("      ⇒ ⭐ **EC 已取走我们写入的字节（IBF 已清），只是没给出数据字节（OBF 从未置位）**");
		sb.AppendLine("      ⇒ ⭐ 这是「**EC 未在 " + EcPortIo.TimeoutMs + "ms 内应答**」的签名，⛔ 不是「命令被丢弃」的签名 ⚠️");
		sb.AppendLine("   ⇒ ⭐ 故**不改**超时逻辑；⭐ 真正的保障是上面的**分级中毒**：");
		sb.AppendLine("      即使某地址超时，⭐ 交叉校验也已先拿到、且**不会作废整节** ✅");
		sb.AppendLine("   ⚠️ 若在蛟龙真机上仍复现 ⇒ ⭐ 候选方向是**放长超时**（" + EcPortIo.TimeoutMs + "→500ms）或该地址未实现；");
		sb.AppendLine("      ⚠️ 两者都要**真机再加证据**，⛔ 不在这里猜 ⚠️");
		sb.AppendLine();
		try
		{

			static string DescribeRead(bool ok, int value)
			{
				return ok ? ("✅ 读得 " + ChargeLimitEcProbe.FormatRaw(value)) : "⛔ 读不到";
			}

			sb.AppendLine("PawnIO 驱动 = " + EcPortIo.DescribePawnInstalled());
			sb.AppendLine();

			// ── ① 交叉校验读（**最先**，见上面的顺序说明）──
			sb.AppendLine("① **交叉校验**（⭐ 先读：它才是「地址映射对不对」的判据 ✅）");
			bool socOk = EcPortIo.TryReadByte(0x847C, out int soc);
			sb.AppendLine("   0x847C（SOC，合理区间 0~100）= " + DescribeRead(socOk, soc)
				+ (socOk
					? ((soc >= 0 && soc <= 100) ? " ⇒ ✅ **在合理区间**" : " ⇒ ⚠️ **超出合理区间**（地址映射可疑）")
					: ("　（原因：" + EcPortIo.LastReadFailure + "）")));
			bool modeOk = EcPortIo.TryReadByte(0x83C0, out int mode);
			sb.AppendLine("   0x83C0（模式，合理值 0/2/0x48）= " + DescribeRead(modeOk, mode)
				+ (modeOk
					? ((mode == 0 || mode == 2 || mode == 0x48) ? " ⇒ ✅ **命中合理值**" : " ⇒ ⚠️ **未命中合理值**（地址映射可疑）")
					: ("　（原因：" + EcPortIo.LastReadFailure + "）")));
			bool mappingConfirmed = socOk && soc >= 0 && soc <= 100
				&& modeOk && (mode == 0 || mode == 2 || mode == 0x48);
			sb.AppendLine("   ⇒ **地址映射判据** = " + (mappingConfirmed
				? "✅ **已确认**（SOC 与模式双双落在合理值内 ⇒ ⭐ 确实在与 EC 对话 ✅）"
				: "⚠️ **未确认** ⇒ ⭐ 下面即使读到「看似合理」的版本号，也**不能当真** ⚠️"));
			sb.AppendLine();

			sb.AppendLine("② **EC 版本**（XRAM 0x8410~0x8413）");
			int[] version = new int[4];
			int okCount = 0;
			int ffCount = 0;
			for (int i = 0; i < version.Length; i++)
			{
				int addr = EcChargeLimit.XramEcVersionRegister + i;
				bool ok = EcPortIo.TryReadByte(addr, out int v);
				version[i] = (ok ? v : (-1));
				if (ok)
				{
					okCount++;
					if (v == 0xFF)
					{
						ffCount++;
					}
				}
				sb.AppendLine("   0x" + addr.ToString("X4") + " = " + DescribeRead(ok, v)
					+ (ok ? "" : ("　（原因：" + EcPortIo.LastReadFailure + "）")));
			}
			sb.AppendLine();

			sb.AppendLine("通道 = " + EcPortIo.DescribeChannel());
			int lastStatus = EcPortIo.LastStatusSeen;
			if (lastStatus >= 0)
			{
				sb.AppendLine("   最近一次 0x66 状态字节 = " + ChargeLimitEcProbe.FormatRaw(lastStatus)
					+ "（bit0=OBF「EC 已给出可读字节」· bit1=IBF「EC 未取走我们写入的字节」）");
				sb.AppendLine("   ⭐ 用途：把「EC 根本不响应」与「EC 卡住不取走」分开 ✅");
			}
			sb.AppendLine();

			bool allFf = okCount == 4 && ffCount == 4;
			if (!mappingConfirmed)
			{
				sb.AppendLine("结论 = ⚠️ **地址映射未确认** ⇒ ⭐ 本节的版本号**不足以判定 EC 版本** ⚠️");
				sb.AppendLine("   ⇒ 判据是**值本身合理**（SOC 0~100 · 模式 0/2/0x48），⛔ 不是「调用没报错」");
				sb.AppendLine("      —— ⭐ 这正是 ②b 那条「全 0xFF 填充值」教训的延伸 ✅");
				if (okCount > 0)
				{
					sb.AppendLine("   ⇒ ⚠️ 但版本字节读到了 " + okCount + "/4（值见上）⇒ ⭐ **端口通道机制是工作的** ✅；");
					sb.AppendLine("      只是**该机的 XRAM 布局与本节的假设不一致** ⚠️");
					sb.AppendLine("      （⭐ 本机是同方翼龙15Pro · EC 未必是蛟龙的 IT5570 ⇒ ⭐ 对本机而言这可能是**正常**结果 ✅）");
				}
				sb.AppendLine("   ⇒ ⭐ **请以蛟龙（宝龙达）真机的结果为准** ✅");
			}
			else if (okCount == 4 && !allFf)
			{
				StringBuilder ver = new StringBuilder();
				for (int i = 0; i < version.Length; i++)
				{
					if (i > 0)
					{
						ver.Append('.');
					}
					ver.Append(version[i].ToString("X2"));
				}
				sb.AppendLine("结论 = ✅ **地址映射已确认 ＋ EC 版本可读（端口通道）** ⇒ EC 版本 = " + ver);
				if (ffCount > 0)
				{
					sb.AppendLine("   ⚠️ 但其中有 " + ffCount + " 个字节是 0xFF ⇒ ⭐ 请以**原始字节**为准 ⚠️");
				}
				sb.AppendLine("   ⇒ ⭐ 这正是 ②b 那条 H2RAM 通道**读不到**的东西 ⇒ ⭐ **端口通道是有效通路** ✅");
				sb.AppendLine("   ⚠️ 版本号判据提醒：⭐ 以**真机读数**为准 —— 那个开源项目实测记 `00.21`、");
				sb.AppendLine("      README 却写 `00.28`、脚本支持列表里连 `00.21` 都没有 ⇒ ⛔ 别只认某一个版本 ⚠️");
			}
			else if (allFf)
			{
				sb.AppendLine("结论 = ⚠️ **地址映射已确认、但四个版本字节全是 0xFF** ⚠️");
				sb.AppendLine("   ⇒ ⭐ 说明**端口读写机制与地址映射都是工作的**（SOC/模式已落在合理值内）✅");
				sb.AppendLine("   ⇒ 但 0x8410~0x8413 在该机**读不到真实版本**（该固件未实现该处、或值本就是 FF）");
				sb.AppendLine("   ⇒ ⭐ 请以**蛟龙（宝龙达）真机**的结果为准 ✅");
			}
			else if (okCount > 0)
			{
				sb.AppendLine("结论 = ⚠️ **部分可读（" + okCount + "/4 字节）** ⇒ 版本号无法可靠解析，请以上面原始字节为准 ⚠️");
				sb.AppendLine("   ⭐ 未读到的字节见上面的「原因：」—— ⭐ 它**不影响**已读到的字节、也**不影响**交叉校验 ✅");
				sb.AppendLine("      （⭐ 这正是本次修正的目的：⛔ 不再让一个地址超时就作废整节 ⚠️）");
			}
			else
			{
				sb.AppendLine("结论 = ⛔ **端口通道不通** —— 4 个字节一个都没读到 ⚠️");
				sb.AppendLine("   ⇒ ⭐ 与 ②b 的失败**不同**：端口通道有超时与中毒机制，");
				sb.AppendLine("     ⭐ 具体卡在哪看上面「通道 =」那一行（驱动未装 / 模块未装载 / 已中毒）✅");
				sb.AppendLine("   ⇒ ⭐ 若「PawnIO 驱动 = ⛔ 未安装」⇒ ⭐ 需用户**显式点击**安装（见 Install-PawnIO.ps1）");
				sb.AppendLine("     ⛔ 我们**不分发** PawnIO 驱动本体（GPL-2.0），只分发 LGPL 的**模块** ✅");
			}
			sb.AppendLine("⭐ 如实说明：本节**只读**（只发 0x92）· ⛔ 未发 0x93 写 · ⛔ 未改任何寄存器 ✅");
		}
		catch (Exception ex)
		{
			sb.AppendLine("EC 端口 I/O 试读异常 = " + ex.Message);
		}
	}

	// ── ②e EC ACPI 标准空间（0x00~0xFF · 命令 0x80 · 单字节地址）只读试读 ──

	//     · 0x80/0x81 → ACPI 标准空间，用【单字节】地址（0x9A 键盘背光 / 0xE4 散热模式）← 本节

	private static string DescribeH2RamSample()
	{
		(int Address, string Name)[] items =
		{
			(0x740, "ProjectID"),
			(0x741, ""),
			(0x766, "键盘灯判据"),
			(0x767, "触发锁存"),
		};
		StringBuilder text = new StringBuilder();
		foreach ((int address, string name) in items)
		{
			string label = "`0x" + address.ToString("X3") + "`" + (name.Length == 0 ? string.Empty : "(" + name + ")");
			if (MROToolkit.Hardware.AcpiDriverEc.TryReadByte(address, out byte value))
			{
				text.Append(label + "=**0x" + value.ToString("X2") + "** ");
			}
			else
			{
				text.Append(label + "=**读不到** ");
			}
		}
		return text.ToString().TrimEnd();
	}

	private static void AppendEcStandardSpaceProbe(StringBuilder sb)
	{
		sb.AppendLine();
		sb.AppendLine("── ②e EC **ACPI 标准空间**（0x00~0xFF · 命令 0x80 · 单字节）只读试读 ──");
		sb.AppendLine("⭐ 为什么要单独一节：EC 的地址空间【不止一套】⚠️");
		sb.AppendLine("   · 0x92/0x93 → 厂商 **XRAM mailbox**，用【双字节】地址（0x8150 / 0x8410 / 0x847C）← ②d 那节");
		sb.AppendLine("   · 0x80/0x81 → **ACPI 标准空间**，用【单字节】地址（0x9A 键盘背光 / 0xE4 散热模式）← 本节");
		sb.AppendLine("⭐⭐ 依据：标准 ACPI EC 读协议 ✅");
		sb.AppendLine("   `0x66←0x80(RD_EC)` → `0x62←(byte)reg` → 读 `0x62`（⭐ 单字节地址 ✅）");
		sb.AppendLine("   EC 物理窗口 256 字节 ⇒ 映射的正是这 256 字节标准空间 ✅");
		sb.AppendLine("   ⇒ ⭐ 这解释了此前用 0x92 读键盘背光**为何怎么都不对**：⭐ **地址空间不同** ✅");
		sb.AppendLine("⛔ 全程只读：只发 0x80 · ⛔ 绝不发 0x81（写）· ⛔ 不改任何寄存器 ✅");
		sb.AppendLine();
		sb.AppendLine("⭐⭐ **对照实验（用来判定两套地址空间的关系）**：");
		sb.AppendLine("   本机 H2RAM 现读：" + DescribeH2RamSample());
		sb.AppendLine("   ⇒ ⭐ 若本节 `0x40`/`0x41`/`0x66`/`0x67` 读出**同样的值**，即说明");
		sb.AppendLine("      **H2RAM 窗口 ≡ 标准空间 ＋ 0x700** ✅；⛔ 若不同，则两套确为**互相独立**的地址空间 ⚠️");
		sb.AppendLine();
		try
		{
			sb.AppendLine("PawnIO 驱动 = " + EcPortIo.DescribePawnInstalled());
			sb.AppendLine();

			(int Reg, string Label)[] probes =
			{
				(0x9A, "键盘背光等级（合理值 0~3 · ⭐ 0 = 关灯）"),
				(0xE4, "散热模式（合理值 0~3）"),
				(0x9B, "CPU 风扇转速 高字节"),
				(0x9C, "CPU 风扇转速 低字节"),
				(0x40, "⭐对照：H2RAM 0x740（ProjectID）"),
				(0x41, "⭐对照：H2RAM 0x741"),
				(0x66, "⭐对照：H2RAM 0x766（键盘灯判据）"),
				(0x67, "⭐对照：H2RAM 0x767（触发锁存）"),
			};

			int okCount = 0;
			foreach ((int reg, string label) in probes)
			{
				bool ok = EcPortIo.TryReadByteAcpi(reg, out int v);
				if (ok)
				{
					okCount++;
				}
				sb.AppendLine("   0x" + reg.ToString("X2") + " " + label + " = "
					+ (ok ? ("✅ " + ChargeLimitEcProbe.FormatRaw(v)) : "⛔ 读不到")
					+ (ok ? "" : ("　（原因：" + EcPortIo.LastReadFailure + "）")));
			}
			sb.AppendLine();
			sb.AppendLine("通道 = " + EcPortIo.DescribeChannel());
			sb.AppendLine();

			if (okCount == 0)
			{
				sb.AppendLine("结论 = ⛔ **标准空间一个字节都没读到** ⚠️");
				sb.AppendLine("   ⇒ ⭐ 具体卡在哪看上面「通道 =」那一行（驱动未装 / 模块未装载 / 已中毒）✅");
			}
			else
			{
				sb.AppendLine("结论 = ✅ 读到了 " + okCount + "/" + probes.Length
					+ " 个字节 ⇒ ⭐ **ACPI 标准空间通道（命令 0x80 · 单字节地址）可用** ✅");
				sb.AppendLine("   ⭐ 这**才是**键盘背光 `0x9A` 所在的那套地址空间 ⚠️（②d 那套 XRAM **够不到**它）");
				sb.AppendLine("   ⚠️ 但本机 EC 型号**未必**与开发样本机相同");
				sb.AppendLine("      ⇒ ⭐ `0x9A` 在**本机**是否等于「键盘背光等级」**尚不能断言** ⚠️");
				sb.AppendLine("      ⇒ ⭐ 请以**该机型真机**读数为准；真机上还应做「改亮度前后各读一次」的对比 ✅");
			}
			sb.AppendLine("⭐ 如实说明：本节**只读**（只发 0x80）· ⛔ 未发 0x81 写 · ⛔ 未改任何寄存器 ✅");
		}
		catch (Exception ex)
		{
			sb.AppendLine("EC 标准空间试读异常 = " + ex.Message);
		}
	}

	// ── ③ 功能号 8~23 逐个试读 ──
	// ── ②f EC **LPC/SuperIO 寄存器窗口**（PawnIO LpcIO · slot 1 = 0x4E/0x4F）只读试读 ──
	//

	//     · ② 0x62/0x66 ＋ 命令 0x80      → ACPI 标准空间（0x9A 键盘背光 / 0x20 Fn锁 / 0xE4 散热模式）← ②e

	//     读一个字节必须先向子寄存器 0x11/0x10 写「地址高/低字节」（那是**寻址**），再读子寄存器 0x12；

	private static void AppendEcLpcIoProbe(StringBuilder sb)
	{
		sb.AppendLine();
		sb.AppendLine("── ②f EC **LPC/SuperIO 寄存器窗口**（slot 1 = 0x4E/0x4F · 只读）──");
		sb.AppendLine("⭐ 与 ②d/②e 的关系：**第三条独立通道**，地址空间与它们都不同 ⚠️");
		sb.AppendLine("   端口对 0x4E/0x4F（SuperIO 索引/数据）＋ 子寄存器 0x11 地址高 · 0x10 地址低 · 0x12 数据");
		sb.AppendLine("   ⭐ 判据来源：JiaolongControl（蛟龙开源控制台，MIT）的 ECMemoryTable ——");
		sb.AppendLine("      EC_ADDR_PORT = 0x4E / EC_DATA_PORT = 0x4F ⇒ ⭐ 正是上游 LpcIO.p 所说的 slot 1 ✅");
		sb.AppendLine("   ⭐ 与厂商控制台 7.3 的关系：厂商走 **slot 0（0x2E/0x2F）**、**同一套子寄存器语义** ✅");
		sb.AppendLine("     ⇒ ⭐ 两条只是**端口基址不同**，协议同一套（已逐字对照确认）✅");
		sb.AppendLine("⚠️ 合规：PawnIO `LpcIO` 模块 LGPL-2.1-or-later（**可分发** · 已内嵌 ＋ NOTICE ＋ LICENSES\\LGPL-2.1.txt）");
		sb.AppendLine("   ✅ 宝龙达厂商驱动（Bitland 签名）已内嵌：运行时释放到 ProgramData 再加载，走 0x2E/0x2F 间接窗口 · ⛔ 仍不引入 WinRing0 / inpoutx64");
		sb.AppendLine("⛔ 全程只读：⛔ 不写 EC 数据（不写子寄存器 0x12）· ⛔ 不发 0x93/0x81 · ⛔ 不改任何寄存器 ✅");
		sb.AppendLine("⚠️ 诚实边界：本节为**寻址**而写子寄存器 0x11/0x10（窗口寄存器，**不是** EC 数据）✅");
		sb.AppendLine();
		try
		{
			sb.AppendLine("PawnIO 驱动 = " + EcLpcIo.DescribePawnInstalled());
			sb.AppendLine();
			sb.AppendLine("⓪ **解锁前置探测（只读）** —— ⭐ 上游在访问 XRAM 前**必须先解锁** ⚠️");
			sb.AppendLine("   依据（两处独立一致 ✅）：");
			sb.AppendLine("     · JiaolongControl `EC_init()`：读 0x2000 芯片 ID；若 == 0x55 ⇒ 再读 0x1060、置 bit7、**写回**");
			sb.AppendLine("     · 厂商控制台 7.3 `Write_EC_Init()`：读 0x2000/0x2001；若 == 0x55 ⇒ 0x1060 置 bit7");
			sb.AppendLine("   ⛔ 本节**只读**：⛔ **不执行解锁写**（0x1060 的写是写操作，须先拍板）✅");
			bool id1Ok = EcLpcIo.TryReadByte(0x2000, out int chipId1);
			sb.AppendLine("   0x2000（芯片 ID）= " + (id1Ok
				? ("✅ 读得 " + ChargeLimitEcProbe.FormatRaw(chipId1) + (chipId1 == 0x55
					? " ⇒ ⭐ **命中 0x55** ⇒ 该 EC 需要解锁才能读 XRAM ⚠️"
					: " ⇒ ⚠️ 非 0x55 ⇒ 本机 EC 不是上游那一款（或未进入配置态）"))
				: ("⛔ 读不到（原因：" + EcLpcIo.LastReadFailure + "）")));
			bool id2Ok = EcLpcIo.TryReadByte(0x2001, out int chipId2);
			sb.AppendLine("   0x2001（芯片 ID 2）= " + (id2Ok ? ("✅ 读得 " + ChargeLimitEcProbe.FormatRaw(chipId2)) : "⛔ 读不到"));
			bool lockOk = EcLpcIo.TryReadByte(0x1060, out int lockReg);
			sb.AppendLine("   0x1060（解锁寄存器现值）= " + (lockOk
				? ("✅ 读得 " + ChargeLimitEcProbe.FormatRaw(lockReg) + (((lockReg & 0x80) != 0)
					? " ⇒ ⚠️ bit7 **字面**置位 —— ⚠️ 但 0xFF 与「未映射填充值」**无法区分** ⇒ ⭐ 只有 0x2000 == 0x55 时该结论才可信"
					: " ⇒ ⚠️ bit7 **未置位**（未解锁）"))
				: "⛔ 读不到"));
			sb.AppendLine("   ⇒ ⭐ **若 0x2000 == 0x55 且 bit7 未置位 ⇒ 下面读到的 0xFF 可能是「未解锁」所致** ⚠️");
			sb.AppendLine("      ⇒ ⚠️ 那就**不能**据 0xFF 断定该地址不存在 ⚠️ —— 解锁需写 0x1060，⛔ 本轮不做（只读）✅");
			sb.AppendLine();			sb.AppendLine("① **EC 版本（蛟龙控制台判据 · 单字节）** 0xC411");
			bool verOk = EcLpcIo.TryReadByte(0xC411, out int ver);
			sb.AppendLine("   0xC411 = " + (verOk
				? ("✅ 读得 " + ChargeLimitEcProbe.FormatRaw(ver))
				: "⛔ 读不到"));
			if (!verOk)
			{
				sb.AppendLine("      （原因：" + EcLpcIo.LastReadFailure + "）");
			}
			sb.AppendLine("   ⚠️ 判据提醒：**读到 ≠ 合理**（②b 的教训：IOCTL 成功也可能回填充值）");
			sb.AppendLine("      ⇒ ⭐ 本机 EC 不是 IT5570 ⇒ 本行的值**不能当蛟龙的真值**，只能证明「通道 ＋ 时序」是否工作 ⚠️");
			sb.AppendLine();
			sb.AppendLine("② **风扇转速（蛟龙控制台判据 · 单字节）** 0xC834 / 0xC835");
			bool fan1Ok = EcLpcIo.TryReadByte(0xC834, out int fan1);
			sb.AppendLine("   0xC834（上游 Fan1_RPM）= " + (fan1Ok
				? ("✅ 读得 " + ChargeLimitEcProbe.FormatRaw(fan1))
				: "⛔ 读不到"));
			bool fan2Ok = EcLpcIo.TryReadByte(0xC835, out int fan2);
			sb.AppendLine("   0xC835（上游 Fan2_RPM）= " + (fan2Ok
				? ("✅ 读得 " + ChargeLimitEcProbe.FormatRaw(fan2))
				: "⛔ 读不到"));
			sb.AppendLine("   ⚠️ 语义未定：上游把这两个标为 RPM，但**单字节**装不下真实转速（几千 rpm）");
			sb.AppendLine("      ⇒ ⭐ 可能是「等级 / RPM÷100 / 高字节」之一 —— ⛔ 未真机确认前**不下结论**，只报原始字节 ⚠️");
			sb.AppendLine();
			sb.AppendLine("③ **与 ②d（XRAM 判据）的并列对照** —— ⭐ 本节的意义就在这一行 ⚠️");
			sb.AppendLine("   · ②d 的 EC 版本取 0x8410~0x8413（**四字节**，限充项目判据）");
			sb.AppendLine("   · 本节的 EC 版本取 0xC411（**单字节**，蛟龙控制台判据）");
			sb.AppendLine("   ⭐ 若两者**都能读到合理值** ⇒ ⭐ 说明它们确属**两套地址空间**（同一台 EC 上并存）✅");
			sb.AppendLine("   ⚠️ 若本节读到的是 0xFF / 0x00 这类**恒定填充值** ⇒ ⭐ 说明该地址在本机根本不存在");
			sb.AppendLine("      ⇒ ⚠️ 那就**不能**据此否定蛟龙上的存在性（⭐ 本机 EC 型号不同）⚠️");
			sb.AppendLine();
			sb.AppendLine("④ ⭐ **slot 0（0x2E/0x2F）vs slot 1（0x4E/0x4F）并列对照** —— ⭐ 本节的**判定核心** ⚠️");
			sb.AppendLine("   ⭐ 为什么要对照：两个槽位是**同一套 SuperIO 协议**的两个端口基址、指向**同一片 XRAM**");
			sb.AppendLine("      （上游 LpcIO.p：\"Slot 0 is at 0x2e/0x2f, slot 1 at 0x4e/0x4f\"）");
			sb.AppendLine("      ⇒ ⚠️ 单读一个槽位时，「**槽位不对**」与「**本机读不到**」长得**一模一样** ⚠️");
			sb.AppendLine("         · 若 **slot 0 能读到 0x55（芯片 ID）** ⇒ ⭐ 证明**通道与协议都对、只是槽位因模具而异** ✅");
			sb.AppendLine("         · 若 **两个槽位都读不到 / 全 0xFF** ⇒ ⭐ 只能说**本机读不到** ⚠️");
			sb.AppendLine("           ⛔ 不得据此说「不存在」—— 本探针**分不开**这三种可能：");
			sb.AppendLine("              ① 本机没有该 SuperIO 设备 · ② 未进入 SuperIO 配置态 · ③ 该地址本就不存在 ⚠️");
			sb.AppendLine("   ⚠️ 已知：厂商控制台 7.3 走 **slot 0**、蛟龙开源控制台走 **slot 1**；");
			sb.AppendLine("      而两者都自称在读同一个 0x2000 / 0x1060 / 0xC411 ⇒ ⭐ 更说明是**同一片空间的两个入口** ✅");
			sb.AppendLine();
			sb.AppendLine("   地址      含义                          slot 0 (0x2E/0x2F)   slot 1 (0x4E/0x4F)");
			sb.AppendLine("   ────────  ────────────────────────────  ───────────────────  ───────────────────");
			AppendSlotCompareRow(sb, 8192, "芯片 ID 1（期望 0x55）");
			AppendSlotCompareRow(sb, 8193, "芯片 ID 2");
			AppendSlotCompareRow(sb, 4192, "解锁寄存器（bit7=已解锁）");
			AppendSlotCompareRow(sb, 50193, "EC 版本（控制台判据）");
			AppendSlotCompareRow(sb, 51252, "风扇 1（上游 Fan1_RPM）");
			AppendSlotCompareRow(sb, 51253, "风扇 2（上游 Fan2_RPM）");
			sb.AppendLine();
			sb.AppendLine("   ⚠️ 判据提醒：**读到 ≠ 合理**（②b 的教训：IOCTL 成功也可能回填充值）");
			sb.AppendLine("      ⇒ ⭐ 本表**只报原始字节**，不下语义结论 ⚠️");
			sb.AppendLine("   ⚠️ 且本机 EC **不是 IT5570** ⇒ 本机读数**不能当蛟龙的真值**，只能验「通道 ＋ 时序 ＋ 槽位」✅");
			sb.AppendLine();
			sb.AppendLine("⑤ **通道状态** = " + EcLpcIo.DescribeChannel());
			sb.AppendLine("⛔ 本节只读：只读子寄存器 0x12 · 只写窗口寄存器 0x11/0x10（寻址）· ⛔ 未写任何 EC 数据 ✅");
		}
		catch (Exception ex)
		{
			sb.AppendLine("⚠️ ②f 诊断异常（已吞掉，不影响本节其余部分）：" + ex.GetType().Name + " · " + ex.Message);
		}
	}

	private static void AppendSlotCompareRow(StringBuilder sb, int address, string what)
	{
		string cell0 = ReadOneSlotForCompare(EcLpcIo.SlotZero, address);
		string cell1 = ReadOneSlotForCompare(EcLpcIo.SlotOne, address);
		sb.AppendLine("   0x" + address.ToString("X4") + "    " + PadTo(what, 28) + "  "
			+ PadTo(cell0, 19) + "  " + cell1);
	}

	private static string ReadOneSlotForCompare(ulong slot, int address)
	{
		try
		{
			if (EcLpcIo.TryReadByteOnSlot(slot, address, out int v))
			{
				return "✅ 0x" + v.ToString("X2");
			}
			return "⛔ 读不到";
		}
		catch (Exception ex)
		{
			return "⛔ 异常(" + ex.GetType().Name + ")";
		}
	}

	private static string PadTo(string text, int width)
	{
		string s = ((text == null) ? string.Empty : text);
		int num = 0;
		foreach (char c in s)
		{
			bool flag = (c >= '\u1100' && c <= '\u115f') || (c >= '\u2600' && c <= '\u27bf')
				|| (c >= '\u2b00' && c <= '\u2bff') || (c >= '\u2e80' && c <= '\ua4cf')
				|| (c >= '\uac00' && c <= '\ud7a3') || (c >= '\uf900' && c <= '\ufaff')
				|| (c >= '\ufe30' && c <= '\ufe6f') || (c >= '\uff00' && c <= '\uff60')
				|| (c >= '\uffe0' && c <= '\uffe6');
			num += (flag ? 2 : 1);
		}
		return ((num >= width) ? s : (s + new string(' ', width - num)));
	}

	private static void AppendFunctionProbe(StringBuilder sb)
	{
		sb.AppendLine();
		sb.AppendLine("── ③ 功能号 8~23 逐个试读（⭐ 只发 Get=250 ✅ · ⭐ 带 `OutData[3]` 回显校验 ✅）──");
		BaolongdaWmi wmi = ResolveWmi();
		if (wmi == null)
		{
			sb.AppendLine("⚠️ 当前**没有可用的宝龙达接口**（⭐ 本机不是宝龙达 MRID6 系列，⭐ 或后端没接上 ✅）");
			sb.AppendLine("   ⇒ ⭐ 本节无数据 ✅（⭐ 这是**正常**结果，⛔ 不是错误 ✅）");
			return;
		}
		sb.AppendLine("接口实例 = " + wmi.InstancePath);
		sb.AppendLine("风扇数 = " + wmi.FanCount + " · 模式档数 = " + wmi.ModeCount);

		sb.AppendLine("探测活体证据 = " + (string.IsNullOrEmpty(wmi.LivenessEvidence)
			? "⚠️ 无（⭐ 板号白名单命中时仍会接管 ✅；⭐ 板号未命中则不接管 ⛔）"
			: wmi.LivenessEvidence));
		sb.AppendLine("CPU 温度（功能号 22）= " + (wmi.CpuTempAvailable
			? "✅ 可读（" + wmi.CpuTempCelsius + "℃）"
			: "⚠️ **不可用**（⭐ 30 系宝龙达的已知现象；⭐ 温度改由 MRT 自带 LHM 兜底，⛔ 不会显示成 0℃）"));
		sb.AppendLine();
		AppendOne(sb, wmi, BaolongdaWmi.Function.SystemPerMode, "8", "系统性能模式");
		AppendGpuMode(sb, wmi);
		AppendOne(sb, wmi, BaolongdaWmi.Function.RgbKeyboardStatus, "10", "键盘灯状态");
		AppendOne(sb, wmi, BaolongdaWmi.Function.FnLock, "11", "Fn 锁");
		AppendOne(sb, wmi, BaolongdaWmi.Function.TPLock, "12", "触摸板锁");
		AppendFans(sb, wmi);
		AppendOne(sb, wmi, BaolongdaWmi.Function.AmbientLight, "15", "LOGO 灯");
		AppendOne(sb, wmi, BaolongdaWmi.Function.RgbKeyboardMode, "16", "键盘灯模式");
		AppendColor(sb, wmi);
		AppendOne(sb, wmi, BaolongdaWmi.Function.RgbKeyboardBrightness, "18", "键盘灯亮度");
		AppendOne(sb, wmi, BaolongdaWmi.Function.SystemAcType, "19", "交流类型");
		AppendFanManualSwitch(sb, wmi);

		AppendFanManualSpeedSetpoint(sb, wmi);
		try
		{
			if (wmi.TryReadBytesChecked(BaolongdaWmi.Function.MaxFanSpeed, 4, out byte[] mfsRaw)
				&& mfsRaw != null && mfsRaw.Length >= 4)
			{
				sb.AppendLine($"     · 功能号 21 原始 4 字节 = {mfsRaw[0]},{mfsRaw[1]},{mfsRaw[2]},{mfsRaw[3]}"
					+ $" ⇒ 单字节={mfsRaw[0]}（= 手动设定 {mfsRaw[0] * 100} RPM）"
					+ $" · 小端16位={(mfsRaw[1] << 8) + mfsRaw[0]} · 大端16位={(mfsRaw[0] << 8) + mfsRaw[1]}"
					+ " · ⭐ 原厂判据：⛔ 不是最大转速 ⇒ 已经不拿它当百分比分母 ✅");
			}
			else
			{
				sb.AppendLine("     · 功能号 21 只读到 1 字节或读不到"
					+ " ⇒ ⚠️ 这只影响\"手动设定值\"的显示；⭐ 百分比分母按代际（40 系 6000 / 30 系 4900）、与本项无关 ✅");
			}
		}
		catch (Exception ex21)
		{
			sb.AppendLine("     · 功能号 21 原始字节试读异常：" + ex21.Message);
		}
		AppendOne(sb, wmi, BaolongdaWmi.Function.CpuThermometer, "22", "CPU 温度");
		AppendOne(sb, wmi, BaolongdaWmi.Function.CpuPower, "23", "功耗墙自定义开关");

		sb.AppendLine();
		sb.AppendLine("── ③b 结论清单（⭐ 哪些功能号通 ✅）──");
		try
		{
			BaolongdaStateSnapshot snap = BaolongdaStateSnapshot.Capture(wmi);
			foreach (string line in snap.DescribeSupportList())
			{
				sb.AppendLine("  " + line);
			}
			sb.AppendLine("  ── 摘要 ──");
			sb.AppendLine("  " + snap.Describe());
		}
		catch (Exception ex)
		{
			sb.AppendLine("  ⚠️ 快照采集失败：" + ex.Message);
		}
	}

	private static BaolongdaWmi ResolveWmi()
	{
		try
		{
			return Program.hw?.BaolongdaWmi;
		}
		catch
		{
			return null;
		}
	}

	private static void AppendOne(StringBuilder sb, BaolongdaWmi wmi, BaolongdaWmi.Function function, string number, string name)
	{
		string verdict;
		try
		{
			if (wmi.TryReadByteChecked(function, out byte value))
			{
				verdict = "✅ 可读，值 = " + value;
			}
			else
			{
				verdict = "⚠️ 读不到（⭐ 或回显不符 ⇒ 已作废 ✅）";
			}
		}
		catch (Exception ex)
		{
			verdict = "⚠️ 异常：" + ex.Message;
		}
		sb.AppendLine("  功能号 " + number.PadLeft(2) + " · " + name.PadRight(18) + " · " + verdict);
	}

	private static void AppendGpuMode(StringBuilder sb, BaolongdaWmi wmi)
	{
		string verdict;
		try
		{
			if (wmi.TryReadGpuMode(out int mode))
			{
				verdict = "✅ 可读，值 = " + mode + "（" + (mode == BaolongdaWmi.GpuModeHybrid ? "混合" : "独显直连") + "）";
			}
			else
			{
				verdict = "⚠️ 读不到（⭐ 或值不是 0/1 ⇒ 已作废 ✅）";
			}
		}
		catch (Exception ex)
		{
			verdict = "⚠️ 异常：" + ex.Message;
		}
		sb.AppendLine("  功能号 " + "9".PadLeft(2) + " · " + "显卡模式".PadRight(18) + " · " + verdict);
	}

	private static void AppendColor(StringBuilder sb, BaolongdaWmi wmi)
	{
		string verdict;
		try
		{
			if (wmi.TryReadBytesChecked(BaolongdaWmi.Function.RgbKeyboardColor, 3, out byte[] rgb))
			{
				verdict = "✅ 可读，R=" + rgb[0] + " G=" + rgb[1] + " B=" + rgb[2];
			}
			else
			{
				verdict = "⚠️ 读不到（⭐ 或回显不符 ⇒ 已作废 ✅）";
			}
		}
		catch (Exception ex)
		{
			verdict = "⚠️ 异常：" + ex.Message;
		}
		sb.AppendLine("  功能号 " + "17".PadLeft(2) + " · " + "键盘灯颜色(RGB)".PadRight(18) + " · " + verdict);
	}

	private static void AppendFans(StringBuilder sb, BaolongdaWmi wmi)
	{
		string verdict;
		try
		{
			if (wmi.TryReadFanSpeeds(out BaolongdaWmi.FanSpeeds speeds))
			{
				verdict = "✅ 可读，第一通道 = " + speeds.First + " RPM · 第二通道 = " + speeds.Second + " RPM"
					+ "（⚠️ 哪个是 CPU/GPU **归属待 `--fan-watch` 确认** ⚠️）";
			}
			else
			{
				verdict = "⚠️ 读不到";
			}
		}
		catch (Exception ex)
		{
			verdict = "⚠️ 异常：" + ex.Message;
		}
		sb.AppendLine("  功能号 " + "13".PadLeft(2) + " · " + "风扇转速".PadRight(18) + " · " + verdict);
	}

	private static void AppendFanManualSwitch(StringBuilder sb, BaolongdaWmi wmi)
	{
		string verdict;
		try
		{
			bool ok0 = wmi.TryReadFanManualSwitch(0, out bool ch0On);
			bool ok1 = wmi.TryReadFanManualSwitch(1, out bool ch1On);
			if (ok0 || ok1)
			{
				verdict = "✅ 按通道可读：通道0=" + (ok0 ? (ch0On ? "1（开）" : "0（关）") : "读不到")
					+ " · 通道1=" + (ok1 ? (ch1On ? "1（开）" : "0（关）") : "读不到")
					+ "（⚠️ 写是两字节 [fanType,0/1] —— ⭐ 旧版只写一字节 ⇒ 手动接管从未真正开启）";
			}
			else
			{
				verdict = "⚠️ 读不到（⭐ 或回显不符 ⇒ 已作废 ✅）";
			}
		}
		catch (Exception ex)
		{
			verdict = "⚠️ 异常：" + ex.Message;
		}
		sb.AppendLine("  功能号 " + "20".PadLeft(2) + " · " + "风扇手动开关(按通道)".PadRight(18) + " · " + verdict);
	}

	private static void AppendFanManualSpeedSetpoint(StringBuilder sb, BaolongdaWmi wmi)
	{
		string verdict;
		try
		{
			bool ok0 = wmi.TryReadMaxFanSpeed(0, out byte units0);
			bool ok1 = wmi.TryReadMaxFanSpeed(1, out byte units1);
			if (ok0 || ok1)
			{
				verdict = "✅ 按通道可读（⭐ 值 = 上次写入的手动目标）：通道0="
					+ (ok0 ? (units0 + "（" + (units0 * 100) + " RPM）") : "读不到")
					+ " · 通道1=" + (ok1 ? (units1 + "（" + (units1 * 100) + " RPM）") : "读不到");
			}
			else
			{
				verdict = "⚠️ 读不到";
			}
		}
		catch (Exception ex)
		{
			verdict = "⚠️ 异常：" + ex.Message;
		}
		sb.AppendLine("  功能号 " + "21".PadLeft(2) + " · " + "风扇手动转速设定值".PadRight(18) + " · " + verdict);
	}

	private static void AppendFanEcState(StringBuilder sb)
	{
		sb.AppendLine();
		sb.AppendLine("── ⑤ 风扇 / EC 实况（⭐ 30/40 系都输出 · 全程只读 ⛔ 不写任何字节）──");
		System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
		try
		{
			MechrevoHw hw = Program.hw;
			if (hw == null)
			{
				sb.AppendLine("⚠️ 后端未创建（Program.hw = null）⇒ 平台判据/曲线/强冷状态不可读");
			}
			else
			{
				sb.AppendLine("平台判据：UsesBaolongda = " + hw.UsesBaolongda
					+ " · IsBaolongda30Series = " + hw.IsBaolongda30Series
					+ " · DgpuGeneration = " + hw.DgpuGeneration
					+ " · 板号 = " + (BoardWhitelist.ReadBoardProduct() is { Length: > 0 } bd ? bd : "（读不到）"));
				sb.AppendLine("闸门：FanCurveVerified = " + hw.FanCurveVerified
					+ " · PreferredChannel = " + FanWriter.ChannelName(FanWriter.PreferredChannel));
			}

			sb.AppendLine();
			sb.AppendLine("EC 实读（⭐ 只读 · 8 个地址以内；⭐ 来源=ACPI-EC / LPC；读不到给原因）：");
			AppendEcValue(sb, 0xC83C, "Fan1 目标档（x100RPM）", interpret: v => v + "（" + (v * 100) + " RPM）");
			AppendEcValue(sb, 0xC83D, "Fan2 目标档（x100RPM）", interpret: v => v + "（" + (v * 100) + " RPM）");
			AppendEcValue(sb, 0xB20, "接管掩码", interpret: v =>
				"0x" + v.ToString("X2") + "（bit1=" + (((v & 0x02) != 0) ? "1" : "0")
				+ " · bit3=" + (((v & 0x08) != 0) ? "1" : "0") + "）");
			AppendEcValue(sb, 0xC834, "Fan1 转速字节", interpret: v => "0x" + v.ToString("X2") + "（≈" + (v * 100) + " RPM）");
			AppendEcValue(sb, 0xC835, "Fan2 转速字节", interpret: v => "0x" + v.ToString("X2") + "（≈" + (v * 100) + " RPM）");
			AppendEcValue(sb, 0x2000, "芯片 ID（期望 0x55）", interpret: v => "0x" + v.ToString("X2") + (v == 0x55 ? " ✅" : " ⚠️"));
			AppendEcValue(sb, 0xC411, "EC 版本", interpret: v => "0x" + v.ToString("X2"));
			AppendEcValue(sb, 0x1060, "解锁位（仅记录）", interpret: v =>
				"0x" + v.ToString("X2") + "（bit7=" + (((v & 0x80) != 0) ? "1=已解锁" : "0=未解锁") + "，⛔ 诊断不写）");

			sb.AppendLine();
			if (hw != null && hw.TryReadFanSpeedsViaBackend(out int firstRpm, out int secondRpm))
			{
				sb.AppendLine("WMI 功能号 13（只读对照）：First=" + firstRpm + " RPM · Second=" + secondRpm + " RPM（协议通道 First/Second，含义待定）");
			}
			else
			{
				sb.AppendLine("WMI 功能号 13（只读对照）：读不到（接口不存在 / 后端未连接）");
			}

			if (hw != null)
			{
				try
				{
					BaolongdaFanCurveSettings curve = hw.LoadBaolongdaFanCurve();
					sb.AppendLine("曲线状态：档位=" + MechrevoHw.CurrentFanCurveModeId
						+ " · Enabled=" + curve.Enabled
						+ " · SyncEnabled=" + curve.SyncEnabled
						+ " · 温度点数=" + curve.Channel0Temperatures.Length
						+ " · RPM 点数=" + curve.Channel0Rpms.Length
						+ " · MinRpm=" + curve.MinRpm + " · MaxRpm=" + curve.MaxRpm
						+ " · 存档" + (curve.IsUnreadableArchive ? "⚠️ 读不懂（" + curve.StatusNote + "）" : "可读"));
				}
				catch (Exception ex)
				{
					sb.AppendLine("曲线状态：读不到（" + ex.GetType().Name + "）");
				}
			}
			// 未就绪就主动加载厂商驱动（内嵌，按需释放 + 注册服务）；失败如实报原因。
			bool vendorReady = false;
			string vendorDetail = "未尝试（非宝龙达机型）";
			if (hw?.UsesBaolongda == true)
			{
				vendorReady = MROToolkit.Hardware.BaolongdaVendorEc.EnsureReady();
				vendorDetail = vendorReady
					? "已就绪（0x2E/0x2F · 服务=" + MROToolkit.Hardware.BaolongdaVendorEc.LoadedServiceName + "）"
					: "加载失败（" + MROToolkit.Hardware.BaolongdaVendorEc.LastFailureDetail + "）";
			}
			sb.AppendLine("厂商 EC 通道：" + vendorDetail);
			if (hw?.UsesBaolongda == true && string.Equals(BoardWhitelist.ReadBoardProduct(), "MRID6-23", StringComparison.OrdinalIgnoreCase))
			{
				sb.AppendLine("厂商通道限充状态（只读）：" + BaolongdaVendorEc.DescribeBatteryStateForDiagnostics());
			}
			sb.AppendLine("强冷状态：FanBoostActive = " + MechrevoHw.FanBoostActive
				+ " · 强冷交回待确认=" + MechrevoHw.FanBoostReleasePending);

			sw.Stop();
			sb.AppendLine("本节耗时 = " + sw.ElapsedMilliseconds + " ms（⭐ 固定 8 个 EC 地址，单次读有通道超时保护）");
		}
		catch (Exception ex)
		{
			sb.AppendLine("风扇 / EC 实况异常（已吞掉，不影响其余诊断段）：" + ex.GetType().Name + " · " + ex.Message);
		}
	}

	private static void AppendEcValue(StringBuilder sb, int address, string label, Func<int, string> interpret)
	{
		bool ok = TryReadEcForDiag(address, out int value, out string source);
		sb.AppendLine("  0x" + address.ToString("X4") + " " + label + " = "
			+ (ok ? interpret(value) + " · 来源=" + source : source));
	}

	private static bool TryReadEcForDiag(int address, out int value, out string source)
	{
		value = -1;
		source = "";
		try
		{
			if (EcPortIo.TryReadByte(address, out int acpiValue))
			{
				value = acpiValue;
				source = "ACPI-EC";
				return true;
			}
			string acpiReason = EcPortIo.LastReadFailure;
			if (EcLpcIo.TryReadByte(address, out int lpcValue))
			{
				value = lpcValue;
				source = "LPC";
				return true;
			}
			source = "读不到（ACPI-EC: " + acpiReason + " · LPC: " + EcLpcIo.LastReadFailure + "）";
			return false;
		}
		catch (Exception ex)
		{
			source = "读不到（异常：" + ex.GetType().Name + "）";
			return false;
		}
	}

	private static void AppendHidNote(StringBuilder sb)
	{
		sb.AppendLine();
		sb.AppendLine("── ④ HID 事件（⭐ 如实说明：⭐ **未实现** ⚠️）──");
		sb.AppendLine("⭐ 参考实现（JiaolongControl）里有一张 `EventName` HID 事件表（⭐ 4~33），"
			+ "⭐ 用于**设备主动上报**状态变化（⭐ Fn 锁 / ⭐ 触摸板 / ⭐ 键盘灯亮度 / ⭐ 性能档 … ✅）");
		sb.AppendLine("⚠️ 但我们**收不到**这类事件 ⚠️ —— ⭐ 原因已查实：");
		sb.AppendLine("   我们的 HID 封装 `HidDeviceWin` **只有** `HidD_SetFeature` / `WriteFile` / `CreateFile`，"
			+ "⛔ **没有 `ReadFile`** ⇒ ⭐ **没有读输入报告的能力** ❌");
		sb.AppendLine("   且 ⭐ 现有 HID 用途**只有键盘灯下发**（⭐ 纯输出通道 ✅）");
		sb.AppendLine("⇒ ⭐ 所以本版**用周期性 WMI Get 回读**做保底 ✅（⭐ 已挂宝龙达的 3 秒定时器 ✅）");
		sb.AppendLine("⭐ 要做 HID 事件需要：⭐ ① 给 `HidDeviceWin` 加 `ReadFile`（⭐ 或走 RawInput ⚠️）· "
			+ "⭐ ② ⚠️ **在真机上确定「哪个设备 / 哪个 collection 会发事件」** ⚠️（⭐ 这一条只能真机才能定 ✅）");
		sb.AppendLine("⚠️ 在真机数据到手之前，⭐ 本项**保持「暂不支持」的如实状态** ✅（⛔ 不写「已支持」 ✅）");
	}
}
