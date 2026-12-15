using System.Text.RegularExpressions;

namespace MROToolkit.Mode;

public sealed record PerfApplyStepOutcome(PerfApplyStep Step, PerfApplyResult Result, string Detail = "")
{
	public override string ToString()
	{
		return Friendly(Step?.ToString() + " -> " + Result.ToString() + (string.IsNullOrEmpty(Detail) ? "" : (" (" + Detail + ")")));
	}

	internal static string Friendly(string? text)
	{
		if (string.IsNullOrEmpty(text))
		{
			return string.Empty;
		}
		string cleaned = Regex.Replace(text, @"\s*[\(\[]?\s*0x[0-9A-Fa-f]{1,4}(\s*[/,·]\s*0x[0-9A-Fa-f]{1,4})*\s*[\)\]]?", " ");
		cleaned = Regex.Replace(cleaned, @"\bEC\s*(RAM|寄存器|地址)\b", "EC");
		cleaned = Regex.Replace(cleaned, @"\s{2,}", " ").Trim();
		cleaned = cleaned.Replace("->", "⇒");

		cleaned = cleaned.Replace("Confirmed", "已应用")
			.Replace("Sent", "已应用（未验证）")
			.Replace("Failed", "未应用")
			.Replace("Stale", "已应用（未验证）");
		return cleaned;
	}
}
