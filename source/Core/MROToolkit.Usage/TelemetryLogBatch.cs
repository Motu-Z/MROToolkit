namespace MROToolkit.Usage;

// 一批待上传日志。Batch 是 32 位 GUID（N 格式），服务端按它去重；
// CrashStamp>0 表示该批次包含崩溃现场证据。
internal sealed record TelemetryLogBatch(string Id, string Ver, string Batch, string Log, long CrashStamp, int Errors);
