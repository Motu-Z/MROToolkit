using System;
using System.Collections.Generic;
using System.Linq;
using MROToolkit.Mode;
using System.Text;

namespace MROToolkit.Hardware;

/// <summary>
/// 路由结果：命中的规则序号/说明 + 选中的后端 + 当时的机型事实。
/// <para>每次路由都会落一行可解释日志：<c>[强化机型分流] backend=… | machine=… | rule=#n … | decl=…</c></para>
/// </summary>
internal sealed record BackendRouteDecision(int RuleIndex, string Rule, MechrevoBackendKind Backend, MachineIdentity Identity, bool DeclarationPassed);

/// <summary>
/// 后端能力声明（第 3 步）：每个后端声明「需要哪些事实 + 支持哪些机型类别」。
/// <para>路由统一判断：选中的后端若声明不支持当前机型，则落回兜底规则并记日志（不静默换后端）。</para>
/// </summary>
internal sealed record BackendDeclaration(
	MechrevoBackendKind Kind,
	string DisplayName,
	string[] RequiresFacts,
	Func<MachineIdentity, bool> Supports,
	string Note);

/// <summary>
/// 第二层「路由」：有序声明式规则表，首条命中即选后端；未命中落到兜底规则。
/// <para>规则只读 <see cref="MachineIdentity" />，不做后端探测、不“试一个失败再换一个”。</para>
/// <para>新增机型/后端 = 加一条规则、一个事实或一个能力声明，不改控制流。</para>
/// <para> （ 机型分流审计）：按设计文档
/// <c>docs/notes/后端匹配-声明式架构-设计-20261020.md</c> 补齐
/// <b>LegacyMifs 规则</b>（原表只有 Baolongda / Gcu，无 GCU 的老接口机型会被声明成 GCU），
/// 并把 <c>gen</c> 规则收紧为「代际 + 已装 GCU」（代际本身不能证明 GCU 通路存在）。</para>
/// </summary>
internal static class BackendRouter
{
	/// <summary>规则只读事实项；条件表由数据组成，不写 lambda。</summary>
	internal enum RouteFact
	{
		BaolongdaWhitelisted,
		BaolongdaEnabled,
		GcuServiceInstalled,
        GcuPayloadPresent,
		GcuGenerationSupported,
		MifsLegacyCompatible,
		TongfangFamily,
		//  运行期可用性事实：同一张表在"能连上"的情况下才选得到对应后端
		GcuReachable,
		NucLocalReady,
		XingyaoLocalReady,
		Xingyao14Family,
		BaolongdaT14Family,
		WujieIp3,
		WujieLnlFamily,
		EmdoorEwmiFamily,
		Wujie16ProFamily,
		Tongfang1020Family,
		Tongfang1020EcReady,
		EcLocalAvailable
	}

	/// <summary>
	/// 运行期可用性事实（连接证据）。声明层只有机型事实，实际层把这两类事实一起喂给同一张规则表，
	/// 由规则自己去匹配后端 —— 不再另起一条优先级链。
	/// </summary>
	internal sealed record RouteAvailability(
		bool GcuReachable,
		bool NucLocalReady,
		bool XingyaoLocalReady,
		bool EcLocalAvailable)
	{
		internal static readonly RouteAvailability None = new RouteAvailability(false, false, false, false);

		/// <summary>从当前硬件状态取运行期可用性；不触发机型采集。</summary>
		internal static RouteAvailability From(MechrevoHw? hw)
		{
			if (hw == null)
			{
				return None;
			}
			return new RouteAvailability(
				hw.IsGcuConnected,
				hw.NucLocalReady,
				hw.XingyaoLocalReady,
				GcuEcMode.IsEcMode);
		}
	}

	internal sealed record RuleCondition(RouteFact Fact, bool Expected = true);

	internal sealed record RuleSpec(int Index, string Description, MechrevoBackendKind Backend, RuleCondition[] Conditions);

	/// <summary>内置规则表（顺序 = 优先级；首条命中即选中）。</summary>
	private static readonly RuleSpec[] BuiltInRules =
	{
		new RuleSpec(14, "Wujie 16 Pro (OEM WMI) -> Wujie16ProWmi", MechrevoBackendKind.Wujie16ProWmi,
			new[] { new RuleCondition(RouteFact.Wujie16ProFamily) }),
		new RuleSpec(13, "Wujie LNL Emdoor EWMI -> EmdoorEwmi", MechrevoBackendKind.EmdoorEwmi,
			new[] { new RuleCondition(RouteFact.WujieLnlFamily), new RuleCondition(RouteFact.EmdoorEwmiFamily) }),
        new RuleSpec(10, "ARN39 family -> Ip3Wmi", MechrevoBackendKind.Ip3Wmi,
            new[] { new RuleCondition(RouteFact.WujieIp3) }),
        // ① 板号白名单是硬机型证据（宝龙达不是同方系，GCU 装了也不参与判定）。
        new RuleSpec(1, "board in Baolongda whitelist -> Baolongda", MechrevoBackendKind.Baolongda,
            new[] { new RuleCondition(RouteFact.BaolongdaWhitelisted), new RuleCondition(RouteFact.BaolongdaEnabled) }),
        // ② 星耀家族：不是同方模具（板号 P916F），控制走本地 WMAA，GCU 不参与判定。
        new RuleSpec(2, "Xingyao family -> XingyaoPmc", MechrevoBackendKind.XingyaoPmc,
            new[] { new RuleCondition(RouteFact.Xingyao14Family) }),
        // ②b 宝龙达 T14 模具（无界 14 Pro 一类）：与 MRID6 同一套 WMI 邮箱（MICommonInterface / MiInterface），
        //     板号不在 MRID6 白名单，但 WMI 类在就按宝龙达通道控制，不走 GCU。
        new RuleSpec(9, "Baolongda T14* series (WMI mailbox) -> Baolongda", MechrevoBackendKind.Baolongda,
            new[] { new RuleCondition(RouteFact.BaolongdaT14Family), new RuleCondition(RouteFact.MifsLegacyCompatible) }),
        //  不再给 T14 兜到同方 EC：两支模具的 EC 地址表完全不同，按同方地址写会落到别的寄存器上。
        //    WMI 信箱不成立就让后面的规则自然不命中，界面如实显示未就绪，绝不切到错的通道。
        // ③ 同方系：代际佐证 + 服务已装 + 载荷真的在 + GCU 确实连得上，才走 GCU 控制模式。
        // Explicit local NUC/UMI route precedes GCU candidates.
        new RuleSpec(5, "NUC/UMI local -> NucUmiLocal", MechrevoBackendKind.NucUmiLocal, new[] { new RuleCondition(RouteFact.NucLocalReady) }),
        new RuleSpec(12, "Wujie LNL (Tongfang, non-Emdoor) -> TongfangEc (read-only)", MechrevoBackendKind.TongfangEc,
            new[] { new RuleCondition(RouteFact.WujieLnlFamily), new RuleCondition(RouteFact.EmdoorEwmiFamily, false),
                new RuleCondition(RouteFact.TongfangFamily) }),
        // 10/16/20 系按 EC 项目号与 ACPIDriver 证据直接走本地同方 EC。
        new RuleSpec(11, "Tongfang 10/16/20 family -> TongfangEc", MechrevoBackendKind.TongfangEc,
            new[] { new RuleCondition(RouteFact.TongfangFamily), new RuleCondition(RouteFact.Tongfang1020Family) }),
        new RuleSpec(3, "gpu gen 30/40/50 && GCU service installed && payload present && GCU reachable -> Gcu", MechrevoBackendKind.Gcu,
            new[] { new RuleCondition(RouteFact.TongfangFamily), new RuleCondition(RouteFact.Tongfang1020Family, false),
                new RuleCondition(RouteFact.GcuServiceInstalled), new RuleCondition(RouteFact.GcuPayloadPresent),
                new RuleCondition(RouteFact.GcuGenerationSupported), new RuleCondition(RouteFact.GcuReachable) }),
        // ④ 同方系：服务 + 载荷 + 连得上（代际未知也走这一条）。
        new RuleSpec(4, "GCU service installed && payload present && GCU reachable -> Gcu", MechrevoBackendKind.Gcu,
            new[] { new RuleCondition(RouteFact.TongfangFamily), new RuleCondition(RouteFact.Tongfang1020Family, false),
                new RuleCondition(RouteFact.GcuServiceInstalled), new RuleCondition(RouteFact.GcuPayloadPresent),
                new RuleCondition(RouteFact.GcuReachable) }),
		// ⑥ 同方系：GCU 不可达 + 已选 EC 直连 ⇒ 本地 ACPI/EC 接管（EC-only）。
        new RuleSpec(6, "Tongfang family && GCU unreachable && EC mode selected -> TongfangEc", MechrevoBackendKind.TongfangEc,
			new[] { new RuleCondition(RouteFact.TongfangFamily), new RuleCondition(RouteFact.Tongfang1020Family, false),
				new RuleCondition(RouteFact.GcuReachable, false), new RuleCondition(RouteFact.EcLocalAvailable) }),
        // ⑦ 老同方接口：MICommonInterface(legacy GUID) 且未装 GCU。
        new RuleSpec(7, "MICommonInterface(legacy GUID) && no GCU service -> LegacyMifs", MechrevoBackendKind.LegacyMifs,
            new[] { new RuleCondition(RouteFact.TongfangFamily), new RuleCondition(RouteFact.MifsLegacyCompatible), new RuleCondition(RouteFact.GcuServiceInstalled, false) }),
        // ⑧ 同方系（声明判据）：装没装 GCU 都归同方通道。
        new RuleSpec(8, "Tongfang family -> Gcu（无 GCU 时由本地 EC 接管）", MechrevoBackendKind.Gcu,
            new[] { new RuleCondition(RouteFact.TongfangFamily) })
	};
	/// <summary>当前生效规则表（可被 <see cref="ReloadRulesIfChanged" /> 原子替换）。</summary>
	private static BackendRuleStore.RuleTable _table = BackendRuleStore.Load(BuiltInRules, MechrevoBackendKind.None);

