using System.Collections.Generic;

namespace MROToolkit.Contracts;

//   * FMax —— FMax（PBO 最大频率）能力 + **只读**回读结果（见 CpuFMaxProbe）。
//     它**不是**下拉列表里的一个 CpuTuningOption：FMax 在 CPU 调节页上是一行独立控件，

internal sealed record CpuTuningProbe(
	string Cpu,
	string StatusKey,
	string Detail,
	IReadOnlyList<CpuTuningOption> Options,
	CpuFMaxProbe? FMax = null);
