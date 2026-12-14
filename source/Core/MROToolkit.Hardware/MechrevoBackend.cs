// 用途：MechrevoHw 启动时按 MechrevoBackendOrder.Candidates 顺序**逐个探测**，第一个可用的即为 ActiveBackend。

//     ① MechrevoBackendKind 加枚举值；② 写一个「返回非 null 即成功」的探测委托；③ 加进 Candidates 数组。

using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;

namespace MROToolkit.Hardware;

internal enum MechrevoBackendKind
{

	None = 0,

	/// <summary>GCU 服务（MQTT 127.0.0.1:13688，走 Fan/Control 等话题）。新机型默认走这条。</summary>
	Gcu = 1,

	/// <summary>老机型 WMI 接口 <c>root\WMI:MICommonInterface</c>（内置性能档，完全不经过 GCU/MQTT）。</summary>
	LegacyMifs = 2,

	Baolongda = 3,

	NucUmiLocal = 4,

	/// <summary>星耀：本地 WMAA（ACPI WMI）控制，不经 GCU。</summary>
	XingyaoPmc = 5,

	/// <summary>同方机型在 GCU 不可达时由本地 ACPI/EC 接管（EC 直连）。</summary>
	TongfangEc = 6,
	Ip3Wmi = 7,
}

internal readonly struct MechrevoBackendProbe
{
	internal MechrevoBackendProbe(MechrevoBackendKind kind, Func<object> tryCreate)
	{
		Kind = kind;
		TryCreate = tryCreate;
	}

	/// <summary>探到了就是哪一个后端。</summary>
	internal MechrevoBackendKind Kind { get; }

	internal Func<object> TryCreate { get; }
}

internal static class MechrevoBackendOrder
{

	internal static readonly MechrevoBackendProbe[] Candidates = new MechrevoBackendProbe[7]
	{
		// 机型规则先决定后端；GCU 检查仅存在于同方 GCU 候选中。
		new MechrevoBackendProbe(MechrevoBackendKind.Baolongda, () => BaolongdaBackend.TryCreate()),
		new MechrevoBackendProbe(MechrevoBackendKind.Gcu, () => MechrevoHw.IsGcuServiceInstalled ? MechrevoHw.GcuBackendMarker : null),

		new MechrevoBackendProbe(MechrevoBackendKind.LegacyMifs, () => LegacyMifsWmi.TryCreate()),
		new MechrevoBackendProbe(MechrevoBackendKind.Gcu, () => MechrevoHw.GcuBackendMarker),
        new MechrevoBackendProbe(MechrevoBackendKind.XingyaoPmc, () => MechrevoHw.GcuBackendMarker),
        new MechrevoBackendProbe(MechrevoBackendKind.NucUmiLocal, () => MechrevoHw.GcuBackendMarker),
        new MechrevoBackendProbe(MechrevoBackendKind.Ip3Wmi, () => Ip3Wmi.TryCreate(BackendRouter.LastDecision?.Identity)),
	};

	/// <summary>
	/// 纯函数自测：只检查候选表构建，不探测、不碰硬件。
	/// </summary>
	internal static string RunProbeSelfTest()
	{
		List<string> lines = new List<string>();
		CheckCandidates(lines, MechrevoBackendKind.Baolongda, MechrevoBackendKind.Baolongda, 1);
		CheckCandidates(lines, MechrevoBackendKind.LegacyMifs, MechrevoBackendKind.LegacyMifs, 1);
		CheckCandidates(lines, MechrevoBackendKind.Gcu, MechrevoBackendKind.Gcu, 2);
        CheckCandidates(lines, MechrevoBackendKind.XingyaoPmc, MechrevoBackendKind.XingyaoPmc, 1);
        CheckCandidates(lines, MechrevoBackendKind.NucUmiLocal, MechrevoBackendKind.NucUmiLocal, 1);
        CheckCandidates(lines, MechrevoBackendKind.Ip3Wmi, MechrevoBackendKind.Ip3Wmi, 1);
        CheckCandidates(lines, MechrevoBackendKind.None, MechrevoBackendKind.None, 0);
		int fail = 0;
		foreach (string line in lines)
		{
			if (line.StartsWith("FAIL", StringComparison.Ordinal))
			{
				fail++;
			}
		}
		return "[候选表自测] PASS=" + (lines.Count - fail) + " FAIL=" + fail
			+ Environment.NewLine + string.Join(Environment.NewLine, lines);
	}

	private static void CheckCandidates(List<string> lines, MechrevoBackendKind preferred,
		MechrevoBackendKind expectedKind, int expectedCount)
	{
		MechrevoBackendProbe[] probes = CandidatesFor(preferred);
		bool ok = probes.Length == expectedCount;
		for (int i = 0; ok && i < probes.Length; i++)
		{
			ok = probes[i].Kind == expectedKind;
		}
		lines.Add((ok ? "PASS " : "FAIL ") + preferred + " ⇒ count=" + probes.Length
			+ " · kinds=" + string.Join(",", Array.ConvertAll(probes, p => p.Kind.ToString())));
	}

