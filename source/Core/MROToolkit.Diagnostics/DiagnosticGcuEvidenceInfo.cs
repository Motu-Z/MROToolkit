using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MROToolkit.Diagnostics;

internal static class DiagnosticGcuEvidenceInfo
{

	// DiagnosticGcuInventoryInfo（与安装日志共用同一份尾部渲染实现，判据只有一份）：
	// 现在是「每文件 ≤64 KB、[GCU 侧日志] 小节合计 ≤512 KB、每文件 ≤400 行」，并新增关键行抽取。

	/// <summary>GCU 安装脚本登记目录（gcu-install-status.json 所在目录）。</summary>
	internal static string ProgramDataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MROToolkit");
	internal static string LegacyProgramDataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "L-Mechrevo");

	internal static string GetInstallStatusPath()
	{
		const string fileName = "gcu-install-status.json";
		string current = Path.Combine(ProgramDataDir, fileName);
		string legacy = Path.Combine(LegacyProgramDataDir, fileName);
		return File.Exists(current) || !File.Exists(legacy) ? current : legacy;
	}

	private const string GcuRegistryKey = "SOFTWARE\\L-Mechrevo";

	/// <summary>旧 base（底座）GCUBridge.exe 大小（精确值）—— 只用来在结论里点名「这是旧底座」。</summary>
	private const long ExpectedBridgeOldBase = 682208L;

	private static IReadOnlyDictionary<string, Dictionary<string, long>>? _baselineByVariant;

	private static string? _baselineLoadError;

	private const string BaselineResourceName = "MROToolkit.gcu-payload-baseline.txt";

	/// <summary>基线里「AiStoneService\」前缀（载荷树里一律带这一层）。</summary>
	private const string BaselineRootPrefix = "AiStoneService\\";

	private static IReadOnlyDictionary<string, Dictionary<string, long>> BaselineByVariant(out string? error)
	{
		error = null;
		if (_baselineByVariant != null || _baselineLoadError != null)
		{
			error = _baselineLoadError;
			return _baselineByVariant ?? new Dictionary<string, Dictionary<string, long>>(StringComparer.OrdinalIgnoreCase);
		}
		Dictionary<string, Dictionary<string, long>> result = new Dictionary<string, Dictionary<string, long>>(StringComparer.OrdinalIgnoreCase);
		try
		{
			using Stream stream = typeof(DiagnosticGcuEvidenceInfo).Assembly.GetManifestResourceStream(BaselineResourceName);
			if (stream == null)
			{
				_baselineLoadError = "内嵌资源 " + BaselineResourceName + " 缺失（打包时漏了 EmbeddedResource）";
				return result;
			}
			using StreamReader reader = new StreamReader(stream, Encoding.UTF8);
			string current = "";
			string line;
			while ((line = reader.ReadLine()) != null)
			{
				string text = line.Trim();
				if (text.Length == 0 || text.StartsWith('#'))
				{
					continue;
				}
				if (text.StartsWith("VAR=", StringComparison.Ordinal))
				{
					int num = text.IndexOf(' ');
					current = ((num > 4) ? text.Substring(4, num - 4) : text.Substring(4)).Trim();
					result[current] = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
					continue;
				}
				if (current.Length == 0)
				{
					continue;
				}
				string[] array = text.Split('\t');
				if (array.Length >= 2 && long.TryParse(array[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long size))
				{
					string text2 = array[1].Trim();
					if (text2.StartsWith(BaselineRootPrefix, StringComparison.OrdinalIgnoreCase))
					{
						text2 = text2.Substring(BaselineRootPrefix.Length);
					}
					result[current][text2] = size;
				}
			}
		}
		catch (Exception ex)
		{
			_baselineLoadError = "内嵌基线解析失败：" + ex.Message;
		}
		_baselineByVariant = result;
		return result;
	}

	private static Dictionary<string, long>? BaselineForVariant(string variant, out string reason)
	{
		reason = "";
		IReadOnlyDictionary<string, Dictionary<string, long>> readOnlyDictionary = BaselineByVariant(out string error);
		if (!string.IsNullOrWhiteSpace(error))
		{
			reason = error;
			return null;
		}
		string text = (variant ?? "").Trim();
		if (text.Length == 0)
		{
			reason = "注册表没有 GcuVariant（旧版安装器未登记）";
			return null;
		}
		if (!readOnlyDictionary.TryGetValue("GCU", out Dictionary<string, long> value))
		{
			reason = "内嵌基线缺 base（payload\\GCU）一档";
			return null;
		}
		Dictionary<string, long> dictionary = new Dictionary<string, long>(value, StringComparer.OrdinalIgnoreCase);
		bool flag = false;
		foreach (string key in readOnlyDictionary.Keys)
		{
			if (key.Equals("GCU", StringComparison.OrdinalIgnoreCase) || !key.Equals(text, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}
			foreach (KeyValuePair<string, long> item in readOnlyDictionary[key])
			{
				dictionary[item.Key] = item.Value;
			}
			flag = true;
		}
		reason = (flag ? ("GcuVariant=" + text + " 的载荷基线") : ("GcuVariant=" + Mask(text) + " 没有对应载荷分档（腰线只叠在 base 上）"));
		return dictionary;
	}

	/// <summary>无 BOM 感知的 UTF-8 读取（日志可能是 GBK，认不出的字节退化成 U+FFFD，仅取尾部不影响判定）。</summary>
	private static readonly UTF8Encoding Utf8Loose = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

	private static readonly Regex GuidLike = new Regex("[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}", RegexOptions.CultureInvariant);
	private static readonly Regex LongHexLike = new Regex("\\b[0-9A-Fa-f]{16,}\\b", RegexOptions.CultureInvariant);
	private static readonly Regex MacLike = new Regex("\\b[0-9A-Fa-f]{2}([-:][0-9A-Fa-f]{2}){5}\\b", RegexOptions.CultureInvariant);
	private static readonly Regex UsersPath = new Regex("(?i)([A-Za-z]:\\\\Users\\\\)([^\\\\\\s\"']+)", RegexOptions.CultureInvariant);

	private static readonly Regex SerialTailInFilename = new Regex(
		"(?<=[_.-])(?=[0-9A-Za-z-]*[A-Za-z])[0-9A-Za-z][0-9A-Za-z-]{5,}(?=\\.(?:icm|icc)\\b)",
		RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

	private static readonly Regex MachineUser = new Regex(
		"(?<![\\p{L}\\p{N}_:$\\\\\\u0001])([\\p{L}\\p{N}_$.-]{2,})\\\\([\\p{L}\\p{N}_.$-]{2,})",
		RegexOptions.CultureInvariant);

	private static readonly Regex ProtectedPathToken = new Regex(
		"(?i)(Program Files|ProgramData|ControlCenter|Windows|System32|SysWOW64|Users|AppData|MROToolkit|MechrevoLite|L-Mechrevo|Mechrevo|Microso?ft|NVIDIA|Intel|AMD|PowerShell|PowerShell_ISE|SOFTWARE|HARDWARE|SYSTEM|CurrentControlSet|OEM|GamingCenter)",
		RegexOptions.CultureInvariant);

	private const char MaskSentinel = '\u0001';
	private static readonly Regex SerialLike = new Regex("(?i)(Serial(Number)?|SN|序列号)(\\s*[:=]\\s*|\"\\s*:\\s*\")([A-Za-z0-9]{6,})", RegexOptions.CultureInvariant);
	private static readonly Regex UserNameLine = new Regex("(?i)(user(name)?|登录用户|用户名)(\\s*[:=]\\s*)([^\\s,;]+)", RegexOptions.CultureInvariant);

	public static string Build()
	{
		StringBuilder sb = new StringBuilder();
		AppendInstallStatus(sb);
		AppendKeyFiles(sb);
		AppendItemSupportReadiness(sb);
		AppendBaseLogTail(sb);
		AppendKeyboardManagerFiles(sb);
		return sb.ToString();
	}

	// ================================================================ ① 装后自检结果

	private static void AppendInstallStatus(StringBuilder sb)
	{
		sb.AppendLine("[GCU 装后自检]");
		sb.AppendLine("（只读 %ProgramData%\\MROToolkit\\gcu-install-status.json —— 由 GCU 安装脚本装后自检写入）");
		try
		{
			string path = GetInstallStatusPath();
			if (!File.Exists(path))
			{
				sb.AppendLine("  状态文件: 不存在（未执行过装后自检或旧版本安装）");
				sb.AppendLine("  期望路径: " + Mask(path));
				sb.AppendLine();
				return;
			}
			FileInfo info = new FileInfo(path);
			sb.AppendLine($"  状态文件: 存在（{Mask(path)}；{info.Length} 字节；mtime={info.LastWriteTime:yyyy-MM-dd HH:mm:ss}）");
			string text;
			try
			{
				text = ReadWholeText(path, 65536);
			}
			catch (Exception ex)
			{
				sb.AppendLine("  内容: 该项读取失败（" + ex.Message + "）");
				sb.AppendLine();
				return;
			}
			string status;
			string reason;
			string updated;
			List<string> checks;
			if (TryParseStatusJson(text, out status, out reason, out updated, out checks))
			{
				sb.AppendLine("  Status    = " + Or(status));
				sb.AppendLine("  Reason    = " + Or(reason));
				sb.AppendLine("  UpdatedUtc= " + Or(updated));
				sb.AppendLine($"  Checks    = 共 {checks.Count} 项" + ((checks.Count == 0) ? "（数组为空）" : "："));
				foreach (string check in checks)
				{
					sb.AppendLine("    - " + check);
				}
			}
			else
			{
				sb.AppendLine("  内容: JSON 解析失败（下面给出原文前 1200 字符，供人工判读）");
				sb.AppendLine("  ---8<---");
				foreach (string line in text.Substring(0, Math.Min(text.Length, 1200)).Split('\n'))
				{
					sb.AppendLine("  " + Mask(line.TrimEnd('\r')));
				}
				sb.AppendLine("  --->8---");
			}

			sb.AppendLine($"  原文全文（{text.Length} 字符，已打码）：");
			sb.AppendLine("  ---8<--- 全文开始");
			int lineNo = 0;
			foreach (string rawLine in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
			{
				lineNo++;
				sb.AppendLine("  " + lineNo.ToString("D3") + "| " + Mask(rawLine));
			}
			sb.AppendLine("  --->8--- 全文结束");
		}
		catch (Exception ex2)
		{
			sb.AppendLine("  该项读取失败（" + ex2.Message + "）");
		}
		sb.AppendLine();
	}

	/// <summary>
	/// 极简 JSON 读取：只认安装脚本实际写出的有序结构
	/// {Status,Reason,UpdatedUtc,Checks:[{Name,Ok,Detail}]}；不引第三方库、不猜键名。
	/// </summary>
	private static bool TryParseStatusJson(string text, out string status, out string reason, out string updated, out List<string> checks)
	{
		status = "";
		reason = "";
		updated = "";
		checks = new List<string>();
		if (string.IsNullOrWhiteSpace(text))
		{
			return false;
		}
		status = JsonString(text, "Status");
		reason = JsonString(text, "Reason");
		updated = JsonString(text, "UpdatedUtc");
		foreach (Match match in Regex.Matches(text, "\\{[^{}]*\\}", RegexOptions.CultureInvariant))
		{
			string body = match.Value;
			string name = JsonString(body, "Name");
			if (string.IsNullOrWhiteSpace(name))
			{
				continue;
			}
			string ok = JsonRaw(body, "Ok");
			string detail = JsonString(body, "Detail");
			checks.Add($"Name={name}  Ok={Or(ok)}  Detail=\"{Truncate(Mask(detail), 220)}\"");
		}
		return !string.IsNullOrWhiteSpace(status) || checks.Count > 0;
	}

	private static string JsonString(string text, string key)
	{
		Match match = Regex.Match(text, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.CultureInvariant);
		if (!match.Success)
		{
			return "";
		}
		return Regex.Unescape(match.Groups[1].Value);
	}

	private static string JsonRaw(string text, string key)
	{
		Match match = Regex.Match(text, "\"" + Regex.Escape(key) + "\"\\s*:\\s*([^,}\\r\\n]+)", RegexOptions.CultureInvariant);
		if (!match.Success)
		{
			return "";
		}
		return match.Groups[1].Value.Trim().Trim('"');
	}

	private static void AppendKeyFiles(StringBuilder sb)
	{
		sb.AppendLine("[GCU 关键文件（大小 + SHA256 前 16 位 + FileVersion）]");
		string root = null;
		string rootReason;
		try
		{
			root = ResolveGcuRoot(out rootReason);
		}
		catch (Exception ex)
		{
			rootReason = "该项读取失败（" + ex.Message + "）";
		}
		if (string.IsNullOrWhiteSpace(root))
		{
			sb.AppendLine("  底座目录: 取不到（" + Or(rootReason) + "）");
			sb.AppendLine();
			return;
		}
		sb.AppendLine("  底座目录: " + Mask(root) + "（" + Or(rootReason) + "）");
		sb.AppendLine("  注册表登记: GcuVariant / GcuServiceDir / GcuServiceExe 见「配置与注册表」一节第 ③ 小节（此处不重复）。");

		//   A) <root>\AiStoneService\GCUBridge.exe + <root>\AiStoneService\MyControlCenter\…
		//   B) <root>\GCUBridge.exe          + <root>\MyControlCenter\…（注册表 GcuServiceExe 指到的就是 AiStoneService 这一层）
		bool nested = File.Exists(Path.Combine(root, "AiStoneService\\GCUBridge.exe")) || !File.Exists(Path.Combine(root, "GCUBridge.exe"));
		string prefix = (nested ? "AiStoneService\\" : "");
		sb.AppendLine("  布局判定: " + (nested ? "A（<root>\\AiStoneService\\…）" : "B（GCUBridge.exe 与 MyControlCenter 直接位于 <root>）"));

		ReadRegistryStrings(out string _, out string variant, out string variantError);
		if (!string.IsNullOrWhiteSpace(variantError))
		{
			sb.AppendLine("  变体登记: GcuVariant 读取失败（" + variantError + "）");
		}
		Dictionary<string, long> baseline = BaselineForVariant(variant, out string baselineReason);
		string[] leaves;
		if (baseline != null)
		{
			sb.AppendLine($"  落地基线: {baselineReason}（{baseline.Count} 个相对路径；与实际落盘集合比对，内容不逐字节比对）");
			leaves = baseline.Keys.ToArray();
			Array.Sort(leaves, StringComparer.OrdinalIgnoreCase);
		}
		else
		{

			sb.AppendLine("  落地基线: 该变体无落地基线，跳过判定（" + (string.IsNullOrWhiteSpace(variant) ? "注册表没有 GcuVariant" : "GcuVariant=" + Mask(variant)) + "）");
			if (!string.IsNullOrWhiteSpace(baselineReason))
			{
				sb.AppendLine("    基线说明: " + baselineReason);
			}
			leaves = KeyLeavesForDisplay(root, prefix);
			sb.AppendLine($"  （下面只列 {leaves.Length} 个常见键文件的存在性/大小/版本，供人工判断，不做「是否落地」结论。）");
		}
		int missing = 0;
		int matched = 0;
		int sizeMismatch = 0;
		int mutable = 0;
		int total = 0;
		foreach (string leaf in leaves)
		{
			string relative = prefix + leaf;
			string full = Path.Combine(root, relative);
			bool flag = baseline != null && IsRuntimeMutable(leaf);
			if (baseline != null && !flag)
			{
				total++;
			}
			sb.AppendLine("  " + ((nested || leaf.IndexOf('\\') < 0) ? relative : leaf));
			try
			{
				if (!File.Exists(full))
				{
					sb.AppendLine("    缺失");
					missing++;
					continue;
				}
				FileInfo info = new FileInfo(full);
				long expectedSize;
				if (baseline != null && baseline.TryGetValue(leaf, out expectedSize))
				{
					if (flag)
					{

						// 否则「装完正常用几天」的机器必然报一堆「大小不符」= 新的误报。
						mutable++;
						sb.AppendLine($"    （运行期可变，不计入落地判定）现值 {info.Length} 字节 / 出厂 {expectedSize} 字节");
					}
					else if (info.Length == expectedSize)
					{
						matched++;
					}
					else
					{
						sizeMismatch++;
						sb.AppendLine($"    ⚠️ 大小与原版基线不一致：实际 {info.Length} 字节 / 基线 {expectedSize} 字节");
					}
				}
				string version = "(无版本信息)";
				try
				{
					System.Diagnostics.FileVersionInfo vi = System.Diagnostics.FileVersionInfo.GetVersionInfo(full);
					version = Or(vi.FileVersion ?? vi.ProductVersion);
				}
				catch (Exception ex)
				{
					version = "该项读取失败（" + ex.Message + "）";
				}
				string hash = "(哈希计算失败)";
				try
				{
					hash = ShortSha256(full);
				}
				catch (Exception ex2)
				{
					hash = "(哈希计算失败：" + ex2.Message + ")";
				}
				sb.AppendLine($"    大小={info.Length} 字节  SHA256前16位={hash}  FileVersion={version}");
			}
			catch (Exception ex3)
			{
				sb.AppendLine("    该项读取失败（" + ex3.Message + "）");
			}
		}
		AppendLandedVerdict(sb, root, variant, baseline, matched, missing, sizeMismatch, leaves.Length);
		sb.AppendLine();
	}

	private static bool IsRuntimeMutable(string relPath)
	{
		return relPath.StartsWith("MyControlCenter\\UserPofiles\\", StringComparison.OrdinalIgnoreCase)
			|| relPath.StartsWith("MyControlCenter\\UserFanTables\\", StringComparison.OrdinalIgnoreCase)
			|| relPath.Equals("MyControlCenter\\LiquidHWOC\\LiquidHWOC.json", StringComparison.OrdinalIgnoreCase);
	}

	private static string[] KeyLeavesForDisplay(string root, string prefix)
	{
		List<string> list = new List<string>();
		if (BaselineByVariant(out string _).TryGetValue("GCU", out Dictionary<string, long> value))
		{
			string[] array = value.Keys.ToArray();
			Array.Sort(array, StringComparer.OrdinalIgnoreCase);
			foreach (string text in array)
			{
				if (list.Count >= 20)
				{
					break;
				}
				if (File.Exists(Path.Combine(root, prefix + text)))
				{
					list.Add(text);
				}
			}
		}
		if (list.Count == 0)
		{
			list.Add("GCUBridge.exe");
			list.Add("MyControlCenter\\GCUService.exe");
			list.Add("MyControlCenter\\GPUInfoDLL.dll");
			list.Add("MyControlCenter\\NVControlSetting.dll");
			list.Add("MyControlCenter\\AppSettings\\GamingMonitor.json");
		}
		return list.ToArray();
	}

	private static void AppendLandedVerdict(StringBuilder sb, string root, string variant, Dictionary<string, long>? baseline, int matched, int missing, int sizeMismatch, int total)
	{
		try
		{
			string bridge = Path.Combine(root, "AiStoneService\\GCUBridge.exe");
			if (!File.Exists(bridge))
			{
				bridge = Path.Combine(root, "GCUBridge.exe");
			}
			string gamingMonitor = Path.Combine(root, "AiStoneService\\MyControlCenter\\AppSettings\\GamingMonitor.json");
			if (!File.Exists(gamingMonitor))
			{
				gamingMonitor = Path.Combine(root, "MyControlCenter\\AppSettings\\GamingMonitor.json");
			}
			long bridgeSize = File.Exists(bridge) ? new FileInfo(bridge).Length : -1L;
			long jsonSize = File.Exists(gamingMonitor) ? new FileInfo(gamingMonitor).Length : -1L;
			string text = (string.IsNullOrWhiteSpace(variant) ? "(未登记)" : Mask(variant));
			if (baseline == null)
			{
				sb.AppendLine($"  [载荷落地] GcuVariant={text} ⇒ 该变体无落地基线，跳过判定（不比对、不报「疑似未装」）。");
				sb.AppendLine((bridgeSize < 0) ? "  [载荷落地] GCUBridge.exe 缺失" : $"  [载荷落地] GCUBridge.exe 实际 {bridgeSize} 字节（仅现状，无基线可比）");
				sb.AppendLine((jsonSize < 0) ? "  [载荷落地] GamingMonitor.json 缺失" : $"  [载荷落地] GamingMonitor.json 实际 {jsonSize} 字节（仅现状，无基线可比）");
				AppendRegistryExpectation(sb);
				return;
			}
			sb.AppendLine($"  [载荷落地] GcuVariant={text} 按本变体基线逐个大小比对：{matched}/{total} 与原版一致，缺失 {missing}，大小不符 {sizeMismatch}"
				+ ((matched == total) ? $" ⇒ {total} 个文件大小全对（内容未逐字节比对）" : ""));
			string verdict;
			if (bridgeSize < 0)
			{
				verdict = "[载荷落地] GCUBridge 缺失 ⇒ 无法判定";
			}
			else
			{
				long value;
				if (baseline.TryGetValue("GCUBridge.exe", out value) && bridgeSize == value)
				{
					verdict = $"[载荷落地] 疑似已装（GCUBridge 与本变体基线一致，{bridgeSize} 字节）";
				}
				else if (bridgeSize == ExpectedBridgeOldBase)
				{
					verdict = (baseline.TryGetValue("GCUBridge.exe", out value)
						? $"[载荷落地] 疑似未装（GCUBridge 为旧 base 版 {ExpectedBridgeOldBase} 字节，本变体基线为 {value} 字节）"
						: $"[载荷落地] 疑似未装（GCUBridge 为旧 base 版 {ExpectedBridgeOldBase} 字节，本变体基线里没有 GCUBridge.exe）");
				}
				else
				{
					verdict = (baseline.TryGetValue("GCUBridge.exe", out value)
						? $"[载荷落地] 疑似未装（GCUBridge 为 {bridgeSize} 字节，本变体基线为 {value} 字节）"
						: $"[载荷落地] 疑似未装（GCUBridge 为 {bridgeSize} 字节，本变体基线里没有 GCUBridge.exe）");
				}
			}
			sb.AppendLine("  " + verdict);
			if (baseline.TryGetValue("MyControlCenter\\AppSettings\\GamingMonitor.json", out long value2))
			{
				sb.AppendLine("  [载荷落地] GamingMonitor.json " + JsonSizeText(jsonSize, value2) + $"（本变体基线为 {value2} 字节）");
			}
			else
			{
				sb.AppendLine((jsonSize < 0) ? "  [载荷落地] GamingMonitor.json 缺失（本变体基线里没有这个文件）" : $"  [载荷落地] GamingMonitor.json 实际 {jsonSize} 字节（本变体基线里没有这个文件）");
			}
			AppendRegistryExpectation(sb);
		}
		catch (Exception ex)
		{
			sb.AppendLine("  [载荷落地] 该项读取失败（" + ex.Message + "）");
		}
	}

	/// <summary>注册表里安装器登记的期望值（GcuVariant / GcuPayloadSha256）——与落地判定分开，两处共用。</summary>
	private static void AppendRegistryExpectation(StringBuilder sb)
	{
		ReadRegistryStrings(out string registryHash, out string registryVariant, out string registryError);
		if (!string.IsNullOrWhiteSpace(registryError))
		{
			sb.AppendLine("  注册表期望值: 该项读取失败（" + registryError + "）");
			return;
		}
		if (string.IsNullOrWhiteSpace(registryHash))
		{
			sb.AppendLine("  注册表期望值: HKLM\\SOFTWARE\\L-Mechrevo\\GcuPayloadSha256 不存在（旧版安装器未登记）");
			return;
		}
		string shortHash = (registryHash.Length > 16) ? (registryHash.Substring(0, 16) + "…") : registryHash;
		sb.AppendLine($"  注册表期望值: GcuPayloadSha256={shortHash} GcuVariant={Or(registryVariant)}");
		sb.AppendLine("    ⇒ 注意：该值是安装器登记的**整份载荷清单哈希（全部文件）**，不是单个 GCUBridge.exe 的哈希，"
			+ "所以它与下面单个文件的 SHA256 前 16 位**天然不会相等**；逐个文件的比对见 tools\\诊断-GCU连不上.ps1 第 ⑤ 节。");
	}

	private static string JsonSizeText(long size, long expected)
	{
		if (size < 0)
		{
			return "缺失";
		}
		if (size == expected)
		{
			return $"={size} 字节（与基线一致）";
		}
		return $"={size} 字节（与基线 {expected} 字节不一致）";
	}

	private static void ReadRegistryStrings(out string payloadSha256, out string variant, out string error)
	{
		payloadSha256 = "";
		variant = "";
		error = null;
		try
		{
			using RegistryKey key = Registry.LocalMachine.OpenSubKey(GcuRegistryKey);
			if (key == null)
			{
				error = "键 HKLM\\" + GcuRegistryKey + " 不存在";
				return;
			}
			payloadSha256 = (key.GetValue("GcuPayloadSha256") as string)?.Trim() ?? "";
			variant = (key.GetValue("GcuVariant") as string)?.Trim() ?? "";
		}
		catch (Exception ex)
		{
			error = ex.Message;
		}
	}

	internal static string ResolveGcuRoot(out string reason)
	{
		reason = "";
		string serviceExe = "";
		string serviceDir = "";
		try
		{
			using RegistryKey key = Registry.LocalMachine.OpenSubKey(GcuRegistryKey);
			if (key != null)
			{
				serviceExe = (key.GetValue("GcuServiceExe") as string)?.Trim().Trim('"') ?? "";
				serviceDir = (key.GetValue("GcuServiceDir") as string)?.Trim().Trim('"') ?? "";
			}
		}
		catch (Exception ex)
		{
			reason = "注册表读取失败（" + ex.Message + "），";
		}
		List<string> roots = new List<string>();
		AddRoot(roots, AppContext.BaseDirectory);
		string serviceExeDir = null;
		if (serviceExe.Length > 0 && Path.IsPathRooted(serviceExe))
		{
			try
			{
				serviceExeDir = Path.GetDirectoryName(serviceExe);
			}
			catch (Exception ex2)
			{
				reason += "GcuServiceExe 推导失败（" + ex2.Message + "），";
			}
		}
		else if (serviceExe.Length > 0)
		{
			reason += "GcuServiceExe 不是绝对路径（" + Mask(serviceExe) + "），";
		}
		else
		{
			reason += "注册表无 GcuServiceExe，";
		}
		if (!string.IsNullOrWhiteSpace(serviceExeDir))
		{
			// 先试父目录：GcuServiceExe 指向 …\AiStoneService\GCUBridge.exe 时，底座根目录是 AiStoneService 的父目录。
			AddRoot(roots, ParentDir(serviceExeDir));
			AddRoot(roots, serviceExeDir.TrimEnd('\\'));
		}
		if (serviceDir.Length > 0)
		{
			if (Path.IsPathRooted(serviceDir))
			{
				AddRoot(roots, serviceDir.TrimEnd('\\'));
				AddRoot(roots, ParentDir(serviceDir));
			}
			else
			{
				string leaf = serviceDir.Trim('\\');
				string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
				foreach (string appFolder in new[] { "MROToolkit", "L-Mechrevo" })
				{
					string installedRoot = Path.Combine(programFiles, appFolder, "GCU");
					AddRoot(roots, Path.Combine(installedRoot, leaf));
					AddRoot(roots, installedRoot);
				}
				reason += $"GcuServiceDir=\"{Mask(serviceDir)}\" 只是子目录名（非绝对路径），";
			}
		}
		else
		{
			reason += "注册表无 GcuServiceDir，";
		}
		foreach (string root in roots)
		{
			string probe = Path.Combine(root, "MyControlCenter\\GCUService.exe");
			if (File.Exists(probe))
			{
				reason += "且该目录下有 MyControlCenter\\GCUService.exe ⇒ 采用";
				return root;
			}
		}
		foreach (string root2 in roots)
		{
			if (File.Exists(Path.Combine(root2, "GCUBridge.exe")))
			{
				reason += "且该目录下有 GCUBridge.exe（无 MyControlCenter 子目录：40A 覆盖层疑似未落地）⇒ 采用";
				return root2;
			}
		}
		if (roots.Count > 0)
		{
			reason += "但候选目录下都没有 MyControlCenter\\GCUService.exe / GCUBridge.exe ⇒ 按首个候选列出（下面各项会显示「缺失」）";
			return roots[0];
		}
		reason += "没有任何候选目录 ⇒ 底座目录取不到";
		return null;
	}

	internal static class SensitiveValues
	{
		private static readonly object Lock = new object();

		private static readonly List<KeyValuePair<string, string>> Items = new List<KeyValuePair<string, string>>();

		/// <summary>登记一个裸值。<paramref name="label"/> 是给自检报告看的说明（例如「真实主机名（%COMPUTERNAME%）」）。</summary>
		internal static void Register(string? value, string label)
		{
			if (string.IsNullOrWhiteSpace(value))
			{
				return;
			}
			string text = value.Trim();
			if (text.Length < 2)
			{
				return;
			}

			// 是【面板信息】而不是标识：不登记 ⇒ 既不打码、也不进「序列号裸值」自检。

			// 旧判据把它当 EDID 序列号登记 ⇒ 自检误报「疑似漏打码」。判据见 <see cref="PanelIdentifiers"/>。
			if (PanelIdentifiers.IsPanelNumber(text))
			{
				return;
			}
			lock (Lock)
			{
				foreach (KeyValuePair<string, string> item in Items)
				{
					if (string.Equals(item.Key, text, StringComparison.OrdinalIgnoreCase))
					{
						return;
					}
				}
				Items.Add(new KeyValuePair<string, string>(text, label));
			}
		}

		internal static List<KeyValuePair<string, string>> Snapshot()
		{
			lock (Lock)
			{
				return new List<KeyValuePair<string, string>>(Items);
			}
		}

		internal static bool IsUsableToken(string value)
		{
			if (string.IsNullOrWhiteSpace(value))
			{
				return false;
			}
			string text = value.Trim();
			if (text.Length < 4 || text.IndexOf('\\') >= 0 || text.IndexOf('/') >= 0)
			{
				return false;
			}
			bool flag = false;
			bool flag2 = false;
			int num = 0;
			bool flag3 = false;
			foreach (char c in text)
			{
				if (char.IsDigit(c))
				{
					flag3 = true;
				}
				else if (char.IsLetter(c))
				{
					if (char.IsUpper(c))
					{
						num++;
					}
					else
					{
						flag2 = true;
					}
				}
			}
			flag = text.Any(char.IsLetter);
			return (flag && flag3) || (flag && flag2 && num >= 2);
		}
	}

	internal static class PanelIdentifiers
	{
		/// <summary>面板号总长：3 字母厂 + 4 位十六进制型号（Windows `DISPLAY\&lt;厂&gt;&lt;型号&gt;` 的同一个 PnP id）。</summary>
		private const int PanelNumberLength = 7;

		private static readonly string[] KnownVendors = new string[10] { "BOE", "AUO", "CSO", "LGD", "SDC", "INX", "IVO", "TMX", "EDP", "SHP" };

		/// <summary>行内面板号 token（恰好 7 位：3 字母厂 + 4 位十六进制；前后不得紧邻字母/数字 ⇒ 不会切长串）。</summary>
		private static readonly Regex PanelNumberToken = new Regex(
			"(?<![0-9A-Za-z])(?:BOE|AUO|CSO|LGD|SDC|INX|IVO|TMX|EDP|SHP)[0-9A-Fa-f]{4}(?![0-9A-Za-z])",
			RegexOptions.CultureInvariant);

		/// <summary>「ICC 文件名里的面板号」：`&lt;面板号&gt;[_&lt;后缀&gt;].icm/.icc`（只用于自检报告计数，绝不打码）。</summary>
		private static readonly Regex IccPanelIdentityInLine = new Regex(
			"(?<![0-9A-Za-z])(?:BOE|AUO|CSO|LGD|SDC|INX|IVO|TMX|EDP|SHP)[0-9A-Fa-f]{4}(?=[_.-]?[0-9A-Za-z_.-]{0,64}\\.(?:icm|icc)(?![0-9A-Za-z]))",
			RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

		/// <summary>该 3 字母是不是白名单里的面板厂。</summary>
		internal static bool IsPanelVendor(string token)
		{
			if (string.IsNullOrEmpty(token) || token.Length != 3)
			{
				return false;
			}
			foreach (string vendor in KnownVendors)
			{
				if (string.Equals(vendor, token, StringComparison.OrdinalIgnoreCase))
				{
					return true;
				}
			}
			return false;
		}

		/// <summary>整段是不是一个面板号（厂在白名单 + 型号恰好 4 位十六进制 + 总长恰好 7）。</summary>
		internal static bool IsPanelNumber(string value)
		{
			if (string.IsNullOrWhiteSpace(value))
			{
				return false;
			}
			string text = value.Trim();
			if (text.Length != PanelNumberLength || !IsPanelVendor(text.Substring(0, 3)))
			{
				return false;
			}
			for (int i = 3; i < text.Length; i++)
			{
				char c = text[i];
				bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
				if (!isHex)
				{
					return false;
				}
			}
			return true;
		}

		/// <summary>该行出现几个面板号（只计数，供自检报告写「面板号豁免 N 处」）。</summary>
		internal static int CountPanelNumbers(string line)
		{
			return string.IsNullOrEmpty(line) ? 0 : PanelNumberToken.Matches(line).Count;
		}

		/// <summary>该行是否含「ICC 文件名里的面板号」形态（`&lt;面板号&gt;…​.icm/.icc`）。</summary>
		internal static bool ContainsIccPanelIdentity(string line)
		{
			return !string.IsNullOrEmpty(line) && IccPanelIdentityInLine.IsMatch(line);
		}
	}

	private static void AddRoot(List<string> roots, string path)
	{
		if (string.IsNullOrWhiteSpace(path))
		{
			return;
		}
		string item = path.TrimEnd('\\');
		foreach (string root in roots)
		{
			if (string.Equals(root, item, StringComparison.OrdinalIgnoreCase))
			{
				return;
			}
		}
		roots.Add(item);
	}

	private static string ParentDir(string path)
	{
		try
		{
			return Path.GetDirectoryName(path.TrimEnd('\\'));
		}
		catch
		{
			return null;
		}
	}

	private static string ShortSha256(string path)
	{
		using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
		using SHA256 sha = SHA256.Create();
		byte[] hash = sha.ComputeHash(stream);
		return Convert.ToHexString(hash, 0, 8);
	}

	// ================================================================ ③ ItemSupport 就绪键

	private static void AppendItemSupportReadiness(StringBuilder sb)
	{
		sb.AppendLine("[GCU 就绪键（ItemSupport）]");
		sb.AppendLine("（只读；⚠️ ServiceLoadingReady / PerformanceReady 在故障机上可能整个值不存在 —— 这正是重要线索）");
		string[] paths = new string[3]
		{
			"SOFTWARE\\OEM\\GamingCenter2\\ItemSupport",
			"SOFTWARE\\OEM\\GamingCenter\\ItemSupport",
			"SOFTWARE\\OEM\\ControlCenter\\ItemSupport"
		};
		string[] names = new string[3] { "ServiceReady", "ServiceLoadingReady", "PerformanceReady" };
		try
		{
			using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
			foreach (string path in paths)
			{
				try
				{
					using RegistryKey key = baseKey.OpenSubKey(path);
					if (key == null)
					{
						sb.AppendLine($"  HKLM\\{path}：键不存在");
						continue;
					}
					List<string> parts = new List<string>();
					foreach (string name in names)
					{
						try
						{
							object value = key.GetValue(name, null);
							if (value == null)
							{
								parts.Add(name + "=不存在");
							}
							else
							{
								parts.Add(name + "=" + FormatRegValue(value));
							}
						}
						catch (Exception ex)
						{
							parts.Add(name + "=该项读取失败（" + ex.Message + "）");
						}
					}
					sb.AppendLine($"  HKLM\\{path}：" + string.Join("  ", parts));
				}
				catch (Exception ex2)
				{
					sb.AppendLine($"  HKLM\\{path}：该项读取失败（{ex2.Message}）");
				}
			}
		}
		catch (Exception ex3)
		{
			sb.AppendLine("  该项读取失败（" + ex3.Message + "）");
		}
		sb.AppendLine();
	}

	private static string FormatRegValue(object value)
	{
		if (value is int num)
		{
			return $"0x{num:X} ({num})";
		}
		if (value is byte[] bytes)
		{
			return "0x" + Convert.ToHexString(bytes, 0, Math.Min(bytes.Length, 16));
		}
		return value.ToString() ?? "(空)";
	}

	// ================================================================ ④ GCU 侧日志（ControlCenter / MyControlCenter）

	private static void AppendBaseLogTail(StringBuilder sb)
	{
		sb.AppendLine("[GCU 侧日志（ControlCenter / MyControlCenter）]");
		sb.AppendLine("（⚠️ 原厂/GCU 侧日志，不是我们自己的 log.txt；先列清单再取尾部：每文件 ≤ "
			+ DiagnosticGcuInventoryInfo.TailBytesPerFile / 1024 + " KB，本小节所有文件尾部合计 ≤ "
			+ DiagnosticGcuInventoryInfo.ControlCenterBudgetBytes / 1024 + " KB，超出会写明截断/丢弃了多少；"
			+ "路径/用户名/机器名/序列号/MAC 已打码。⚠️ 关键行（LM_Manager/LM_Init/RGBKB/solution/UNKNOWN/Keyboard/"
			+ "Subscribe/SUBACK/Mqtt/Error/Exception）会额外单独贴原文行 —— 30 系 solution=UNKNOWN、桥不回 SUBACK 这类问题看它。）");
		int budget = DiagnosticGcuInventoryInfo.ControlCenterBudgetBytes;
		int num = 0;
		try
		{
			num += DiagnosticGcuInventoryInfo.AppendDirectoryLogs(sb, @"C:\ProgramData\ControlCenter", "*.log", recursive: false, ref budget);
		}
		catch (Exception ex)
		{
			sb.AppendLine("    · 目录: C:\\ProgramData\\ControlCenter —— 该项读取失败（" + ex.Message + "）");
		}
		try
		{
			num += DiagnosticGcuInventoryInfo.AppendDirectoryLogs(sb, @"C:\ProgramData\ControlCenter\installLog", "*.log", recursive: false, ref budget);
		}
		catch (Exception ex2)
		{
			sb.AppendLine("    · 目录: C:\\ProgramData\\ControlCenter\\installLog —— 该项读取失败（" + ex2.Message + "）");
		}
		try
		{
			DiagnosticGcuInventoryInfo.AppendSingleLog(sb, @"C:\MyControlCenter.log", ref budget);
		}
		catch (Exception ex3)
		{
			sb.AppendLine("    · 文件: C:\\MyControlCenter.log —— 该项读取失败（" + ex3.Message + "）");
		}

		// 200 字节的 Application_Startup 日志 ⇒ 真日志既不在这 3 条路径、也不在安装根下，属于**采集缺口**。
		// 所以下面再按「可发现」的方式扫一遍：底座根 + 安装根 + %ProgramData%，递归找近 24 小时的 *.log。

		AppendLogPathDiscovery(sb, ref budget);
		if (num == 0)
		{
			sb.AppendLine("  ⇒ 小结: C:\\ProgramData\\ControlCenter\\*.log（含 installLog）与 C:\\MyControlCenter.log **全部不存在**"
				+ "（本机机器上若有官方控制台/GCU，这两处通常会有日志；本机没有就是「本机无此目录/文件」；"
				+ "⚠️ 这只是「3 条优先路径」的结论，真日志在哪见下面「[GCU 日志路径发现]」。—— 30 系实测就是这 3 条全不中、日志另在他处）。");
		}
		else
		{
			sb.AppendLine($"  ⇒ 小结: 命中 {num} 个 ControlCenter 侧 *.log 文件；尾部合计 {DiagnosticGcuInventoryInfo.ControlCenterBudgetBytes - budget} 字节 / 上限 {DiagnosticGcuInventoryInfo.ControlCenterBudgetBytes} 字节。");
		}
		sb.AppendLine();
	}

	/// <summary>路径发现：最大递归深度（根算第 0 层）。</summary>
	private const int DiscoverMaxDepth = 6;

	/// <summary>路径发现：最多访问的目录数（防超大目录树）。</summary>
	private const int DiscoverMaxDirs = 4000;

	/// <summary>路径发现：最多收集的 *.log 文件数（超出只报数）。</summary>
	private const int DiscoverMaxFiles = 300;

	private const int DiscoverListCap = 40;

	/// <summary>路径发现：清单里最多列出多少个「近 24 小时」命中（优先列这些）。</summary>
	private const int DiscoverRecentCap = 20;

	/// <summary>路径发现：单个日志文件路径+大小+mtime 的字符上限（防超长行）。</summary>
	private const int DiscoverMaxLineChars = 300;

	private static void AppendLogPathDiscovery(StringBuilder sb, ref int budget)
	{
		sb.AppendLine("  [GCU 日志路径发现]（⚠️ 只列路径/大小/mtime，**不读内容**；内容由上面 3 条优先路径负责）");
		try
		{
			List<string> list = new List<string>();
			int num = Directory.Exists(@"C:\ProgramData") ? 4 : 3;
			sb.AppendLine($"    搜索范围: 底座根 + 安装根（底座根的上级）+ GCU 服务目录 + %ProgramData%\\（最多 {num} 个根）");
			sb.AppendLine($"    上限: 深度 ≤ {DiscoverMaxDepth} 层 · 目录 ≤ {DiscoverMaxDirs} 个 · *.log 文件 ≤ {DiscoverMaxFiles} 个 · 清单 ≤ {DiscoverListCap} 条；不跟随目录联接（junction/symlink）");
			string text = null;
			string reason;
			try
			{
				text = ResolveGcuRoot(out reason);
			}
			catch (Exception ex)
			{
				reason = "该项读取失败（" + ex.Message + "）";
			}
			if (!string.IsNullOrWhiteSpace(text))
			{
				AddRoot(list, text);
				try
				{
					AddRoot(list, Path.GetDirectoryName(text.TrimEnd('\\')));
				}
				catch
				{
				}
			}
			else
			{
				sb.AppendLine("    ⚠️ 底座根取不到（" + Or(reason) + "）⇒ 只扫 %ProgramData%\\ 一处；安装根也没法定。");
			}
			try
			{
				using RegistryKey registryKey = Registry.LocalMachine.OpenSubKey(GcuRegistryKey);
				string text2 = (registryKey?.GetValue("GcuServiceDir") as string)?.Trim().Trim('"') ?? "";
				if (text2.Length > 0 && Path.IsPathRooted(text2))
				{
					AddRoot(list, text2.TrimEnd('\\'));
				}
			}
			catch
			{
			}
			AddRoot(list, @"C:\ProgramData");
			int num2 = 0;
			int num3 = 0;
			long num4 = 0L;
			int num5 = 0;
			List<string> notes = new List<string>();
			List<KeyValuePair<DateTime, string>> list2 = new List<KeyValuePair<DateTime, string>>();
			DateTime dateTime = DateTime.Now.AddHours(-24.0);
			foreach (string item in list)
			{
				if (!Directory.Exists(item))
				{
					sb.AppendLine("    · 根: " + Mask(item) + " —— 不存在");
					continue;
				}
				sb.AppendLine("    · 根: " + Mask(item) + "（含子目录）");
				int num6 = 0;
				DiscoverLogs(item, 0, list2, notes, ref num2, ref num3, ref num4, ref num6, dateTime);
				num5 += num6;
			}
			list2.Sort((KeyValuePair<DateTime, string> a, KeyValuePair<DateTime, string> b) => b.Key.CompareTo(a.Key));
			sb.AppendLine($"    命中: 共 {list2.Count} 个 *.log（近 24 小时 {num5} 个，取尾部 {Math.Min(list2.Count, DiscoverListCap)} 个按 mtime 新→旧列出）；体积合计 {num4 / 1024} KB");
			if (list2.Count == 0)
			{
				sb.AppendLine("      （一个都没有 —— 那就是「这几种根下确实没有 *.log」，不是「本机无日志能力」。）");
			}
			else
			{
				int num7 = 0;
				foreach (KeyValuePair<DateTime, string> item2 in list2.Take(DiscoverListCap))
				{
					num7++;
					bool flag = item2.Key >= dateTime;
					sb.AppendLine($"      {num7}. {(flag ? "[近24h] " : "")}{Truncate(Mask(item2.Value), DiscoverMaxLineChars)}  mtime={item2.Key:yyyy-MM-dd HH:mm:ss}");
					if (budget > 0)
					{
						budget = Math.Max(0, budget - Math.Min(budget, item2.Value.Length + 80));
					}
				}
				if (list2.Count > DiscoverListCap)
				{
					sb.AppendLine($"      …另有 {list2.Count - DiscoverListCap} 个未列出（清单上限 {DiscoverListCap} 条）。");
				}
			}
			sb.AppendLine($"    规模: 访问目录 {num3} 个（上限 {DiscoverMaxDirs}）· 收集 *.log {num2} 个（上限 {DiscoverMaxFiles}）");
			if (notes.Count == 0)
			{
				sb.AppendLine("    超限跳过: 无（没有因上限而跳过的目录/文件）");
			}
			else
			{
				sb.AppendLine("    ⚠️ 因超限而跳过（未列出，避免成本失控）：");
				foreach (string item3 in notes)
				{
					sb.AppendLine("      - " + item3);
				}
			}
		}
		catch (Exception ex2)
		{
			sb.AppendLine("    该项读取失败（" + ex2.Message + "）");
		}
	}

	/// <summary>KeyboardManager 两文件：单个文件最多贴多少字符的原文（它们很小，全文贴足够）。</summary>
	private const int KeyManagerFileMaxChars = 4096;

	private static void AppendKeyboardManagerFiles(StringBuilder sb)
	{
		sb.AppendLine("[GCU 键盘灯效文件（KeyboardManager）]");
		sb.AppendLine("（⚠️ 只读 + 打码后**贴全文**：这两个文件都很小，是「30 系灯效解」的强候选；"
			+ "文件名/路径已打码，内容里的序列号/长十六进制/用户名也过同一套打码。⚠️ 不存在就写明「不存在」。）");
		string text = null;
		try
		{
			text = ResolveGcuRoot(out string _);
		}
		catch (Exception ex)
		{
			sb.AppendLine("  底座根: 取不到（" + ex.Message + "）⇒ 两个文件都无法定位");
			sb.AppendLine();
			return;
		}
		if (string.IsNullOrWhiteSpace(text))
		{
			sb.AppendLine("  底座根: 取不到 ⇒ 两个文件都无法定位");
			sb.AppendLine();
			return;
		}
		string[] array = new string[2] { "MyControlCenter\\AppSettings\\KeyboardManager.json", "MyControlCenter\\KeyboardManager\\settings.json" };
		foreach (string text2 in array)
		{
			string text3 = null;
			string[] array2 = new string[2]
			{
				Path.Combine(text, "AiStoneService\\" + text2),
				Path.Combine(text, text2)
			};
			foreach (string text4 in array2)
			{
				try
				{
					if (File.Exists(text4))
					{
						text3 = text4;
						break;
					}
				}
				catch (Exception ex2)
				{
					sb.AppendLine("  " + text2 + " —— 该项读取失败（" + ex2.Message + "）");
				}
			}
			sb.AppendLine("  " + text2);
			if (text3 == null)
			{
				sb.AppendLine("    不存在（两个候选路径都没有：AiStoneService\\ 下与底座根下）—— 该机型可能没有这个文件");
				continue;
			}
			try
			{
				FileInfo fileInfo = new FileInfo(text3);
				sb.AppendLine($"    实际路径: {Mask(text3)}");
				sb.AppendLine($"    大小={fileInfo.Length} 字节  mtime={fileInfo.LastWriteTime:yyyy-MM-dd HH:mm:ss}（安装后被 GCU 运行期改写的话，mtime 会晚于安装时间）");
				string text5 = ReadWholeText(text3, KeyManagerFileMaxChars * 4);
				sb.AppendLine("    内容（全文，已打码）：");
				foreach (string item in Mask(text5).Replace("\r\n", "\n").Split('\n'))
				{
					sb.AppendLine("      " + Truncate(item, 400));
				}
				if (fileInfo.Length > KeyManagerFileMaxChars * 4)
				{
					sb.AppendLine($"    ⚠️ 只贴了前 {KeyManagerFileMaxChars * 4} 字节（原文件 {fileInfo.Length} 字节）—— 这两个文件正常只有几十~几百字节，出现这种情况请把大小报给开发者。");
				}
			}
			catch (Exception ex3)
			{
				sb.AppendLine("    该项读取失败（" + ex3.Message + "）");
			}
		}
		sb.AppendLine();
	}

	/// <summary>截断说明去重收集（与 <see cref="DiagnosticGcuInventoryInfo"/> 同一判据：最多 8 条、不重复）。</summary>
	private static void AddNote(List<string> notes, string note)
	{
		if (notes.Count < 8 && !notes.Contains(note))
		{
			notes.Add(note);
		}
	}

	/// <summary>递归收集 *.log（只 stat，不读内容）。超出上限的目录/文件写进 notes，绝不静默。</summary>
	private static void DiscoverLogs(string dir, int depth, List<KeyValuePair<DateTime, string>> files, List<string> notes, ref int found, ref int dirs, ref long bytes, ref int recent, DateTime since)
	{
		if (depth > DiscoverMaxDepth || dirs >= DiscoverMaxDirs || found >= DiscoverMaxFiles)
		{
			AddNote(notes, $"「{Mask(dir)}」未展开（深度 > {DiscoverMaxDepth} 或目录/文件数已达上限）");
			return;
		}
		DirectoryInfo directoryInfo;
		try
		{
			directoryInfo = new DirectoryInfo(dir);
			directoryInfo.GetFiles("*.log");
		}
		catch (Exception ex)
		{
			AddNote(notes, $"「{Mask(dir)}」读取失败（{ex.Message}）");
			return;
		}
		dirs++;
		try
		{
			foreach (FileInfo item in directoryInfo.GetFiles("*.log"))
			{
				if (found >= DiscoverMaxFiles)
				{
					AddNote(notes, $"*.log 文件数已达上限 {DiscoverMaxFiles}，其余不再收集（「{Mask(dir)}」及其后续目录都受影响）");
					break;
				}
				found++;
				bytes += item.Length;
				if (item.LastWriteTime >= since)
				{
					recent++;
				}
				files.Add(new KeyValuePair<DateTime, string>(item.LastWriteTime, item.FullName));
			}
		}
		catch (Exception ex2)
		{
			AddNote(notes, $"「{Mask(dir)}」枚举文件失败（{ex2.Message}）");
		}
		if (depth >= DiscoverMaxDepth)
		{
			return;
		}
		DirectoryInfo[] array;
		try
		{
			array = directoryInfo.GetDirectories();
		}
		catch (Exception ex3)
		{
			AddNote(notes, $"「{Mask(dir)}」枚举子目录失败（{ex3.Message}）");
			return;
		}
		foreach (DirectoryInfo directoryInfo2 in array)
		{
			try
			{
				if ((directoryInfo2.Attributes & FileAttributes.ReparsePoint) != 0)
				{
					AddNote(notes, $"「{Mask(directoryInfo2.FullName)}」是 junction/symlink，未跟随");
					continue;
				}
			}
			catch
			{
			}
			DiscoverLogs(directoryInfo2.FullName, depth + 1, files, notes, ref found, ref dirs, ref bytes, ref recent, since);
		}
	}

	private static string DecodeText(byte[] bytes)
	{
		int offset = 0;
		if (bytes.Length >= 3 && bytes[0] == 239 && bytes[1] == 187 && bytes[2] == 191)
		{
			offset = 3;
		}
		return Utf8Loose.GetString(bytes, offset, bytes.Length - offset);
	}

	private static string ReadWholeText(string path, int maxBytes)
	{
		using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
		int num = (int)Math.Min(stream.Length, maxBytes);
		byte[] array = new byte[num];
		int num2 = 0;
		while (num2 < num)
		{
			int num3 = stream.Read(array, num2, num - num2);
			if (num3 <= 0)
			{
				break;
			}
			num2 += num3;
		}
		return DecodeText(array);
	}

	// ================================================================ 公共小工具

	internal static string Mask(string text)
	{
		if (string.IsNullOrEmpty(text))
		{
			return text;
		}
		try
		{
			string result = ProtectedPathToken.Replace(text, MaskSentinel + "$1" + MaskSentinel);
			result = MaskMachineUsers(result);
			result = result.Replace(MaskSentinel.ToString(), "");
			result = MaskUserProfilePaths(result);

			// 序列号不会先被 LongHexLike/GuidLike 改成别的形态而漏掉 .icm/.icc 的上下文。
			result = MaskSerialsInFilenames(result);

			// 规则同「打码自检」用的那份（SensitiveValues）—— 自检报什么，这里就盖什么。
			result = MaskKnownValues(result);

			// 面板号是面板信息（上面 SerialTailInFilename / MaskKnownValues 已同判据放行），
			// 这里若仍按「Serial 后面跟 ≥6 位字母数字」打码，就会把面板信息盖掉、与自检判据自相矛盾。
			// 判据仍只有一条：<see cref="PanelIdentifiers.IsPanelNumber"/>（恰好 7 位：厂 3 字母 + 型号 4 位十六进制）。
			result = SerialLike.Replace(result, MaskSerialLikeMatch);
			result = UserNameLine.Replace(result, "$1$3<用户名已打码>");
			result = MacLike.Replace(result, "<MAC已打码>");
			result = LongHexLike.Replace(result, "<长十六进制已打码>");
			result = GuidLike.Replace(result, "<GUID已打码>");
			return result;
		}
		catch
		{
			return text;
		}
	}

	internal static string MaskSerialsInFilenames(string text)
	{
		if (string.IsNullOrEmpty(text))
		{
			return text;
		}
		return SerialTailInFilename.Replace(text, (Match match) => PanelIdentifiers.IsPanelNumber(match.Value) ? match.Value : "<文件名内序列号已打码>");
	}

	private static string MaskSerialLikeMatch(Match match)
	{
		if (PanelIdentifiers.IsPanelNumber(match.Groups[4].Value))
		{
			return match.Value;
		}
		return match.Groups[1].Value + match.Groups[3].Value + "<序列号已打码>";
	}

	internal static string MaskKnownValues(string text)
	{
		if (string.IsNullOrEmpty(text))
		{
			return text;
		}
		foreach (KeyValuePair<string, string> item in SensitiveValues.Snapshot())
		{

			if (PanelIdentifiers.IsPanelNumber(item.Key))
			{
				continue;
			}
			if (!SensitiveValues.IsUsableToken(item.Key) || text.IndexOf(item.Key, StringComparison.OrdinalIgnoreCase) < 0)
			{
				continue;
			}
			try
			{
				text = Regex.Replace(text, "(?i)(?<![0-9A-Za-z])" + Regex.Escape(item.Key) + "(?![0-9A-Za-z])", MarkerFor(item.Value), RegexOptions.CultureInvariant);
			}
			catch
			{
			}
		}
		return text;
	}

	/// <summary>裸值的说明 → 打码标记（HostName/UserName 的判定与自检同一份）。</summary>
	private static string MarkerFor(string label)
	{
		if (label.Contains("HostName", StringComparison.Ordinal) || label.Contains("主机名"))
		{
			return "<主机名已打码>";
		}
		if (label.Contains("UserName", StringComparison.Ordinal) || label.Contains("用户名"))
		{
			return "<用户名已打码>";
		}
		if (label.Contains("序列号"))
		{
			return "<序列号已打码>";
		}
		return "<已打码>";
	}

	private static string MaskMachineUsers(string text)
	{
		StringBuilder sb = new StringBuilder();
		int last = 0;
		foreach (Match match in MachineUser.Matches(text))
		{
			string machine = match.Groups[1].Value;
			string user = match.Groups[2].Value;

			// DESKTOP-A1B2C3）就一定要打 —— 原形状判据「含字母且不含 '-'」会把这类标准 Windows 机名整条放过，

			bool machineLooksLikeName = SensitiveValues.IsUsableToken(machine) || (machine.Any(char.IsLetter) && !machine.Contains('-'));
			bool userLooksLikeName = !user.Contains('-') && !user.Any(char.IsDigit);
			if (!machineLooksLikeName || !userLooksLikeName)
			{
				continue;
			}
			sb.Append(text, last, match.Index - last);
			sb.Append("<机器名\\用户名已打码>");
			last = match.Index + match.Length;
		}
		if (last == 0)
		{
			return text;
		}
		sb.Append(text, last, text.Length - last);
		return sb.ToString();
	}

	private static string MaskUserProfilePaths(string text)
	{
		StringBuilder sb = new StringBuilder();
		int last = 0;
		foreach (Match match in UsersPath.Matches(text))
		{
			string user = match.Groups[2].Value;
			if (user.Contains('-') || user.Any(char.IsDigit))
			{
				continue;
			}
			sb.Append(text, last, match.Index - last);
			sb.Append(match.Groups[1].Value).Append("<用户>");
			last = match.Index + match.Length;
		}
		if (last == 0)
		{
			return text;
		}
		sb.Append(text, last, text.Length - last);
		return sb.ToString();
	}

	private static string Truncate(string text, int max)	{
		if (string.IsNullOrEmpty(text) || text.Length <= max)
		{
			return text;
		}
		return text.Substring(0, max) + $"…(已截断，原长 {text.Length} 字符)";
	}

	private static string Or(string? value)
	{
		if (!string.IsNullOrWhiteSpace(value))
		{
			return value.Trim();
		}
		return "(空)";
	}
}