	private static readonly object _reloadGate = new object();

	private static BackendRuleStore.RuleTable Table => System.Threading.Volatile.Read(ref _table);

	/// <summary>当前生效规则（内置或配置文件）。</summary>
	private static RuleSpec[] Rules => Table.Rules;

	/// <summary>规则来源：built-in / file。</summary>
	internal static string RuleSource => Table.Source;

	internal static string RulePath => Table.Path;

	internal static string RuleLoadError => Table.Error;

	internal static int RuleCount => Table.Rules.Length;

	/// <summary>规则文件是否已变化（新增/删除/改写）；变了才值得重载。</summary>
	internal static bool RulesFileChanged => BackendRuleStore.HasChanged(Table);

	/// <summary>
	/// 热重载：规则文件变化时重新读取并原子替换当前表；失败保留旧表（只记一次日志）。
	/// <para>调用点：路由入口（<see cref="DecideAndLog" />）、诊断采集。</para>
	/// </summary>
	/// <returns>本次是否真的重载了。</returns>
	internal static bool ReloadRulesIfChanged()
	{
		if (!RulesFileChanged)
		{
			return false;
		}
		lock (_reloadGate)
		{
			BackendRuleStore.RuleTable before = Table;
			if (!BackendRuleStore.HasChanged(before))
			{
				return false;
			}
			BackendRuleStore.RuleTable after = BackendRuleStore.Load(BuiltInRules, MechrevoBackendKind.None);
			System.Threading.Volatile.Write(ref _table, after);
			Logger.WriteLineIfChanged("route-rules-reload",
				"[route] 规则已重载：来源=" + after.Source + " · 条数=" + after.Rules.Length
				+ (string.IsNullOrEmpty(after.Error) ? "" : " · 错误=" + after.Error)
				+ " · 文件=" + (string.IsNullOrEmpty(after.Path) ? "(无)" : after.Path));
			return true;
		}
	}

	// 后端能力声明（第 3 步）：事实需求 + 支持的机型类别
	private static readonly BackendDeclaration[] Declarations =
	{
		new BackendDeclaration(MechrevoBackendKind.EmdoorEwmi, "Emdoor EWMI",
			new[] { "wujieLnlFamily", "emdoorEwmiFamily" },
			identity => identity.WujieLnlFamily && identity.EmdoorEwmiFamily,
			"无界 Lunar Lake 亿道 EWMI 本地 WMI 控制"),
		new BackendDeclaration(MechrevoBackendKind.Wujie16ProWmi, "Wujie16ProWmi",
			new[] { "wujie16ProFamily" },
			identity => identity.Wujie16ProFamily,
			"无界 16 Pro：OEM WMI 三档性能模式（SetOemPowerSwitch），不走同方 GCU/EC"),
		new BackendDeclaration(MechrevoBackendKind.Baolongda, "宝龙达（MRID6 / T14 系列）",
			new[] { "board(product)", "boardWhitelist", "baolongdaT14Family" },
			identity => identity.BaolongdaWhitelisted || identity.BaolongdaT14Family,
			"板号白名单 MRID6 / MRID6-* 与 T14 模具（WUJIE14 / T14x）都走宝龙达 WMI；无 GCU"),
		new BackendDeclaration(MechrevoBackendKind.Gcu, "GCU",
			new[] { "gcuServiceInstalled", "gpuGeneration" },
			identity => identity.TongfangFamily && !identity.WujieLnlFamily && !identity.Tongfang1020Family && !identity.BaolongdaWhitelisted
				&& !identity.BaolongdaT14Family && !identity.Xingyao14Family && !identity.IsIntelNuc,
			"仅同方机型可走 GCU；已声明本地后端的机型除外"),
		new BackendDeclaration(MechrevoBackendKind.LegacyMifs, "LegacyMifs",
			new[] { "mifsClass" },
			identity => !identity.WujieIp3 && !identity.BaolongdaWhitelisted && identity.MifsLegacyCompatible && !identity.GcuServiceInstalled,
			"老同方 MICommonInterface（GUID 与 LegacyMifsWmi 一致）且未装 GCU 服务；内置性能档、不走 MQTT"),
		new BackendDeclaration(MechrevoBackendKind.NucUmiLocal, "NucUmiLocal",
			new[] { "nucLocalReady" },
			identity => identity.ProcessorVendor == CpuVendorKind.Intel,
			"Intel NUC / UMI：本地 ACPI/EC + HID"),
		new BackendDeclaration(MechrevoBackendKind.Ip3Wmi, "Ip3Wmi",
			new[] { "wujieIp3" }, identity => identity.WujieIp3,
			"ARN39 性能档和白光背光使用 IP3 WMI"),
		new BackendDeclaration(MechrevoBackendKind.XingyaoPmc, "XingyaoPmc",
			new[] { "xingyaoLocalReady" },
			identity => true,
			"星耀：本地 WMAA（ACPI WMI）；不是同方模具，不走同方 EC 地址"),
		new BackendDeclaration(MechrevoBackendKind.TongfangEc, "TongfangEc",
			new[] { "tongfangFamily", "ecMode" },
			identity => identity.TongfangFamily && !identity.BaolongdaWhitelisted,
			"同方家族 + GCU 不可达 + 已选 EC 直连：由本地 ACPI/EC 接管")
	};

	/// <summary>兜底后端（默认 GCU；配置文件只允许与内置一致）。</summary>
	private static MechrevoBackendKind Fallback => Table.Fallback;

	//  运行期最近一次路由结果（供 [gate] 机型分类日志 / 诊断包 / ActiveRoute 对比复用同一份事实）。
	private static BackendRouteDecision? _lastDecision;
	private static MachineIdentity? _cachedMachineIdentity;
	private static readonly object _identityGate = new object();

	/// <summary>
	///  本进程最近一次路由结果（未路由过 = null）。
	/// <para>日志、诊断包、<see cref="MechrevoHw.RouteDeclarationMatchesActual" /> 都读它，
	/// 保证「运行判定」与「诊断重算」用的是同一份 <see cref="MachineIdentity" /> 实例（设计文档 §3.4）。</para>
	/// </summary>
	internal static BackendRouteDecision? LastDecision => System.Threading.Volatile.Read(ref _lastDecision);
	internal static MachineIdentity CurrentIdentity
	{
		get
		{
			BackendRouteDecision? decision = LastDecision;
			if (decision != null) return decision.Identity;
			lock (_identityGate) return _cachedMachineIdentity ??= MachineIdentity.Collect();
		}
	}

	internal static BackendDeclaration DeclarationFor(MechrevoBackendKind kind)
	{
		for (int i = 0; i < Declarations.Length; i++)
		{
			if (Declarations[i].Kind == kind)
			{
				return Declarations[i];
			}
		}
		return null;
	}

	internal static string DescribeDeclarations()
	{
		StringBuilder sb = new StringBuilder();
		for (int i = 0; i < Declarations.Length; i++)
		{
			BackendDeclaration declaration = Declarations[i];
			sb.AppendLine("  - " + declaration.DisplayName + "：需要[" + string.Join(", ", declaration.RequiresFacts) + "] · " + declaration.Note);
		}
		return sb.ToString().TrimEnd();
	}

	/// <summary>路由结果的一行可解释描述（日志 / 诊断共用，避免两处格式漂移）。</summary>
	internal static string DescribeDecision(BackendRouteDecision decision)
	{
		if (decision == null)
		{
			return "(未运行路由)";
		}
		BackendDeclaration declaration = DeclarationFor(decision.Backend);
		return "backend=" + decision.Backend
			+ " | machine=" + decision.Identity.Summary
			+ " | rule=#" + decision.RuleIndex + " " + decision.Rule
			+ " | decl=" + (declaration == null ? "(无)" : declaration.DisplayName + (decision.DeclarationPassed ? "=pass" : "=fail"));
	}

