using System.Collections.Generic;

namespace MROToolkit.Contracts;

//   * CoreReadback        —— 逐核回读值（CO 步数）。只在 Probe() 里读一次填进来，**绝不轮询**。
//   * ReadbackNoteKey     —— Current 为 null 时 UI 要显示的 resx 键
//                            （"该平台没有回读命令" / "读取失败"；null = 用旧的 CpuTuneNoReadback）。

//   * PerCoreWrite        —— 该选项有没有**每核**写路径（命令号见 RyzenSmuService.CurvePerCoreCommand）。

//                            或 SKU 层级没放行）。

//                            仍然只为**展示/门控**服务：真正的写入判定在 RuntimeCpuTuning 里，
//                            CanWrite 与 PerCoreWrite 都要为真才允许写。
internal sealed record CpuTuningOption(
	string Id,
	string LabelKey,
	decimal Minimum,
	decimal Maximum,
	string Unit,
	decimal? Current,
	bool CanWrite,
	IReadOnlyList<int>? CoreReadback = null,
	string? ReadbackNoteKey = null,
	bool PerCoreWrite = false,

	// 写不写由协议能力决定，SKU 只解释现象，不再拦写入。
	string? Note = null);
