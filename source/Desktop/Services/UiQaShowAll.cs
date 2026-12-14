using System;
using MROToolkit;

namespace MROToolkit.Desktop.Services;

internal static class UiQaShowAll
{

    internal const string EnvironmentVariable = "LMECHREVO_UI_QA";

    /// <summary>等价的 config.json 键名（值为 1 视为打开；0 / 缺失 / 其它值视为关闭）。</summary>
    internal const string ConfigKey = "ui_qa";

    private static bool? _enabled;

    private static bool _startupLogged;

    internal static bool Enabled
    {
        get
        {
            bool? enabled = _enabled;
            if (!enabled.HasValue)
            {
                enabled = Read();
                _enabled = enabled;
            }
            return enabled.Value;
        }
    }

    /// <summary>启动时打一行状态日志（默认 OFF 也打），供验收从日志确认「开关当前是否生效」。</summary>
    internal static void LogStartupState()
    {
        if (_startupLogged)
        {
            return;
        }
        _startupLogged = true;
        string processValue = ReadRaw(EnvironmentVariable, EnvironmentVariableTarget.Process);
        string userValue = ReadRaw(EnvironmentVariable, EnvironmentVariableTarget.User);
        Logger.WriteLine(
            $"[qa] UI QA show-all = {(Enabled ? "ON" : "OFF")} | {EnvironmentVariable}: " +
            $"process={(processValue.Length == 0 ? "(unset)" : processValue)} " +
            $"user={(userValue.Length == 0 ? "(unset)" : userValue)} | " +
            $"config {ConfigKey}={AppConfig.Get(ConfigKey, 0)} | 仅影响显示，不改任何行为/取值/命令");
    }

    private static string ReadRaw(string name, EnvironmentVariableTarget target)
    {
        try
        {
            return Environment.GetEnvironmentVariable(name, target) ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static bool Read()
    {
        // ① 进程环境变量：当前进程自己带上的值（命令行里 set 过、或由父进程继承来的）。
        if (IsOn(ReadRaw(EnvironmentVariable, EnvironmentVariableTarget.Process)))
        {
            return true;
        }

        if (IsOn(ReadRaw(EnvironmentVariable, EnvironmentVariableTarget.User)))
        {
            return true;
        }
        // ③ 等价的 config.json 键（不方便设环境变量时的备用路径）。
        try
        {
            return AppConfig.Get(ConfigKey, 0) == 1;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsOn(string raw)
    {
        string text = (raw ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return false;
        }
        if (text == "1")
        {
            return true;
        }
        return text.Equals("true", StringComparison.OrdinalIgnoreCase)
            || text.Equals("yes", StringComparison.OrdinalIgnoreCase)
            || text.Equals("on", StringComparison.OrdinalIgnoreCase);
    }
}