	/// <summary>当前生效规则的逐条描述（诊断用）。</summary>
	internal static string DescribeRules()
	{
		StringBuilder sb = new StringBuilder();
		for (int i = 0; i < Rules.Length; i++)
		{
			RuleSpec rule = Rules[i];
			string conditions = string.Join(" && ", Array.ConvertAll(rule.Conditions,
				c => (c.Expected ? "" : "!") + c.Fact));
			sb.AppendLine("  #" + rule.Index + " " + rule.Backend + " ← " + conditions
				+ " · " + rule.Description);
		}
		return sb.ToString().TrimEnd();
	}

	/// <summary>声明层判定：只用机型事实（不看连接证据）。</summary>
	internal static BackendRouteDecision Decide(MachineIdentity identity)
	{
		BackendRuleStore.RuleTable table = Table;
		return Decide(identity, table.Rules, table.Fallback, RouteAvailability.None);
	}

	/// <summary>
	/// 实际层判定：同一张规则表，额外把"运行期可用性事实"喂进去，由规则自己匹配后端。
	/// <para>不是"声明一个后端、不行再排队退回下一个" —— 不可用的后端在条件上就不成立。</para>
	/// </summary>
	internal static BackendRouteDecision Decide(MachineIdentity identity, RouteAvailability availability)
	{
		BackendRuleStore.RuleTable table = Table;
		return Decide(identity, table.Rules, table.Fallback, availability ?? RouteAvailability.None);
	}

	private static BackendRouteDecision Decide(MachineIdentity identity, RuleSpec[] rules, MechrevoBackendKind fallback,
		RouteAvailability availability)
	{
		if (identity == null)
		{
			throw new ArgumentNullException("identity");
		}
		for (int i = 0; i < rules.Length; i++)
		{
			RuleSpec rule = rules[i];
			if (!Matches(identity, rule, availability))
			{
				continue;
			}
			bool declarationPassed = DeclarationFor(rule.Backend)?.Supports(identity) ?? true;
			if (declarationPassed)
			{
				return new BackendRouteDecision(rule.Index, rule.Description, rule.Backend, identity, DeclarationPassed: true);
			}
			// 声明不支持 ⇒ 不静默换后端，记下原因并落到兜底规则（不是“探测失败重试”）。
			Logger.WriteLine("[强化机型分流] 规则 #" + rule.Index + " 命中 " + rule.Backend + "，但该后端声明不支持当前机型 ⇒ 落兜底规则");
			break;
		}
		return new BackendRouteDecision(rules.Length + 1, "fallback -> None（未匹配可用后端）", fallback, identity,
			DeclarationPassed: DeclarationFor(fallback)?.Supports(identity) ?? true);
	}

	/// <summary>单条事实在当前机型下的取值（路由判定与诊断解释共用同一实现，避免两套判据）。</summary>
	internal static bool Evaluate(MachineIdentity identity, RouteFact fact)
	{
		return Evaluate(identity, fact, RouteAvailability.None);
	}

	/// <summary>单条事实取值：机型事实 + 运行期可用性事实（同一实现，判定与解释共用）。</summary>
	internal static bool Evaluate(MachineIdentity identity, RouteFact fact, RouteAvailability availability)
	{
		RouteAvailability av = availability ?? RouteAvailability.None;
		return fact switch
		{
			RouteFact.BaolongdaWhitelisted => identity.BaolongdaWhitelisted,
			RouteFact.BaolongdaEnabled => !BaolongdaBackend.IsDisabledByEnv,
			RouteFact.GcuServiceInstalled => identity.GcuServiceInstalled,
            RouteFact.GcuPayloadPresent => identity.GcuPayloadPresent,
			RouteFact.GcuGenerationSupported => IsGcuGeneration(identity.GpuGeneration),
			RouteFact.MifsLegacyCompatible => identity.MifsLegacyCompatible,
			RouteFact.TongfangFamily => identity.TongfangFamily,
			// 声明层（未提供可用性）按"会连上"处理，运行层按真实连接证据；NUC/星耀/EC 只在运行层成立。
			RouteFact.GcuReachable => availability == null || av.GcuReachable,
			RouteFact.NucLocalReady => identity.ProcessorVendor == CpuVendorKind.Intel
				&& (identity.IsIntelNuc || av.NucLocalReady),
			RouteFact.XingyaoLocalReady => av.XingyaoLocalReady,
			RouteFact.Xingyao14Family => identity.Xingyao14Family,
			RouteFact.BaolongdaT14Family => identity.BaolongdaT14Family,
			RouteFact.WujieIp3 => identity.WujieIp3,
			RouteFact.WujieLnlFamily => identity.WujieLnlFamily,
			RouteFact.EmdoorEwmiFamily => identity.EmdoorEwmiFamily,
			RouteFact.Wujie16ProFamily => identity.Wujie16ProFamily,
			RouteFact.Tongfang1020Family => identity.Tongfang1020Family,
			RouteFact.Tongfang1020EcReady => identity.Tongfang1020EcReady,
			RouteFact.EcLocalAvailable => av.EcLocalAvailable,
			_ => false
		};
	}

	private static bool Matches(MachineIdentity identity, RuleSpec rule, RouteAvailability availability)
	{
		for (int i = 0; i < rule.Conditions.Length; i++)
		{
			RuleCondition condition = rule.Conditions[i];
			if (Evaluate(identity, condition.Fact, availability) != condition.Expected)
			{
				return false;
			}
		}
		return true;
	}

	/// <summary>
	/// 只读可视化：逐条规则列出每个条件的实际取值、是否命中（ = 最终采用）、以及兜底后端。
	/// <para> 只读：不路由、不探测、不写任何东西；诊断包与 UI 只读页共用这一份文本。</para>
	/// </summary>
	internal static string Explain(MachineIdentity identity, RouteAvailability availability = null, bool includeGcuFacts = true)
	{
		if (identity == null)
		{
			return "  (无机型事实，无法解释规则命中)";
		}
		BackendRuleStore.RuleTable table = Table;
		StringBuilder sb = new StringBuilder();
		sb.AppendLine("  规则表：来源=" + table.Source + " · 条数=" + table.Rules.Length
			+ " · 文件=" + (string.IsNullOrEmpty(table.Path) ? "(无)" : table.Path)
			+ (string.IsNullOrEmpty(table.Error) ? "" : " · 错误=" + table.Error));
		bool matched = false;
		for (int i = 0; i < table.Rules.Length; i++)
		{
			RuleSpec rule = table.Rules[i];
			bool hit = Matches(identity, rule, availability);
			bool declarationPassed = DeclarationFor(rule.Backend)?.Supports(identity) ?? true;
			RuleCondition[] reported = includeGcuFacts ? rule.Conditions : Array.FindAll(rule.Conditions,
				c => c.Fact is not (RouteFact.GcuServiceInstalled or RouteFact.GcuPayloadPresent or RouteFact.GcuReachable));
			string conditions = string.Join(" && ", Array.ConvertAll(reported,
				c => (c.Expected ? "" : "!") + c.Fact + "=" + (Evaluate(identity, c.Fact, availability) ? "真" : "假")));
			string verdict = !hit
				? "未命中"
				: (!declarationPassed ? "命中但声明不支持 ⇒ 落兜底" : (matched ? "命中（已被更前面的规则抢先）" : "★ 采用"));
			sb.AppendLine("    #" + rule.Index + " " + rule.Backend + " ← " + conditions + " · " + verdict);
			if (hit && declarationPassed && !matched)
			{
				matched = true;
			}
		}
		sb.AppendLine("    兜底 → " + table.Fallback + (matched ? "" : "（★ 采用）"));
		return sb.ToString().TrimEnd();
	}

	/// <summary>仅 UI 探针/离线预览用：把合成机型事实落到 LastDecision，让 UI 按 NUC 渲染；不触碰真实后端。</summary>
	internal static void SetPreviewDecision(MachineIdentity identity)
	{
		System.Threading.Volatile.Write(ref _lastDecision,
			new BackendRouteDecision(0, "ui-probe -> Gcu", MechrevoBackendKind.Gcu, identity, DeclarationPassed: true));
	}

