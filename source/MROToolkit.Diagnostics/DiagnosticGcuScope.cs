using System;
using System.Text.RegularExpressions;
using MROToolkit.Hardware;

namespace MROToolkit.Diagnostics;

internal static class DiagnosticGcuScope
{
	internal static bool IsApplicable()
	{
		if (GcuEcMode.IsEcMode)
			return false;

		MechrevoBackendKind activeBackend = Program.hw?.ActiveBackend ?? MechrevoBackendKind.None;
		if (activeBackend is not (MechrevoBackendKind.None or MechrevoBackendKind.Gcu))
			return false;

		MachineIdentity identity = BackendRouter.LastDecision?.Identity ?? MachineIdentity.CollectForDiagnostics(includeGcuFacts: false);
		return identity.TongfangFamily
			&& (GcuEcMode.GcuServiceKeyExists("GCUBridge") || GcuEcMode.GcuServiceKeyExists("GCUService"));
	}

	private static readonly Regex SummaryFields = new(@" · (?:gcuInstalled|gcuVariant|payload)=[^·|]*(?= · | \||$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
	private static readonly Regex LogFields = new(@" \| GCU 上报项目码=[^|]*(?= \||$)|\s+(?:gcuService=(?:True|False)|GCU=(?:是|否))(?=\s|$)|（GCU ?未连接）|GCU ?未连接，", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

	internal static string WithoutGcuFields(string text) => SummaryFields.Replace(text, "");

	internal static string WithoutGcuLogFields(string line) => LogFields.Replace(WithoutGcuFields(line), "");

	internal static bool IsConnectionLog(string line) =>
		line.Contains("[mqtt-route]", StringComparison.OrdinalIgnoreCase)
		|| line.Contains("[gcu-svc]", StringComparison.OrdinalIgnoreCase)
		|| line.Contains("[gcu]", StringComparison.OrdinalIgnoreCase)
		|| line.Contains("Hardware backend: GCU (MQTT)", StringComparison.OrdinalIgnoreCase)
		|| line.Contains("MQTT 断开", StringComparison.OrdinalIgnoreCase)
		|| line.Contains("MQTT 订阅", StringComparison.OrdinalIgnoreCase)
		|| line.Contains("MQTT CONNECT", StringComparison.OrdinalIgnoreCase)
		|| line.Contains("MQTT CONNACK", StringComparison.OrdinalIgnoreCase)
		|| line.Contains("MQTT SUBSCRIBE", StringComparison.OrdinalIgnoreCase)
		|| line.Contains("SwitchCustomProfile: GCU 未连接", StringComparison.OrdinalIgnoreCase);

	internal static bool IsDisconnectedText(string text) =>
		text.Contains("GCU 未连接", StringComparison.OrdinalIgnoreCase)
		|| text.Contains("GCU未连接", StringComparison.OrdinalIgnoreCase);
}
