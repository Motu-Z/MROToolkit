using System;
using MROToolkit;
using MROToolkit.Diagnostics;
using MROToolkit.Hardware;

namespace MROToolkit.Desktop.Services;

internal static class StartupDiagnosticsService
{

    internal static void Run()
    {
        Try(UiQaShowAll.LogStartupState, "UiQaShowAll");
        Try(Force30Perf.LogStartupState, "Force30Perf");
        Try(LightCompatibilitySwitches.LogStartupState, "LightCompatibilitySwitches");
        Try(KeyboardCtrlPublishSwitch.LogStartupState, "KeyboardCtrlPublishSwitch");
        Try(KeyboardCtrlBlockCountSwitch.LogStartupState, "KeyboardCtrlBlockCountSwitch");
        Try(MachineCodeProbe.LogStartupState, "MachineCodeProbe");
        // ModelScope：基线里 MigrateToModelScope 全库 0 调用（见 ModelScopeDiagnosticsService 注释），
        // 这里只补一行只读诊断，不迁移、不写配置 —— 避免与将来 Core 化后的迁移重复。
        Try(ModelScopeDiagnosticsService.LogStatus, "ModelScope");
    }

    private static void Try(Action action, string name)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[diag] 启动诊断 " + name + " 失败（不影响启动）：" + ex.GetType().Name + " " + ex.Message);
        }
    }
}