	internal static BackendRouteDecision DecideAndLog()
	{
		ReloadRulesIfChanged();
		bool ecMode = GcuEcMode.IsEcMode;
		RouteAvailability availability = RouteAvailability.None with
		{
			GcuReachable = !ecMode,
			EcLocalAvailable = ecMode
		};
		MachineIdentity identity = CurrentIdentity;
		if (identity.Tongfang1020Family && !identity.Tongfang1020EcReady)
		{
			bool okProject = AcpiDriverEc.TryReadByte(TongfangEcEvidence.ProjectIdRegister, out byte projectId);
			if ((!okProject || projectId == 0x00 || projectId == 0xFF)
				&& TongfangWmiEc.TryReadByte((ushort)TongfangEcEvidence.ProjectIdRegister, out byte wmiProjectId))
			{
				projectId = wmiProjectId;
				okProject = true;
			}
			if (okProject && MachineIdentity.IsTongfang1020ProjectId(projectId))
			{
				identity = identity with { TongfangEcProjectId = projectId };
			}
		}
		BackendRouteDecision decision = Decide(identity, availability);
		System.Threading.Volatile.Write(ref _lastDecision, decision);
		Logger.WriteLine("[强化机型分流] 规则来源=" + RuleSource + " · 条数=" + RuleCount
			+ (string.IsNullOrEmpty(RuleLoadError) ? "" : " · 错误=" + RuleLoadError));
		Logger.WriteLine("[强化机型分流] " + DescribeDecision(decision));
		// 同方机没装 GCU：只记日志，不在这里静默切 EC ——
		// 改由界面弹一次「导入 GCU / 改用 EC」让用户选，选完才落模式（见 GcuStartupChoice）。
		if (decision.Backend == MechrevoBackendKind.Gcu
			&& decision.Identity.TongfangFamily
			&& !decision.Identity.GcuServiceInstalled
			&& !GcuWarmup.IsActive)
		{
			Logger.WriteLine("[gcu-svc] GCU 后端机型但本机没装 GCU 服务 ⇒ 等用户在界面上选择导入或改用 EC");
		}
		return decision;
	}

	/// <summary>后端枚举 → 连接侧路由枚举（声明/实际的对比用；不改变 <see cref="MechrevoHw.ActiveRoute" /> 的语义）。</summary>
	internal static BackendRoute ToRoute(MechrevoBackendKind kind)
	{
		return kind switch
		{
			MechrevoBackendKind.Gcu => BackendRoute.Gcu,
			MechrevoBackendKind.Baolongda => BackendRoute.Baolongda,
			MechrevoBackendKind.LegacyMifs => BackendRoute.LegacyMifs,
			MechrevoBackendKind.TongfangEc => BackendRoute.AcpiEc,
			MechrevoBackendKind.Ip3Wmi => BackendRoute.Ip3Wmi,
			MechrevoBackendKind.EmdoorEwmi => BackendRoute.EmdoorEwmi,
			MechrevoBackendKind.Wujie16ProWmi => BackendRoute.Wujie16ProWmi,
			_ => BackendRoute.None
		};
	}

	private static bool IsGcuGeneration(string generation)
	{
		return string.Equals(generation, "Gen30", StringComparison.Ordinal)
			|| string.Equals(generation, "Gen40", StringComparison.Ordinal)
			|| string.Equals(generation, "Gen50", StringComparison.Ordinal);
	}

	/// <summary>
	///  离线自测（只读、零硬件）：用合成 <see cref="MachineIdentity" /> 跑规则矩阵，断言
	/// 每条设计规则（含新增 LegacyMifs / 代际收紧 / 兜底）都命中预期后端。
	/// <para>输出格式：首行 <c>[机型分流自测] PASS=n FAIL=m</c>，逐行 /。诊断包与探针都会调用。</para>
	/// <para> 不读真实硬件、不写任何东西；纯函数。</para>
	/// </summary>
	internal static string RunSelfTest()
	{
		List<string> pass = new List<string>();
		List<string> fail = new List<string>();

		// ① 宝龙达白名单：GCU 服务同时存在也必须优先宝龙达（设计文档 §2 蛟龙事故）
		Check("白名单机型（同时装了 GCU）⇒ Baolongda", MechrevoBackendKind.Baolongda, 1,
			MachineIdentity.ForTest(board: "MRID6-23", whitelisted: true, generation: "Gen40", gcuInstalled: true, mifsClass: true), pass, fail);
		// ② 星耀家族（板号 P916F）⇒ 星耀后端，装了 GCU 也不抢
		Check("星耀家族 ⇒ XingyaoPmc（GCU 不参与）", MechrevoBackendKind.XingyaoPmc, 2,
			MachineIdentity.ForTest(board: "P916F", generation: "Gen50", gcuInstalled: true) with { Xingyao14Family = true }, pass, fail);
		// 无界 16 Pro：独立 OEM WMI 性能档，不属于同方家族
		Check("无界 16 Pro ⇒ Wujie16ProWmi（不走同方）", MechrevoBackendKind.Wujie16ProWmi, 14,
			MachineIdentity.ForTest(board: "WUJIE16 Pro", model: "WUJIE16 Pro", gcuInstalled: true, mifsClass: true), pass, fail);
		// ②b 宝龙达 T14 模具：板号不在 MRID6 白名单，但同一套 WMI 邮箱在 ⇒ 按宝龙达通道控制（规则 9）
		Check("T14 模具 + WMI 邮箱 ⇒ Baolongda", MechrevoBackendKind.Baolongda, 9,
			MachineIdentity.ForTest(board: "WUJIE14 Series-PHX", model: "WUJIE14 PRO", generation: "NoDgpu", gcuInstalled: true, mifsClass: true) with { BaolongdaT14Family = true }, pass, fail);
		// ② 星耀15：身份单独识别，但暂时挂靠 GCU 控制（有当前设备未反馈、带 GCU 载荷）
		Check("星耀15（暂挂 GCU）⇒ Gcu", MechrevoBackendKind.Gcu, 3,
			MachineIdentity.ForTest(board: "GM6XY15", generation: "Gen50", gcuInstalled: true) with { Model = "星耀15 Pro Series GM6XY15", Xingyao15Family = true }, pass, fail);
		Check("非亿道无界 LNL + 已装 GCU ⇒ TongfangEc", MechrevoBackendKind.TongfangEc, 12,
			MachineIdentity.ForTest(board: "GM6LNL", generation: "NoDgpu", gcuInstalled: true) with { WujieLnlFamily = true, TongfangFamily = true }, pass, fail);
		Check("非亿道无界 LNL + 无 GCU ⇒ TongfangEc", MechrevoBackendKind.TongfangEc, 12,
			MachineIdentity.ForTest(board: "GM6LNL", generation: "NoDgpu") with { WujieLnlFamily = true, TongfangFamily = true }, pass, fail);
		Check("亿道无界 LNL ⇒ EmdoorEwmi", MechrevoBackendKind.EmdoorEwmi, 13,
			MachineIdentity.ForTest(board: "WUJIE Series-Lark4-LNL", model: "WUJIE Series", generation: "NoDgpu")
				with { WujieLnlFamily = true, EmdoorEwmiFamily = true, EmdoorEwmiAvailable = true },
			pass, fail);
		// ② 40 系 + 已装 GCU ⇒ Gcu（代际佐证）
		Check("Gen40 + 已装 GCU ⇒ Gcu", MechrevoBackendKind.Gcu, 3,
			MachineIdentity.ForTest(board: "GM5HG0A", generation: "Gen40", gcuInstalled: true), pass, fail);
		// ③ 代际未知但已装 GCU ⇒ Gcu（规则 3）
		Check("代际未知 + 已装 GCU ⇒ Gcu", MechrevoBackendKind.Gcu, 4,
			MachineIdentity.ForTest(board: "GM5HG0A", generation: "Unknown", gcuInstalled: true), pass, fail);
		// ④ 老接口：MICommonInterface(legacy GUID) + 未装 GCU ⇒ LegacyMifs（新增规则）
		Check("MICommonInterface + 未装 GCU ⇒ LegacyMifs", MechrevoBackendKind.LegacyMifs, 7,
			MachineIdentity.ForTest(board: "GM6IX8B", generation: "Gen30", gcuInstalled: false, mifsClass: true), pass, fail);
		// ⑤ 装了 GCU 时 MICommonInterface 在也不能抢老接口（设计文档 §2：同方通用类新机型也可能带）
		Check("MICommonInterface + 已装 GCU ⇒ Gcu（老接口不得抢）", MechrevoBackendKind.Gcu, 4,
			MachineIdentity.ForTest(board: "GM5HG0A", generation: "Unknown", gcuInstalled: true, mifsClass: true), pass, fail);
		// ⑥ 同方板号、没有 GCU、没有 MIFS ⇒ 同方族规则（本地 EC 回退）
        // ⑥ 服务键在、但载荷 exe 缺失（登记残留）⇒ 不得声明 GCU，交给同方/回落通道
        Check("已装 GCU 但载荷缺失 ⇒ 不选 GCU 规则", MechrevoBackendKind.Gcu, 8,
            MachineIdentity.ForTest(board: "GM7ZG8S", generation: "Gen30", gcuInstalled: true, gcuPayload: false), pass, fail);
        Check("已装 GCU 且载荷在 ⇒ 仍选规则 3（不误降级）", MechrevoBackendKind.Gcu, 3,
            MachineIdentity.ForTest(board: "GM7ZG8S", generation: "Gen30", gcuInstalled: true, gcuPayload: true), pass, fail);
		Check("GM 板号 + 无 GCU/MIFS ⇒ 同方族 Gcu", MechrevoBackendKind.Gcu, 8,
			MachineIdentity.ForTest(board: "GM5HG0A", generation: "Gen40", gcuInstalled: false), pass, fail);
		// GCU 登记不能替代机型证据。
		Check("IP3 ARN39 + 通用 GCU/MIFS 登记 ⇒ Ip3Wmi", MechrevoBackendKind.Ip3Wmi, 10,
			MachineIdentity.ForTest(board: "IP3_ARN39", model: "WUJIE 14X", gcuInstalled: true, mifsClass: true), pass, fail);
		Check("IP3 ARN39 + 仅旧 MIFS 登记 ⇒ Ip3Wmi", MechrevoBackendKind.Ip3Wmi, 10,
			MachineIdentity.ForTest(board: "ARN39", model: "WUJIE14 PRO", mifsClass: true), pass, fail);
		Check("U4 ARN39-H 固件 ⇒ Ip3Wmi", MechrevoBackendKind.Ip3Wmi, 10,
			MachineIdentity.ForTest(board: "ARN39-H", gcuInstalled: true, mifsClass: true) with { Bios = "ARN39-H108" }, pass, fail);
		Check("无界 14+ 通用板号 + IP3 ACPI 设备 ⇒ Ip3Wmi", MechrevoBackendKind.Ip3Wmi, 10,
			MachineIdentity.ForTest(board: "WUJIE 14", model: "WUJIE 14", projectId: "IDR", hasIp3AcpiDevices: true) with { Bios = "2.17" }, pass, fail);
		Check("无界通用板号 + 无 IP3 ACPI 证据 ⇒ None", MechrevoBackendKind.None, BuiltInRules.Length + 1,
			MachineIdentity.ForTest(board: "WUJIE 14", model: "WUJIE 14", projectId: "IDR") with { Bios = "2.17" }, pass, fail);
		Check("仅有 GCU 登记 ⇒ None", MechrevoBackendKind.None, BuiltInRules.Length + 1,
			MachineIdentity.ForTest(gcuInstalled: true), pass, fail);
		CheckNucUmiCpuVendor(pass, fail);
		CheckTongfang1020Routing(pass, fail);
		Check("无任何机型事实 ⇒ None（跳过 GCU 探测）", MechrevoBackendKind.None, BuiltInRules.Length + 1,
			MachineIdentity.ForTest(), pass, fail);
		// ⑧ 白名单但 MICommonInterface 缺失：路由仍按机型证据声明 Baolongda（探测失败由候选循环兜底并记日志）
		Check("白名单 + MIFS 缺失 ⇒ 仍声明 Baolongda", MechrevoBackendKind.Baolongda, 1,
			MachineIdentity.ForTest(board: "MRID6", whitelisted: true, generation: "Gen30", gcuInstalled: false, mifsClass: false), pass, fail);
		// ⑨ 声明一致性：所有命中规则的声明都应为 pass（能力声明是第二道保险）
		CheckDeclaration(MachineIdentity.ForTest(board: "MRID6-23", whitelisted: true, mifsClass: true), pass, fail);
		CheckDeclaration(MachineIdentity.ForTest(board: "GM5HG0A", generation: "Gen40", gcuInstalled: true), pass, fail);
		CheckDeclaration(MachineIdentity.ForTest(board: "GM6IX8B", generation: "Gen30", mifsClass: true), pass, fail);
		// ⑩ 规则文件解析（热重载的解析层）：合法 ⇒ file；version 非 1 / fact 非法 / backend 非法 ⇒ 整份回退内置
		CheckRuleParse("规则文件：单条合法 ⇒ file", ValidRuleJson, expectFile: true, null, 1, pass, fail);
		CheckRuleParse("规则文件：condition expected=false 可解析", NegatedRuleJson, expectFile: true, null, 1, pass, fail);
		CheckRuleParse("规则文件：version=2 ⇒ 回退内置", "{\"version\":2,\"rules\":[]}", expectFile: false, "version=", BuiltInRules.Length, pass, fail);
		CheckRuleParse("规则文件：fact 非法 ⇒ 回退内置", "{\"version\":1,\"rules\":[{\"index\":1,\"backend\":\"Gcu\",\"conditions\":[{\"fact\":\"NoSuchFact\"}]}]}",
			expectFile: false, "fact 非法", BuiltInRules.Length, pass, fail);
		CheckRuleParse("规则文件：backend 非法 ⇒ 回退内置", "{\"version\":1,\"rules\":[{\"index\":1,\"backend\":\"Nope\",\"conditions\":[{\"fact\":\"TongfangFamily\"}]}]}",
			expectFile: false, "backend 非法", BuiltInRules.Length, pass, fail);
		CheckRuleParse("规则文件：空 rules ⇒ 回退内置", "{\"version\":1,\"rules\":[]}", expectFile: false, "rules 为空", BuiltInRules.Length, pass, fail);
		// ⑩a 无界办公本板号判据（X 系 / IP3 / BLD；蛟龙 MRID6 不得算无界）
		{
			string wujieLines = MROToolkit.Hardware.WujieBoardProbe.RunSelfTest();
			if (wujieLines.Contains("FAIL=0")) { pass.Add(wujieLines); } else { fail.Add(wujieLines); }
		}
		CheckIp3Manifest(pass, fail);
		CheckIp3Protocol(pass, fail);
		CheckIp3SmuPlan(pass, fail);
		// ⑪ 只读可视化：当前事实下恰好一条「 采用」，并列出条件实际取值
		CheckExplain("规则解释：白名单机型", MachineIdentity.ForTest(board: "MRID6-23", whitelisted: true, gcuInstalled: true), pass, fail);
		CheckExplain("规则解释：同方无 GCU", MachineIdentity.ForTest(board: "GM5HG0A", generation: "Gen40", gcuInstalled: false), pass, fail);
		CheckExplain("规则解释：无任何事实", MachineIdentity.ForTest(), pass, fail);

		StringBuilder sb = new StringBuilder();
		sb.AppendLine("[机型分流自测] PASS=" + pass.Count + " FAIL=" + fail.Count);
		for (int i = 0; i < pass.Count; i++)
		{
			sb.AppendLine("  ✓ " + pass[i]);
		}
		for (int j = 0; j < fail.Count; j++)
		{
			sb.AppendLine("  ✗ " + fail[j]);
		}
		return sb.ToString().TrimEnd();
	}

