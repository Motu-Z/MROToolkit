using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MROToolkit.Mode;
// **PL1 ≤ PL2 ≤ PL4 联动约束的唯一事实来源**（ 纯函数： 不读硬件、 不打日志、 无副作用）。
internal static class PowerLimitOrder
{
	internal static int CustomPl4HeadroomWatts(bool isAmd) => isAmd ? 0 : 20;

	internal enum Field
	{
		Pl1,
		Pl2,
		Pl4
	}

	internal readonly record struct Range(int Min, int Max)
	{
		internal bool Usable => Max > Min;

		internal int Clamp(int value)
		{
			return Math.Clamp(value, Min, Max);
		}

		internal static Range Unbounded => new Range(int.MinValue, int.MaxValue);
	}

	internal readonly record struct Change(Field Field, int From, int To);

	internal static bool TryLink(
		Field? changed,
		int? pl1,
		int? pl2,
		int? pl4,
		Range pl1Range,
		Range pl2Range,
		Range pl4Range,
		out int? linkedPl1,
		out int? linkedPl2,
		out int? linkedPl4,
		out IReadOnlyList<Change> changes,
		out string reason)
	{
		int? a = Known(pl1);
		int? b = Known(pl2);
		int? c = Known(pl4);

		a = a.HasValue ? pl1Range.Clamp(a.Value) : null;
		b = b.HasValue ? pl2Range.Clamp(b.Value) : null;
		c = c.HasValue ? pl4Range.Clamp(c.Value) : null;
		int? originalA = a;
		int? originalB = b;
		int? originalC = c;

		if (changed == Field.Pl2)
		{

			if (a.HasValue && b.HasValue && b.Value < a.Value)
			{
				a = b;
			}
		}
		else if (changed == Field.Pl1)
		{

			if (a.HasValue && b.HasValue && a.Value > b.Value)
			{
				b = pl2Range.Clamp(a.Value);
				if (b.Value < a.Value)
				{

					a = b;
				}
				if (c.HasValue && c.Value < b.Value)
				{

					c = pl4Range.Clamp(b.Value);
					if (c.Value < b.Value)
					{
						b = c;
						if (a.HasValue && a.Value > b.Value)
						{
							a = b;
						}
					}
				}
			}
		}
		else if (changed == Field.Pl4)
		{

			if (b.HasValue && c.HasValue && c.Value < b.Value)
			{
				b = pl2Range.Clamp(c.Value);
				if (a.HasValue && a.Value > b.Value)
				{
					a = b;
				}
			}
		}

		for (int pass = 0; pass < 3; pass++)
		{
			bool moved = false;
			if (a.HasValue && b.HasValue && a.Value > b.Value)
			{
				a = b;
				moved = true;
			}
			if (b.HasValue && c.HasValue && c.Value < b.Value)
			{
				b = pl2Range.Clamp(c.Value);
				moved = true;
			}
			if (!moved)
			{
				break;
			}
		}

		a = a.HasValue ? pl1Range.Clamp(a.Value) : null;
		b = b.HasValue ? pl2Range.Clamp(b.Value) : null;
		c = c.HasValue ? pl4Range.Clamp(c.Value) : null;
		if (a.HasValue && b.HasValue && a.Value > b.Value)
		{
			a = b;
		}
		if (b.HasValue && c.HasValue && c.Value < b.Value)
		{
			b = c;
		}
		if (a.HasValue && b.HasValue && a.Value > b.Value)
		{
			a = b;
		}

		// ── ④ 结果 + 变化列表 + 原因 ──
		linkedPl1 = a;
		linkedPl2 = b;
		linkedPl4 = c;
		List<Change> list = new List<Change>(3);
		if (a.HasValue && originalA.HasValue && a.Value != originalA.Value)
		{
			list.Add(new Change(Field.Pl1, originalA.Value, a.Value));
		}
		if (b.HasValue && originalB.HasValue && b.Value != originalB.Value)
		{
			list.Add(new Change(Field.Pl2, originalB.Value, b.Value));
		}
		if (c.HasValue && originalC.HasValue && c.Value != originalC.Value)
		{
			list.Add(new Change(Field.Pl4, originalC.Value, c.Value));
		}
		changes = list;
		reason = changed switch
		{
			Field.Pl1 => a.HasValue ? "因 PL1=" + a.Value.ToString(CultureInfo.InvariantCulture) : "因 PL1",
			Field.Pl2 => b.HasValue ? "因 PL2=" + b.Value.ToString(CultureInfo.InvariantCulture) : "因 PL2",
			Field.Pl4 => c.HasValue ? "因 PL4=" + c.Value.ToString(CultureInfo.InvariantCulture) : "因 PL4",
			_ => "保持 PL1 ≤ PL2 ≤ PL4"
		};
		bool ok;
		if (a.HasValue && b.HasValue && c.HasValue)
		{
			ok = a.Value <= b.Value && b.Value <= c.Value;
		}
		else if (a.HasValue && b.HasValue)
		{
			ok = a.Value <= b.Value;
		}
		else if (b.HasValue && c.HasValue)
		{
			ok = b.Value <= c.Value;
		}
		else
		{
			ok = true;
		}
		return ok;
	}

	internal static string Describe(IReadOnlyList<Change> changes, string reason)
	{
		if (changes == null || changes.Count == 0)
		{
			return string.Empty;
		}
		StringBuilder sb = new StringBuilder("[pl] 联动：");
		for (int i = 0; i < changes.Count; i++)
		{
			if (i > 0)
			{
				sb.Append("、");
			}
			Change change = changes[i];
			sb.Append(Name(change.Field)).Append(' ').Append(change.From.ToString(CultureInfo.InvariantCulture))
				.Append('→').Append(change.To.ToString(CultureInfo.InvariantCulture));
		}
		if (!string.IsNullOrEmpty(reason))
		{
			sb.Append("（").Append(reason).Append('）');
		}
		return sb.ToString();
	}

	internal static string Name(Field field)
	{
		return field switch
		{
			Field.Pl1 => "PL1",
			Field.Pl2 => "PL2",
			Field.Pl4 => "PL4",
			_ => field.ToString()
		};
	}

	private static int? Known(int? value)
	{
		return (value.HasValue && value.Value > 0) ? value : null;
	}
}
