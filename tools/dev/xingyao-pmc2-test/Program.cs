using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using System.Security.Cryptography;
using Microsoft.Win32;
using PawnIO;

internal static class Program
{
    private const string SupportedBoard = "XINGYAO Series-P916F-PTL";
    private const string DiagnosticModuleSha256 = "D469C726E3A680871B30B09787DADD9A7B2A47D44E03F716EC7B176B1B3CA971";
    private const BindingFlags CoreMethodFlags = BindingFlags.Static | BindingFlags.NonPublic;

    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return Fail("请使用 x64 Windows 和 LM 所需的 .NET 10 桌面运行时。");
        try
        {
            return RunOnWindows(args);
        }
        catch (TargetInvocationException ex)
        {
            return Fail((ex.InnerException ?? ex).Message);
        }
        catch (Exception ex)
        {
            return Fail(ex.Message);
        }
    }

    [SupportedOSPlatform("windows")]
    private static int RunOnWindows(string[] args)
    {
        if (args.Length != 4 || args[1] is not ("Read" or "Write" or "RestoreDefault" or "Probe") ||
            !int.TryParse(args[2], out int t1) || !int.TryParse(args[3], out int t2))
            return Fail("试用工具参数不完整，请通过启动脚本运行。");
        if (args[1] == "Write" && (t1 < 1 || t1 >= t2 || t2 > 100))
            return Fail("限充阈值必须满足 1 ≤ T1 < T2 ≤ 100。");

        string? board = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "BaseBoardProduct", null) as string;
        bool supportedBoard = string.Equals(board, SupportedBoard, StringComparison.OrdinalIgnoreCase);
        if (!supportedBoard && args[1] != "Probe")
            return Fail($"板号为 {board ?? "未读取到"}。此工具仅供 {SupportedBoard} 复测。");
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            return Fail("请通过启动脚本以管理员身份运行。");
        Process[] lm = Process.GetProcessesByName("L-Mechrevo");
        foreach (Process running in lm)
            running.Dispose();
        if (lm.Length > 0 && args[1] != "Probe")
            return Fail("请先从托盘退出 LM，再进行测试。");

        string installDir = Path.GetFullPath(args[0]);
        string corePath = Path.Combine(installDir, "MROToolkit.Core.dll");
        string modulePath = Path.Combine(installDir, "PawnIO", "LMechrevo.XingyaoPmc2.bin");
        if (args[1] == "Probe")
            return ProbePawnIo(modulePath, supportedBoard && lm.Length == 0);
        if (!File.Exists(corePath) || !File.Exists(modulePath))
            return Fail("找不到 LM Core 或星耀 PMC2 模块，请核对安装目录与更新文件。");

        AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", Path.TrimEndingDirectorySeparator(installDir) + Path.DirectorySeparatorChar);
        Type pmc2 = Assembly.LoadFrom(corePath).GetType("MROToolkit.Hardware.XingyaoPmc2", throwOnError: true)!;
        return TestCharge(pmc2, args[1], t1, t2);
    }

    [SupportedOSPlatform("windows")]
    private static int ProbePawnIo(string modulePath, bool canLoadModule)
    {
        using var pawn = new PawnIOWrapper();
        PawnIOWrapper.ConnectResult connection = pawn.Connect();
        string connectionDetail = connection == PawnIOWrapper.ConnectResult.OK
            ? "成功" : $"{connection} · Win32={pawn.LastError}";
        Console.WriteLine($"PawnIO 设备连接  {connectionDetail}");
        if (connection == PawnIOWrapper.ConnectResult.OK)
        {
            string versionDetail = pawn.TryGetDriverVersion(out Version? version)
                ? version!.ToString() : $"查询失败 · Win32={pawn.LastError}";
            Console.WriteLine($"运行中的 PawnIO 版本  {versionDetail}");
        }
        ShowDriverImage();
        if (connection != PawnIOWrapper.ConnectResult.OK)
            return 1;
        if (!canLoadModule)
        {
            Console.WriteLine("加载检查仅在星耀 14 P916F-PTL 且 LM 已退出时运行。");
            return 0;
        }
        if (!File.Exists(modulePath))
            return Fail("找不到 PMC2 模块，请检查安装目录下的 PawnIO 文件夹。");
        using FileStream module = File.OpenRead(modulePath);
        string hash = Convert.ToHexString(SHA256.HashData(module));
        Console.WriteLine($"PMC2 模块  {module.Length} 字节 · SHA-256 {hash}");
        if (!string.Equals(hash, DiagnosticModuleSha256, StringComparison.Ordinal))
            return Fail("PMC2 模块与当前测试版不一致，已跳过加载检查。");
        byte[] data = new byte[checked((int)module.Length)];
        module.Position = 0;
        module.ReadExactly(data);
        if (!pawn.LoadModule(data))
            return Fail($"PMC2 模块加载失败 · Win32={pawn.LastError} (0x{pawn.LastError:X})");
        Console.WriteLine("PMC2 模块加载成功，诊断完成。");
        return 0;
    }

    [SupportedOSPlatform("windows")]
    private static void ShowDriverImage()
    {
        const string imagePathKey = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\PawnIO";
        try
        {
            string? configured = Registry.GetValue(imagePathKey, "ImagePath", null) as string;
            if (string.IsNullOrWhiteSpace(configured))
            {
                Console.WriteLine("PawnIO 服务未提供驱动映像路径。");
                return;
            }
            string image = ResolveDriverImage(configured, Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            Console.WriteLine($"服务配置的驱动映像  {image}");
            if (!File.Exists(image))
            {
                Console.WriteLine("驱动映像文件找不到或无法读取。");
                return;
            }
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(image);
            Console.WriteLine($"驱动文件版本  {info.FileVersion ?? "未知"} · 文件描述 {info.FileDescription ?? "未知"}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Console.WriteLine($"驱动映像信息读取失败 · {ex.Message}");
        }
    }

    private static string ResolveDriverImage(string configured, string windowsDir)
    {
        const string systemRoot = @"\SystemRoot\";
        string path = Environment.ExpandEnvironmentVariables(configured.Trim().Trim('"'));
        if (path.StartsWith(@"\??\", StringComparison.Ordinal))
            path = path[4..];
        if (path.StartsWith(systemRoot, StringComparison.OrdinalIgnoreCase))
            return Path.Combine(windowsDir, path[systemRoot.Length..]);
        return path.StartsWith(@"System32\", StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(windowsDir, path) : path;
    }

    private static int TestCharge(Type pmc2, string action, int t1, int t2)
    {
        MethodInfo read = pmc2.GetMethod("TryReadChargeLimit", CoreMethodFlags)
            ?? throw new MissingMethodException("当前 LM Core 不包含 PMC2 限充读取接口。");
        object?[] before = [false, 0, 0, null];
        if (read.Invoke(null, before) is not true)
            return Fail($"PMC2 预读失败，未执行写入。{before[3]}");
        Console.WriteLine($"原始读数  enabled={before[0]}  T1={before[1]}%  T2={before[2]}%");

        string? methodName = action switch
        {
            "Write" => "TryApplyChargeLimit",
            "RestoreDefault" => "TryRestoreChargeLimit",
            _ => null
        };
        if (methodName is null)
            return 0;

        MethodInfo write = pmc2.GetMethod(methodName, CoreMethodFlags)
            ?? throw new MissingMethodException("当前 LM Core 不包含所选的 PMC2 限充接口。");
        object?[] parameters = action == "Write" ? [true, t1, t2, null] : [null];
        string operation = action == "Write" ? "设置限充" : "恢复默认";
        if (write.Invoke(null, parameters) is not true)
            return Fail($"{operation}或回读失败。设置可能已部分改变。{parameters[^1]}");
        Console.WriteLine($"{operation}并回读成功。{parameters[^1]}");
        return 0;
    }

    private static int Fail(string message)
    {
        Console.WriteLine(message);
        return 1;
    }
}