	private static void CheckTongfang1020Routing(List<string> pass, List<string> fail)
	{
		void Check(string name, bool ok) => (ok ? pass : fail).Add("同方 10/16/20 " + name);

		var legacy = MachineIdentity.ForTest(board: "GK5CN6Z", generation: "Unknown", ecProjectId: 0x06);
		var notLegacy = MachineIdentity.ForTest(board: "GM5HG0A", generation: "Gen40",
			gcuInstalled: true, ecProjectId: 0x0C);
		BackendRouteDecision decision = BackendRouter.Decide(legacy);
		BackendRouteDecision other = BackendRouter.Decide(notLegacy);

		Check("无 GCU 服务时自动走本地 EC", legacy.Tongfang1020Family
			&& decision.Backend == MechrevoBackendKind.TongfangEc && decision.RuleIndex == 11);
		var legacyWithGcu = MachineIdentity.ForTest(board: "GK5CN6Z", generation: "Unknown",
			gcuInstalled: true, ecProjectId: 0x06);
		BackendRouteDecision withGcu = BackendRouter.Decide(legacyWithGcu);
		Check("即使存在 GCU 服务也走本地 EC", legacyWithGcu.Tongfang1020Family
			&& withGcu.Backend == MechrevoBackendKind.TongfangEc && withGcu.RuleIndex == 11);
		var retiredVariant = MachineIdentity.ForTest(board: "GK5CN6Z", generation: "Unknown", gcuVariant: "1020");
		Check("旧 GCU 1020 标记不再识别为 10/16/20", !retiredVariant.Tongfang1020Family);
		Check("后续平台项目号不归入 10/16/20", !notLegacy.Tongfang1020Family
			&& other.Backend != MechrevoBackendKind.TongfangEc);

		ModelRegistryData registry = ModelRegistryData.Load();
		MachineManifest? manifest = registry.MatchManifest(legacy, out string reason);
		Check("匹配独立配置档案", manifest?.Id == "tongfang-1020-ec"
			&& manifest.Profile == "tongfang.ec.1020"
			&& manifest.Decide("fanRpm", "ec").Kind == ChannelDecisionKind.Supported
			&& reason == "ecProject=0x06");
		Check("声明性能模式通道", manifest?.Decide("performanceMode", "ec").Kind == ChannelDecisionKind.Supported
			&& manifest.TryGetChannel("performanceMode", out ChannelBinding modeBinding)
			&& string.Equals(modeBinding.Param("protocol"), TongfangEcLegacyPerformanceMode.ProtocolName, StringComparison.Ordinal)
			&& manifest.TryGetChannel("customMode", out ChannelBinding customMode)
			&& customMode.Channel == "local"
			&& manifest.TryGetChannel("fanCurve", out ChannelBinding fanCurve)
			&& fanCurve.Param("fivePoint") == "1");

		byte[] gaming = { 45, 54, 60 };
		byte[] office = { 25, 30, 40 };
		bool decoded = TongfangEcLegacyPerformanceMode.TryDecodeMode(0x00, out int balanced);
		decoded &= TongfangEcLegacyPerformanceMode.TryDecodeMode(0x10, out int turbo);
		decoded &= TongfangEcLegacyPerformanceMode.TryDecodeMode(0xA0, out int silent);
		decoded &= !TongfangEcLegacyPerformanceMode.TryDecodeMode(0x90, out _);
		Check("档位回读映射", decoded && balanced == 0 && turbo == 1 && silent == 2);
		Check("切档只改模式位并保留独立强冷位",
			TongfangEcLegacyPerformanceMode.MergeModeBits(0x40, 0x00) == 0x40
			&& TongfangEcLegacyPerformanceMode.MergeModeBits(0xE0, 0x10) == 0x50
			&& TongfangEcLegacyPerformanceMode.MergeModeBits(0x50, 0xA0) == 0xE0);
		bool acPlan = TongfangEcLegacyPerformanceMode.TryBuildPlan(0, ac: true, gaming, office,
			out byte gamingMode, out byte[] gamingPl, out _);
		acPlan &= TongfangEcLegacyPerformanceMode.TryBuildPlan(1, ac: true, gaming, office,
			out byte turboMode, out byte[] turboPl, out _);
		acPlan &= TongfangEcLegacyPerformanceMode.TryBuildPlan(2, ac: true, gaming, office,
			out byte officeMode, out byte[] officePl, out _);
		Check("AC 模式与 PL 计划", acPlan
			&& gamingMode == 0x00 && gamingPl.AsSpan().SequenceEqual(gaming)
			&& turboMode == 0x10 && turboPl.AsSpan().SequenceEqual(new byte[3])
			&& officeMode == 0xA0 && officePl.AsSpan().SequenceEqual(office));
		Check("DC 与自定义档边界", TongfangEcLegacyPerformanceMode.TryBuildPlan(0, ac: false, gaming, office,
				out _, out byte[] dcPl, out _)
			&& dcPl.AsSpan().SequenceEqual(new byte[3])
			&& !TongfangEcLegacyPerformanceMode.TryBuildPlan(3, ac: true, gaming, office, out _, out _, out _));
	}

