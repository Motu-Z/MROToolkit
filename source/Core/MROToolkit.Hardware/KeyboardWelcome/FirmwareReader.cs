using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MROToolkit.Hardware.KeyboardWelcome;

internal static class FirmwareReader
{
    internal const string VendorGuid = "{9f33f85c-13ca-4fd1-9c4a-96217722c593}";
    private const uint TokenAdjustPrivileges = 0x20, TokenQuery = 0x08, Enabled = 2;
    private const int NotAssigned = 1300;

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid { public uint Low; public int High; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges { public uint Count; public Luid Id; public uint Attributes; }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool LookupPrivilegeValue(string? system, string name, out Luid id);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(SafeAccessTokenHandle token, bool disableAll,
        ref TokenPrivileges requested, int size, out TokenPrivileges previous, out int returned);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern uint GetFirmwareEnvironmentVariableExW(string name, string guid, [Out] byte[] data,
        uint size, out uint attributes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool SetFirmwareEnvironmentVariableExW(string name, string guid, [In] byte[] data,
        uint size, uint attributes);

    internal static WelcomeSnapshot Read(Action<string> log) => WithPrivilege(() => ReadVariables(log));

    internal static WelcomeSnapshot Apply(WelcomeVariable.Change change, string backupPath, Action<string> log)
    {
        // 写前复核和提交之间避免文件与界面 I/O。
        var trace = new System.Text.StringBuilder();
        void Trace(string message) => trace.AppendLine($"{DateTime.Now:HH:mm:ss.fff}  {message}");
        try
        {
            return WithPrivilege(() => change.Apply(() => ReadVariables(Trace), data => WriteKeyboard(change.VariableName, data), backupPath, Trace));
        }
        finally
        {
            if (trace.Length > 0) log("NVRAM 写入过程\n" + trace.ToString().TrimEnd());
        }
    }

    private static void WriteKeyboard(string name, byte[] data)
    {
        if (name is not (WelcomeVariable.Name or WelcomeVariable.UniWillName))
            throw new InvalidOperationException("变量名称错误。");
        if (data.Length != WelcomeVariable.Size) throw new InvalidOperationException("变量长度错误。");
        if (!SetFirmwareEnvironmentVariableExW(name, VendorGuid, data, (uint)data.Length, WelcomeVariable.Attributes))
        {
            int error = Marshal.GetLastWin32Error();
            throw new Win32Exception(error, $"SetFirmwareEnvironmentVariableExW 写入失败，{new Win32Exception(error).Message}");
        }
    }

    private static WelcomeSnapshot ReadVariables(Action<string> log)
    {
        var result = new WelcomeSnapshot();
        var values = new System.Collections.Generic.Dictionary<string, (byte[] Data, uint Attributes)>();
        var errors = new System.Collections.Generic.Dictionary<string, int>();
        foreach (string name in WelcomeSnapshot.Variables)
        {
            var buffer = new byte[4096];
            uint length = GetFirmwareEnvironmentVariableExW(name, VendorGuid, buffer, (uint)buffer.Length, out uint attributes);
            if (length == 0)
            {
                int code = Marshal.GetLastWin32Error();
                errors[name] = code;
                result.Errors[name] = code switch
                {
                    203 => "未找到该变量",
                    1 => "当前系统不支持 UEFI 变量读取",
                    5 or 1314 => "请以管理员身份运行工具",
                    _ => new Win32Exception(code).Message
                } + $" (Win32 {code})";
                log($"{name} · {result.Errors[name]}");
                continue;
            }
            if (length > buffer.Length) throw new InvalidOperationException("固件返回长度异常。");
            log($"{name} · {length} B · 属性 0x{attributes:X2}");
            result.Add(name, buffer, (int)length);
            Array.Resize(ref buffer, (int)length);
            values.Add(name, (buffer, attributes));
            if (buffer.Length >= 0x1F)
                log($"{name} · 键盘 0x0F {BitConverter.ToString(buffer, 0x0F, 8)} · 0x17 {BitConverter.ToString(buffer, 0x17, 8)}");
        }
        foreach (string name in WelcomeSnapshot.Variables)
        {
            if (!values.TryGetValue(name, out var value)) continue;
            string other = name == WelcomeVariable.Name ? WelcomeVariable.UniWillName : WelcomeVariable.Name;
            result.CheckTarget(value.Data, value.Attributes, errors.TryGetValue(other, out int code) ? code : 0, name);
            if (result.Target != null) break;
        }
        log(result.Target == null ? "只读 · " + result.ReadOnlyReason
            : $"{result.Target.VariableName} · 键盘欢迎模式布局校验通过");
        return result;
    }

    private static WelcomeSnapshot WithPrivilege(Func<WelcomeSnapshot> operation)
    {
        if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out var token))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        using (token)
        {
            if (!LookupPrivilegeValue(null, "SeSystemEnvironmentPrivilege", out var id))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            var privilege = new TokenPrivileges { Count = 1, Id = id, Attributes = Enabled };
            int size = Marshal.SizeOf<TokenPrivileges>();
            bool enabled = AdjustTokenPrivileges(token, false, ref privilege, size, out var previous, out _);
            int error = Marshal.GetLastWin32Error();
            if (!enabled || error == NotAssigned) throw new Win32Exception(error);
            try
            {
                return operation();
            }
            finally
            {
                if (previous.Count > 0 && !AdjustTokenPrivileges(token, false, ref previous, size, out _, out _))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "恢复权限失败，请关闭工具后重试。");
            }
        }
    }
}
