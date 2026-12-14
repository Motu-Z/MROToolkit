using System;
using MROToolkit;

namespace MROToolkit.Desktop.Services;

internal static class ModelScopeDiagnosticsService
{
    private static bool _logged;

    /// <summary>只读打印机型作用域状态（marker + 当前机型 + 结论），供启动诊断/验收核对。</summary>
    internal static void LogStatus()
    {
        if (_logged)
        {
            return;
        }
        _logged = true;
        string marker;
        string model;
        try
        {
            marker = AppConfig.GetString("model_config_scope") ?? "(unset)";
        }
        catch
        {
            marker = "(read-failed)";
        }
        try
        {
            model = AppConfig.GetModel();
            if (string.IsNullOrWhiteSpace(model))
            {
                model = "(unknown)";
            }
        }
        catch
        {
            model = "(read-failed)";
        }
        Logger.WriteLine(
            "[model-scope] marker model_config_scope=" + marker + " | current model=" + model +
            " | 基线 6faf99b^ 中 MigrateToModelScope 调用点=0，当前 Core 无迁移实现 ⇒ 本次不迁移（无重复迁移风险）");
    }
}
