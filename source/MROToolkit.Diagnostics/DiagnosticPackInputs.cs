using System.Collections.Generic;

namespace MROToolkit.Diagnostics;

internal sealed record DiagnosticPackInputs(string Version, string ReleaseLabel, string SystemInfoText, IReadOnlyList<DiagnosticPackFile> LogFiles, IReadOnlyList<DiagnosticPackFile> ConfigFiles, string? CrashRingBufferText = null, string? LogLevel = null, string LogLevelSource = null, bool IncludeGcu = false);