	internal static MechrevoBackendProbe[] CandidatesFor(MechrevoBackendKind preferred)
	{
		MechrevoBackendProbe baolongda = Candidates[0];
		MechrevoBackendProbe gcuGate = Candidates[1];
		MechrevoBackendProbe legacyMifs = Candidates[2];
		MechrevoBackendProbe gcuMarker = Candidates[3];
		if (preferred == MechrevoBackendKind.Baolongda)
		{
			return new MechrevoBackendProbe[1] { baolongda };
		}
		if (preferred == MechrevoBackendKind.LegacyMifs)
		{
			return new MechrevoBackendProbe[1] { legacyMifs };
		}
        if (preferred == MechrevoBackendKind.XingyaoPmc) return new MechrevoBackendProbe[1] { Candidates[4] };
        if (preferred == MechrevoBackendKind.NucUmiLocal) return new MechrevoBackendProbe[1] { Candidates[5] };
        if (preferred == MechrevoBackendKind.Ip3Wmi) return new[] { Candidates[6] };
        if (preferred == MechrevoBackendKind.None) return Array.Empty<MechrevoBackendProbe>();
		// GCU 检查只对同方 GCU 声明执行。
		if (preferred == MechrevoBackendKind.Gcu) return new MechrevoBackendProbe[2] { gcuGate, gcuMarker };
		return Array.Empty<MechrevoBackendProbe>();
	}

	internal static MechrevoBackendKind LastActualKind => (MechrevoBackendKind)System.Threading.Volatile.Read(ref _lastActualKind);

	private static int _lastActualKind;
	private static int _lastFallbackUsed;
	private static int _lastProbeAttempted;

	/// <summary>最近一次路由是否从“声明后端”换到了别的后端（诊断用，不改变选择）。</summary>
	internal static bool LastFallbackUsed => System.Threading.Volatile.Read(ref _lastFallbackUsed) != 0;

	/// <summary>本进程是否真正执行过后端探测（EC-only 不探测）。</summary>
	internal static bool LastProbeAttempted => System.Threading.Volatile.Read(ref _lastProbeAttempted) != 0;

	internal static (MechrevoBackendKind Kind, object Created) Probe()
	{
		System.Threading.Volatile.Write(ref _lastProbeAttempted, 1);
		BackendRouteDecision decision = BackendRouter.DecideAndLog();
		MechrevoBackendProbe[] candidates = CandidatesFor(decision.Backend);

		StringBuilder order = new StringBuilder();
		for (int i = 0; i < candidates.Length; i++)
		{
			if (i > 0)
			{
				order.Append(" -> ");
			}
			order.Append(candidates[i].Kind);
		}
		Logger.WriteLine("[强化机型分流] 候选顺序=" + order + "（declared=" + decision.Backend + " · rule=#" + decision.RuleIndex + "）");
		List<string> attempts = new List<string>();
		for (int j = 0; j < candidates.Length; j++)
		{
			MechrevoBackendProbe candidate = candidates[j];
			try
			{
				object created = candidate.TryCreate();
				if (created != null)
				{
					LogDeclaredVsActual(decision, candidate.Kind, attempts);
					return (Kind: candidate.Kind, Created: created);
				}
				attempts.Add(candidate.Kind + "=null");
			}
			catch (Exception ex)
			{
				attempts.Add(candidate.Kind + "=throw");
				Logger.WriteLine($"Backend probe failed ({candidate.Kind}): " + ex.Message);
			}
		}
		LogDeclaredVsActual(decision, MechrevoBackendKind.None, attempts);
		return (Kind: MechrevoBackendKind.None, Created: null);
	}

	private static void LogDeclaredVsActual(BackendRouteDecision decision, MechrevoBackendKind actual, IReadOnlyList<string>? attempts = null)
	{
		System.Threading.Volatile.Write(ref _lastActualKind, (int)actual);
		BackendRoute declaredRoute = BackendRouter.ToRoute(decision.Backend);
		BackendRoute actualRoute = BackendRouter.ToRoute(actual);
		bool routeMatches = declaredRoute == actualRoute;
		System.Threading.Volatile.Write(ref _lastFallbackUsed, (!routeMatches && actual != MechrevoBackendKind.None) ? 1 : 0);
		// 只有实际换到另一个后端才算兜底；None 是“声明后端不可用”，不是兜底。
		string fallback = (!routeMatches && actual != MechrevoBackendKind.None && attempts != null && attempts.Count > 0)
			? " · fallback=" + string.Join("; ", attempts)
			: (!routeMatches && actual == MechrevoBackendKind.None && attempts != null && attempts.Count > 0)
				? " · probe_failed=" + string.Join("; ", attempts)
				: "";
		string message = "[强化机型分流] declared=" + decision.Backend + "(rule=#" + decision.RuleIndex + ")"
			+ " · actual=" + actual
			+ " · 一致=" + routeMatches
			+ fallback
			+ " · machine=" + decision.Identity.Summary;
		if (routeMatches)
		{
			Logger.WriteLine(message);
			return;
		}
		Logger.WriteError("[强化机型分流] ⚠️ 路由声明与实际后端不一致 ⇒ 已按实际后端运行（不静默换后端，诊断包会记录）：" + message);
	}
}
