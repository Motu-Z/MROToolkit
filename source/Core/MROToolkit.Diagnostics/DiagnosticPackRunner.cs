using System;
using System.Threading.Tasks;

namespace MROToolkit.Diagnostics;

internal static class DiagnosticPackRunner
{
	internal static Task<DiagnosticPackResult> ExportAsync(string zipPath, DiagnosticPackInputs inputs)
	{

		// 包内日志从“最多 4×8 MiB”降到“最多 3×2 MiB”。
		return RunOffCallingThread(() => DiagnosticPackExporter.Export(zipPath, inputs, 2L * 1024L * 1024L));
	}

	internal static Task<T> RunOffCallingThread<T>(Func<T> work)
	{
		return Task.Run(work);
	}
}
