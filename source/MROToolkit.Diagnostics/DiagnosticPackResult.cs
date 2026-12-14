using System.Collections.Generic;

namespace MROToolkit.Diagnostics;

internal sealed record DiagnosticPackResult(string ZipPath, IReadOnlyList<string> Entries, long SizeBytes);