	private static void Check(string scenario, MechrevoBackendKind expectedBackend, int expectedRule, MachineIdentity identity, List<string> pass, List<string> fail)
	{
		BackendRouteDecision decision = Decide(identity, BuiltInRules, MechrevoBackendKind.None, null);
		bool ok = decision.Backend == expectedBackend && decision.RuleIndex == expectedRule && decision.DeclarationPassed;
		string line = scenario + " ⇒ 实际 " + decision.Backend + "(rule=#" + decision.RuleIndex + ", decl=" + (decision.DeclarationPassed ? "pass" : "fail") + ")";
		if (ok)
		{
			pass.Add(line + " · 期望 " + expectedBackend + "(rule=#" + expectedRule + ")");
		}
		else
		{
			fail.Add(line + " · 期望 " + expectedBackend + "(rule=#" + expectedRule + ")");
		}
	}

	private static void CheckNucUmiCpuVendor(List<string> pass, List<string> fail)
	{
		void Assert(string scenario, bool ok) => (ok ? pass : fail).Add(scenario);

		var intelNuc = MachineIdentity.ForTest(board: "LAPKC71F", gcuInstalled: true,
			generation: "Gen30", processorVendor: CpuVendorKind.Intel);
		var intelUmi = MachineIdentity.ForTest(model: "UMI Series", generation: "Gen30",
			gcuInstalled: true, processorVendor: CpuVendorKind.Intel);
		var amdUmi = MachineIdentity.ForTest(model: "UMI AMD Series", generation: "Gen30",
			gcuInstalled: true, gcuVariant: "30", processorVendor: CpuVendorKind.Amd);
		var amdNucName = MachineIdentity.ForTest(board: "LAPKC71F", model: "NUC X15",
			processorVendor: CpuVendorKind.Amd);
		var unknownCpu = MachineIdentity.ForTest(board: "LAPKC71F", model: "UMI NUC X15");

		Check("Intel NUC + GCU 登记 ⇒ NucUmiLocal", MechrevoBackendKind.NucUmiLocal, 5, intelNuc, pass, fail);
		Check("Intel UMI ⇒ NucUmiLocal", MechrevoBackendKind.NucUmiLocal, 5, intelUmi, pass, fail);
		Check("AMD UMI ⇒ 通用同方 GCU", MechrevoBackendKind.Gcu, 3, amdUmi, pass, fail);
		Assert("AMD UMI 归通用同方 30 系",
			amdUmi.TongfangFamily && !amdUmi.IsUmi && !amdUmi.IsIntelNuc && amdUmi.IsGenericTongfang30(amdUmi.GcuVariant));
		Assert("变体缺失可按 30 系显卡识别，已知 40/50 变体优先",
			amdUmi.IsGenericTongfang30("") && !amdUmi.IsGenericTongfang30("40") && !amdUmi.IsGenericTongfang30("50"));
		Assert("Intel NUC/UMI 不属于通用同方 30 系",
			intelUmi.IsUmi && !intelNuc.IsGenericTongfang30("30") && !intelUmi.IsGenericTongfang30("30"));
		var localReady = RouteAvailability.None with { NucLocalReady = true };
		Assert("AMD 或未知厂商不能因型号、板号或本地就绪进入 NUC/UMI",
			!amdNucName.IsIntelNuc && !unknownCpu.IsUmi && !unknownCpu.IsIntelNuc
			&& !Evaluate(amdNucName, RouteFact.NucLocalReady, localReady)
			&& !Evaluate(unknownCpu, RouteFact.NucLocalReady, localReady));

		var registry = ModelRegistryData.Load();
		Assert("NUC/UMI 声明要求 Intel 处理器",
			registry.MatchManifest(intelNuc, out _)?.Id == "umi-nuc"
			&& registry.MatchManifest(amdNucName, out _)?.Id != "umi-nuc"
			&& registry.MatchManifest(unknownCpu, out _)?.Id != "umi-nuc");
	}

    private static void CheckIp3Protocol(List<string> pass, List<string> fail)
    {
        void Check(string what, bool ok) => (ok ? pass : fail).Add("IP3 " + what);
        foreach (var (mode, raw) in new[]
        {
            (MROToolkit.Mode.ConsoleOperatingMode.Office, 2),
            (MROToolkit.Mode.ConsoleOperatingMode.Gaming, 0),
            (MROToolkit.Mode.ConsoleOperatingMode.Turbo, 1)
        })
        {
            int operatingMode = (int)mode;
            Check($"功耗档 {mode} 双向映射 WMI={raw}",
                Ip3Wmi.EncodeOperatingMode(operatingMode) == (uint)raw
                && Ip3Wmi.DecodeOperatingMode(raw) == operatingMode);
        }
        Check("拒绝自定义档和未知 WMI 编号",
            Ip3Wmi.EncodeOperatingMode((int)MROToolkit.Mode.ConsoleOperatingMode.Customize) == null
            && Ip3Wmi.EncodeOperatingMode(-1) == null
            && Ip3Wmi.DecodeOperatingMode(3) == null && Ip3Wmi.DecodeOperatingMode(255) == null);
        Check("BIOS 和板号协议优先级",
            Ip3Wmi.ResolveProtocol("IP3_ARN39_MB_V21", "ARN39P223") == Ip3FirmwareProtocol.Arn39P
            && Ip3Wmi.ResolveProtocol("IP3_ARN39_MB_V21", "V2.23") == Ip3FirmwareProtocol.Arn39P
            && Ip3Wmi.ResolveProtocol("IP3_ARN39_MB_V21", "V2.31") == Ip3FirmwareProtocol.Arn39P
            && Ip3Wmi.ResolveProtocol("IP3_ARN39_MB_V21", "ARN39P231") == Ip3FirmwareProtocol.Arn39P
            && Ip3Wmi.ResolveProtocol("ARN39P", "") == Ip3FirmwareProtocol.Arn39P
            && Ip3Wmi.ResolveProtocol("IP3_ARN39_MB_V21", "ARN39-H108") == Ip3FirmwareProtocol.Arn39H108
            && Ip3Wmi.ResolveProtocol("ARN39-H", "1.08") == Ip3FirmwareProtocol.Arn39H108
            && Ip3Wmi.ResolveProtocol("ARN39-H", "2.31") == Ip3FirmwareProtocol.ObserveOnly
            && Ip3Wmi.ResolveProtocol("ARN39P", "ARN39-H109") == Ip3FirmwareProtocol.ObserveOnly
            && Ip3Wmi.ResolveProtocol("WUJIE 14", "2.17") == Ip3FirmwareProtocol.ObserveOnly
            && Ip3Wmi.ResolveProtocol("IP3_ARN39_MB_V21", "") == Ip3FirmwareProtocol.ObserveOnly);
        MachineIdentity wujie14Plus = MachineIdentity.ForTest(board: "WUJIE 14", model: "WUJIE 14",
            hasIp3AcpiDevices: true) with { Bios = "2.17" };
        Check("无界 14+ BIOS 2.17 探测范围",
            Ip3Wmi.CanProbeWujie14Plus(wujie14Plus, isAmd: true)
            && Ip3Wmi.CanProbeWujie14Plus(wujie14Plus with { Bios = "V2.31" }, isAmd: true)
            && !Ip3Wmi.CanProbeWujie14Plus(wujie14Plus, isAmd: false)
            && !Ip3Wmi.CanProbeWujie14Plus(wujie14Plus with { Bios = "2.16" }, isAmd: true)
            && !Ip3Wmi.CanProbeWujie14Plus(wujie14Plus with { WujieBoard = WujieBoardKind.None }, isAmd: true));
        Check("U4 写入 1/2/3 及歧义回读",
            Ip3Wmi.EncodeOperatingMode(0, Ip3FirmwareProtocol.Arn39H108) == 1
            && Ip3Wmi.EncodeOperatingMode(1, Ip3FirmwareProtocol.Arn39H108) == 2
            && Ip3Wmi.EncodeOperatingMode(2, Ip3FirmwareProtocol.Arn39H108) == 3
            && Ip3Wmi.EncodeOperatingMode(3, Ip3FirmwareProtocol.Arn39H108) == null
            && Ip3Wmi.EncodeOperatingMode(0, Ip3FirmwareProtocol.ObserveOnly) == null
            && Ip3Wmi.DecodeOperatingMode(1, Ip3FirmwareProtocol.Arn39H108) == 0
            && Ip3Wmi.DecodeOperatingMode(2, Ip3FirmwareProtocol.Arn39H108) == null
            && Ip3Wmi.DecodeOperatingMode(3, Ip3FirmwareProtocol.Arn39H108) == 2);
        Check("U4 切档通知解析",
            Ip3Wmi.DecodePowerEvent(new byte[] { 1, 0x11 }) == 0
            && Ip3Wmi.DecodePowerEvent(new byte[] { 1, 0x12 }) == 1
            && Ip3Wmi.DecodePowerEvent(new byte[] { 1, 0x13 }) == 2
            && Ip3Wmi.DecodePowerEvent(new byte[] { 1, 0x09 }) == null);
        Check("无界 V2.23 背光通知",
            Ip3Wmi.BacklightEvent(new byte[] { 1, 0x09, 0xFF }) == 0
            && Ip3Wmi.BacklightEvent(new byte[] { 1, 0x08 }) == 1
            && Ip3Wmi.BacklightEvent(new byte[] { 1, 0x07 }) == 2
            && Ip3Wmi.BacklightEvent(new byte[] { 0, 0x07 }) == null
            && Ip3Wmi.BacklightEvent(new byte[] { 1, 3 }) == null);
        Check("背光 0/低/高 WMI 参数", Ip3Wmi.BacklightInput(0) == 0x00E203u
            && Ip3Wmi.BacklightInput(1) == 0x5CE203u && Ip3Wmi.BacklightInput(2) == 0xB8E203u
            && Ip3Wmi.BacklightInput(3) == null);
        Check("背光回读", Ip3Wmi.DecodeBacklight("E203,00") == 0
            && Ip3Wmi.DecodeBacklight("E203,0x5C") == 1 && Ip3Wmi.DecodeBacklight("E203,b8") == 2
            && Ip3Wmi.DecodeBacklight("0x00,0x5C,0x00,0x00,0x00,0x00,0x00,0x00") == 1
            && Ip3Wmi.DecodeBacklight("0xFF,0x00,0x00,0x00,0x00,0x00,0x00,0x00") == null
            && Ip3Wmi.DecodeBacklight("E203,FF") == null && Ip3Wmi.DecodeBacklight("error") == null);
        Check("亮度滑块 0 到 4", Ip3Wmi.UiBacklightLevel(0) == 0 && Ip3Wmi.UiBacklightLevel(1) == 1
            && Ip3Wmi.UiBacklightLevel(2) == 1 && Ip3Wmi.UiBacklightLevel(3) == 2 && Ip3Wmi.UiBacklightLevel(4) == 2);
        Check("键盘按机型探测，不依赖 BIOS 版本",
            new[] { "", "2.17", "V2.23", "ARN39P231" }.All(bios =>
                Ip3Wmi.CanProbeKeyboard(wujie14Plus with { Bios = bios }, isAmd: true)
                && Ip3Wmi.CanProbeKeyboard(MachineIdentity.ForTest(board: "IP3_ARN39_MB_V21") with { Bios = bios }, isAmd: true))
            && Ip3Wmi.CanProbeKeyboard(MachineIdentity.ForTest(board: "ARN39P-TF"), isAmd: true)
            && Ip3Wmi.CanProbeKeyboard(MachineIdentity.ForTest(board: "ARN39", model: "WUJIE 14"), isAmd: true)
            && !Ip3Wmi.CanProbeKeyboard(wujie14Plus, isAmd: false)
            && !Ip3Wmi.CanProbeKeyboard(wujie14Plus with { WujieBoard = WujieBoardKind.None }, isAmd: true)
            && !Ip3Wmi.CanProbeKeyboard(MachineIdentity.ForTest(board: "ARN39-H", model: "U4B"), isAmd: true)
            && !Ip3Wmi.CanProbeKeyboard(MachineIdentity.ForTest(board: "T140_PHX", model: "WUJIE14 PRO"), isAmd: true));
        Check("键盘快捷开关 WMI 状态帧", Ip3Wmi.DecodeKeyboardRegister("0x00,0x01,0x00,0x00,0x00,0x00,0x00,0x00") == 1
            && Ip3Wmi.DecodeKeyboardRegister("00,FF,00,00,00,00,00,00") == 0xFF
            && Ip3Wmi.DecodeKeyboardRegister("FF,00,00,00,00,00,00,00") == null
            && Ip3Wmi.DecodeKeyboardRegister("E203,00") == null);
        Check("热键事件帧", Ip3Wmi.IsPowerEvent(new byte[] { 1, 0x11 })
            && Ip3Wmi.IsPowerEvent(new byte[] { 1, 0x12 }) && Ip3Wmi.IsPowerEvent(new byte[] { 1, 0x13 })
            && !Ip3Wmi.IsPowerEvent(new byte[] { 1, 0x14 }) && !Ip3Wmi.IsPowerEvent(new byte[] { 1 })
            && Ip3Wmi.BacklightEvent(new byte[] { 1, 3, 0 }) == 0
            && Ip3Wmi.BacklightEvent(new byte[] { 1, 3, 1 }) == 1
            && Ip3Wmi.BacklightEvent(new byte[] { 1, 3, 2 }) == 2
            && Ip3Wmi.BacklightEvent(new byte[] { 1, 3, 3 }) == null
            && Ip3Wmi.BacklightEvent(new byte[] { 1, 2, 0x11 }) == null);
        Check("性能档优先明确回读，H108 歧义值使用有效通知",
            Ip3Wmi.ResolveReportedMode(0, Ip3FirmwareProtocol.Arn39P, 2) == 1
            && Ip3Wmi.ResolveReportedMode(1, Ip3FirmwareProtocol.Arn39H108, 2) == 0
            && Ip3Wmi.ResolveReportedMode(2, Ip3FirmwareProtocol.Arn39H108, 2) == 2
            && Ip3Wmi.ResolveReportedMode(2, Ip3FirmwareProtocol.Arn39H108, 0) == null
            && Ip3Wmi.ResolveReportedMode(2, Ip3FirmwareProtocol.Arn39H108, null) == null);
        Check("风扇计数换算区分停转和无效值",
            Ip3Wmi.DecodeFanCounter(0x02, 0x00) == 4211
            && Ip3Wmi.DecodeFanCounter(0x00, 0x00) == 0
            && Ip3Wmi.DecodeFanCounter(0x40, 0x00) == 0
            && Ip3Wmi.DecodeFanCounter(0xFF, 0xFF) == -1
            && Ip3Wmi.DecodeFanCounter(0x00, 0x04) == -1);
        var arn39p = MachineIdentity.ForTest(board: "IP3_ARN39P-TF");
        Check("IP3 风扇写入按模具门控，不依赖 BIOS 版本",
            new[] { "", "2.17", "V2.23", "2.31", "ARN39P240" }.All(bios =>
                Ip3FanProfile.Matches(wujie14Plus with { Bios = bios }, amd: true)
                && Ip3FanProfile.Matches(arn39p with { Bios = bios }, amd: true))
            && !Ip3FanProfile.Matches(wujie14Plus, amd: false)
            && !Ip3FanProfile.Matches(wujie14Plus with { WujieBoard = WujieBoardKind.None }, amd: true)
            && !Ip3FanProfile.Matches(MachineIdentity.ForTest(board: "ARN39-H", model: "U4B"), amd: true)
            && !Ip3FanProfile.Matches(MachineIdentity.ForTest(board: "ARN39_MB_V21", model: "WUJIE 14"), amd: true)
            && !Ip3FanProfile.Matches(MachineIdentity.ForTest(board: "T140_PHX", model: "WUJIE14 PRO"), amd: true));
        byte[] temperatures = [40, 80];
        int[] percentages = [0, 100];
        Check("IP3 风扇 PWM 插值及上下限",
            Ip3FanProfile.Target(temperatures, percentages, 20) == Ip3FanProfile.MinRunningPwm
            && Ip3FanProfile.Target(temperatures, percentages, 60) == Ip3FanProfile.MaxPwm / 2
            && Ip3FanProfile.Target(temperatures, percentages, 100) == Ip3FanProfile.MaxPwm);
    }

	private static void CheckIp3SmuPlan(List<string> pass, List<string> fail)
	{
		var identity = MachineIdentity.ForTest(board: "WUJIE 14", model: "WUJIE 14", generation: "NoDgpu", hasIp3AcpiDevices: true);
		bool eligible = WujieSmuGate.IsIp3SmuCandidate(identity, isAmd: true)
			&& !WujieSmuGate.IsIp3SmuCandidate(identity, isAmd: false)
			&& !WujieSmuGate.IsIp3SmuCandidate(identity with { GpuGeneration = "Unknown" }, isAmd: true)
			&& !WujieSmuGate.IsIp3SmuCandidate(identity with { WujieBoard = WujieBoardKind.None }, isAmd: true);
		(eligible ? pass : fail).Add("IP3 软件自定义候选要求 AMD 核显机型");

		var caps = new PerfModeCapabilities
		{
			SupportsFirmwareSlot = false,
			SupportsWmiPowerFields = true,
			SupportsSmuPowerControls = true,
			SupportsPl1 = true,
			SupportsPl2 = true,
			SupportsTcc = true,
			WujieSmuLocalOnly = true,
			KeepBuiltInModeSwitch = true
		};
		var custom = new PerfModeDefinition("custom1", PerfModeKind.Custom, null,
			PerfModeSettings.Default with { Pl1 = 35, Pl2 = 45, TccOn = true, TccTarget = 85 });
		var customSteps = PerfModeApplyPlanner.Build(custom, new FirmwareSlotPlan(0, true, "offline check"), caps, includeSwitch: true);
		var powerFields = customSteps.Where(s => s.Kind == PerfApplyStepKind.WriteFirmwareField).Select(s => s.WireKey);
		bool customOk = powerFields.SequenceEqual(new[] { "PL1", "PL2", "CpuTccOffset" })
			&& !customSteps.Any(s => s.Kind is PerfApplyStepKind.SwitchFirmwareSlot or PerfApplyStepKind.SwitchBuiltIn);
		(customOk ? pass : fail).Add("IP3 软件自定义生成 SMU 功耗和温度步骤，无固件档位写入");

		var builtIn = new PerfModeDefinition("balanced", PerfModeKind.Balanced, null, PerfModeSettings.Default);
		var builtInSteps = PerfModeApplyPlanner.Build(builtIn, null, caps, includeSwitch: true);
		bool builtInOk = builtInSteps.Any(s => s.Kind == PerfApplyStepKind.SwitchBuiltIn);
		(builtInOk ? pass : fail).Add("IP3 软件自定义可用时，内置档仍走固件切换");
	}

	private static void CheckIp3Manifest(List<string> pass, List<string> fail)
	{
		var registry = ModelRegistryData.Load();
		const string id = "IP3_ARN39";
		foreach ((string board, string model, bool hasIp3AcpiDevices, string? expectedId) in new[]
		{
			("IP3_ARN39", "WUJIE14", false, (string?)id),
			("arn39-rev2", "", false, id),
			("ARN39P-F", "ZhongYan U4-7840", false, id),
			("WUJIE 14", "WUJIE 14", true, id),
			("T140_PHX", "WUJIE14 PRO", false, "baolongda-t14-wujie14"),
			("WUJIE14-GX6HRXL", "WUJIE 14X Pro", false, "wujie-x"),
			("WUJIE 14", "WUJIE 14", false, (string?)null)
		})
		{
			MachineIdentity identity = MachineIdentity.ForTest(board: board, model: model, hasIp3AcpiDevices: hasIp3AcpiDevices);
			MachineManifest? manifest = registry.MatchManifest(identity, out _);
			bool matches = manifest?.Id == expectedId;
			if (expectedId == id && manifest != null)
			{
				matches &= manifest.Profile == null;
				matches &= !manifest.Decide("performanceMode", "ip3-wmi").Blocks;
				matches &= !manifest.Decide("keyboardBacklight", "ip3-wmi").Blocks;
				matches &= manifest.Decide("customMode", "smu").Kind == ChannelDecisionKind.Supported;
				matches &= manifest.Decide("fnkey", "ip3-wmi").Kind == ChannelDecisionKind.Supported;
				matches &= manifest.Decide("backlightAlways", "ip3-wmi").Kind == ChannelDecisionKind.Supported;
				matches &= manifest.Decide("fanRpm", "ip3-lpc").Kind == ChannelDecisionKind.Supported;
				matches &= manifest.Decide("fanCurve", "ip3-wmi").Kind == ChannelDecisionKind.Supported;
				matches &= manifest.Decide("fanBoost", "ip3-wmi").Kind == ChannelDecisionKind.Supported;
				foreach (string feature in new[] { "plCustom", "chargeLimit", "controlMode" })
				{
					matches &= manifest.Decide(feature, "ec", "gcu", "wujie-smu", "wmi-mailbox").Kind == ChannelDecisionKind.Absent;
				}
			}
			(matches ? pass : fail).Add($"IP3 声明边界（{board}/{model}）⇒ {manifest?.Id ?? "无"}");
		}
	}

	private static void CheckDeclaration(MachineIdentity identity, List<string> pass, List<string> fail)
	{
		BackendRouteDecision decision = Decide(identity, BuiltInRules, MechrevoBackendKind.None, null);
		if (decision.DeclarationPassed)
		{
			pass.Add("能力声明 pass：" + decision.Backend + " rule=#" + decision.RuleIndex);
		}
		else
		{
			fail.Add("能力声明 fail：" + decision.Backend + " rule=#" + decision.RuleIndex + " machine=" + identity.Summary);
		}
	}

	private const string ValidRuleJson =
		"{\"version\":1,\"rules\":[{\"index\":1,\"backend\":\"Baolongda\",\"description\":\"t\",\"conditions\":[{\"fact\":\"BaolongdaWhitelisted\"}]}]}";

	private const string NegatedRuleJson =
		"{\"version\":1,\"rules\":[{\"index\":1,\"backend\":\"Gcu\",\"conditions\":[{\"fact\":\"GcuServiceInstalled\",\"expected\":false}]}]}";

	private static void CheckRuleParse(string scenario, string json, bool expectFile, string expectErrorFragment,
		int expectRuleCount, List<string> pass, List<string> fail)
	{
		BackendRuleStore.RuleTable table = BackendRuleStore.Parse(json, BuiltInRules, MechrevoBackendKind.None, "");
		string expectedSource = expectFile ? "file" : "built-in";
		bool ok = string.Equals(table.Source, expectedSource, StringComparison.Ordinal)
			&& table.Rules.Length == expectRuleCount
			&& (expectErrorFragment == null || (table.Error ?? "").Contains(expectErrorFragment, StringComparison.Ordinal));
		string line = scenario + " ⇒ 来源=" + table.Source + " 条数=" + table.Rules.Length
			+ (string.IsNullOrEmpty(table.Error) ? "" : " 错误=" + table.Error)
			+ " · 期望 来源=" + expectedSource + " 条数=" + expectRuleCount;
		if (ok)
		{
			pass.Add(line);
		}
		else
		{
			fail.Add(line);
		}
	}

	private static void CheckExplain(string scenario, MachineIdentity identity, List<string> pass, List<string> fail)
	{
		string text = Explain(identity);
		int stars = (text.Length - text.Replace("★ 采用", "").Length) / "★ 采用".Length;
		bool factValuesShown = text.Contains("BaolongdaWhitelisted=", StringComparison.Ordinal)
			&& text.Contains("GcuServiceInstalled=", StringComparison.Ordinal);
		string line = scenario + " ⇒ 采用标记=" + stars + " 次 · 条件取值=" + (factValuesShown ? "有" : "缺")
			+ " · 期望 采用标记=1 次 · 条件取值=有";
		if (stars == 1 && factValuesShown)
		{
			pass.Add(line);
		}
		else
		{
			fail.Add(line + " · 实际文本=" + text.Replace("\r", "").Replace("\n", " / "));
		}
	}
}
