using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

internal static class Program
{
    private const string ModuleName = "LMechrevo.XingyaoPmc2.bin";
    private const string OriginalModuleSha256 = "D469C726E3A680871B30B09787DADD9A7B2A47D44E03F716EC7B176B1B3CA971";
    private const string P916fModuleSha256 = "FFF844AB8D8C747F37251DEF2A7DFC4F221664A1B90991434C9F675619BFE9AB";
    private const string RegistryProbeName = "Pmc2RegistryDiag.bin";
    private const string RegistryProbeSha256 = "D308A665561797B2A520E191AB4D77A4718901F8F4D1A912D62A0B4736814B7A";
    private const string BiosKey = @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS";
    private const string ServiceKey = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\PawnIO";
    private const uint VersionIoctl = 0xA1B22184;
    private const uint LoadIoctl = 0xA1B22084;

    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            Console.Error.WriteLine("请使用 x64 Windows 和 .NET 10 x64。");
            return 2;
        }

        bool staticOnly = args.Length > 0 && args[0] == "--check";
        if (args.Length > (staticOnly ? 2 : 1))
        {
            Console.Error.WriteLine("用法：dotnet XingyaoPmc2LoadDiag.dll [--check] [LM 安装目录]");
            return 2;
        }

        string report = Path.Combine(AppContext.BaseDirectory,
            $"PMC2-Load-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}.log");
        try
        {
            using StreamWriter log = new(report, append: false, new UTF8Encoding(false)) { AutoFlush = true };
            void Report(string text)
            {
                log.WriteLine(text);
                Console.WriteLine(text);
            }

            Report($"星耀 14 PMC2 加载诊断 · 版本 2 · {DateTimeOffset.Now:O}");
            Report($"日志：{report}");
            string stage = "PATH";
            try
            {
                string defaultDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "L-Mechrevo");
                string installDir = Path.GetFullPath(args.ElementAtOrDefault(staticOnly ? 1 : 0) ?? defaultDir);
                return Run(installDir, staticOnly, Report, ref stage);
            }
            catch (Exception error)
            {
                Report($"RESULT stage={stage} exception={error.GetType().Name} hresult=0x{error.HResult:X8} message={error.Message}");
                return 1;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"无法保存日志：{error.Message}。请将诊断目录解压到可写位置后运行。");
            return 2;
        }
    }

    [SupportedOSPlatform("windows")]
    private static int Run(string installDir, bool staticOnly, Action<string> report, ref string stage)
    {
        report($"LM 目录：{installDir}");
        report($"模式：{(staticOnly ? "仅文件检查" : "仅加载诊断")}");
        stage = "BOARD";
        string? board = Registry.GetValue(BiosKey, "BaseBoardProduct", null) as string;
        bool boardMatches = MatchesBoard(board);
        report($"BOARD BaseBoardProduct={board ?? "<无>"} moduleMatch={boardMatches}");
        stage = "FILE";
        string[] candidates =
        [
            Path.Combine(installDir, "PawnIO", ModuleName),
            Path.Combine(installDir, ModuleName),
            Path.Combine(installDir, "Modules", ModuleName),
            Path.GetFullPath(Path.Combine(installDir, "..", "PawnIO", ModuleName))
        ];
        string? selected = candidates.FirstOrDefault(File.Exists);
        foreach (string path in candidates)
            report($"FILE candidate={path} exists={File.Exists(path)}");
        if (selected == null)
            return Result(report, "FILE_MISSING", "LM 的模块搜索路径中找不到 PMC2 文件。");

        report($"FILE selected={selected}");
        using FileStream stream = File.OpenRead(selected);
        long fileLength = stream.Length;
        if (fileLength is < 10 or > 1024 * 1024)
            return Result(report, "FILE_LENGTH", $"模块文件长度异常 ({fileLength} 字节)。");
        byte[] data = new byte[checked((int)fileLength)];
        stream.ReadExactly(data);
        string sha256 = Convert.ToHexString(SHA256.HashData(data));
        string build = sha256 switch
        {
            OriginalModuleSha256 => "original",
            P916fModuleSha256 => "p916f",
            _ => "unknown"
        };
        bool expected = build != "unknown";
        report($"FILE bytes={data.Length} sha256={sha256} build={build} matches={expected}");
        stage = "ENVELOPE";
        uint prefixLength = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (prefixLength > data.Length - 10)
            return Result(report, "ENVELOPE", $"封装长度越界 (prefixBytes={prefixLength})。");

        ReadOnlySpan<byte> payload = data.AsSpan(4 + (int)prefixLength);
        int declared = BinaryPrimitives.ReadInt32LittleEndian(payload);
        ushort magic = BinaryPrimitives.ReadUInt16LittleEndian(payload[4..]);
        report($"ENVELOPE prefixBytes={prefixLength} payloadBytes={payload.Length} amxDeclaredBytes={declared} magic=0x{magic:X4}");
        if (magic != 0xF1E1 || declared != payload.Length)
            return Result(report, "AMX_HEADER", "AMX64 标识或文件长度不匹配。");
        if (!expected)
            return Result(report, "FILE_IDENTITY", "模块与本次调查对应的构建不同。已记录文件信息。");
        if (staticOnly)
        {
            stage = "REGISTRY_PROBE_FILE";
            return ReadRegistryProbe(report) != null
                ? Result(report, "FILE_OK", "PMC2 和注册表对照模块文件检查通过。", exitCode: 0)
                : Result(report, stage, "注册表对照模块缺失或与此诊断版本不匹配。");
        }

        stage = "PREREQUISITES";
        if (!boardMatches)
            return Result(report, "BOARD_UNSUPPORTED", "此板号不在模块支持范围内。");
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            return Result(report, "ADMIN_REQUIRED", "请以管理员身份运行诊断。");
        if (IsProcessRunning("L-Mechrevo") || IsProcessRunning("LM"))
            return Result(report, "LM_RUNNING", "请先从托盘退出 LM，再运行诊断。");

        ReportDriverImage(report);
        stage = "DEVICE_OPEN";
        using SafeFileHandle device = CreateFileW(@"\\?\GLOBALROOT\Device\PawnIO", 0xC0000000, 3, 0, 3, 0, 0);
        int openError = Marshal.GetLastPInvokeError();
        if (device.IsInvalid)
            return Result(report, "DEVICE_OPEN", $"win32={openError} message={new Win32Exception(openError).Message}");
        report("DEVICE_OPEN success");

        stage = "DRIVER_VERSION";
        byte[] version = new byte[sizeof(uint)];
        IoResult versionResult = Control(device, VersionIoctl, null, version);
        report(versionResult.Describe(stage));
        if (versionResult.Succeeded && versionResult.Information == (nuint)version.Length)
            report($"DRIVER_VERSION running={version[2]}.{version[1]}.{version[0]}");
        else
            return Result(report, "DRIVER_VERSION", "无法确认驱动版本请求。请查看上一行的 NTSTATUS 和返回长度。");

        stage = "MODULE_LOAD";
        report($"MODULE_LOAD begin ioctl=0x{LoadIoctl:X8} inputBytes={data.Length} outputBytes=0");
        IoResult load = Control(device, LoadIoctl, data, null);
        report(load.Describe(stage));
        if (load.Succeeded)
            return Result(report, "MODULE_LOADED", "驱动接受了模块，初始化已返回成功。", exitCode: 0);

        if (load.Status is 0xC000000D or 0xC00000BB)
        {
            device.Dispose();
            return RunRegistryProbe(report, ref stage);
        }

        string detail = load.Status switch
        {
            0xC0000001 => "驱动返回 UNSUCCESSFUL。需结合内核加载日志区分 AMX 加载与初始化。",
            _ => "驱动拒绝加载。请保留原始 NTSTATUS。"
        };
        return Result(report, "MODULE_LOAD", detail);
    }

    private static byte[]? ReadRegistryProbe(Action<string> report)
    {
        string path = Path.Combine(AppContext.BaseDirectory, RegistryProbeName);
        report($"REGISTRY_PROBE_FILE path={path}");
        if (!File.Exists(path))
            return null;

        using FileStream stream = File.OpenRead(path);
        if (stream.Length is < 10 or > 1024 * 1024)
        {
            report($"REGISTRY_PROBE_FILE invalidLength={stream.Length}");
            return null;
        }

        byte[] bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        string hash = Convert.ToHexString(SHA256.HashData(bytes));
        bool matches = hash == RegistryProbeSha256;
        report($"REGISTRY_PROBE_FILE bytes={bytes.Length} sha256={hash} matches={matches}");
        return matches ? bytes : null;
    }

    [SupportedOSPlatform("windows")]
    private static int RunRegistryProbe(Action<string> report, ref string stage)
    {
        stage = "REGISTRY_PROBE_FILE";
        byte[]? data = ReadRegistryProbe(report);
        if (data == null)
            return Result(report, stage, "注册表对照模块缺失或与此诊断版本不匹配。");

        stage = "REGISTRY_PROBE_OPEN";
        using SafeFileHandle device = CreateFileW(@"\\?\GLOBALROOT\Device\PawnIO", 0xC0000000, 3, 0, 3, 0, 0);
        int openError = Marshal.GetLastPInvokeError();
        if (device.IsInvalid)
            return Result(report, stage, $"win32={openError} message={new Win32Exception(openError).Message}");

        stage = "REGISTRY_PROBE_LOAD";
        report($"REGISTRY_PROBE_LOAD begin ioctl=0x{LoadIoctl:X8} inputBytes={data.Length} outputBytes=0");
        IoResult probe = Control(device, LoadIoctl, data, null);
        report(probe.Describe(stage));
        string detail = probe.Status switch
        {
            0x00000000 => "对照模块成功读取注册表且通过板号判断。请查看此前 PMC2 请求的返回值。",
            0xE0410001 => "模块初始化发现注册表路径为空。",
            0xE0410002 => "模块构造注册表请求时返回 INVALID_PARAMETER。",
            0xE0410003 => "PawnIO 调用 ZwOpenKey 时捕获 INVALID_PARAMETER 异常。",
            0xE0410004 => "ZwOpenKey 返回 INVALID_PARAMETER。",
            0xE0410005 => "PawnIO 调用 ZwQueryValueKey 时捕获 INVALID_PARAMETER 异常。",
            0xE0410006 => "ZwQueryValueKey 返回 INVALID_PARAMETER。",
            0xE0410007 => "注册表查询的其他初始化步骤返回 INVALID_PARAMETER。",
            0xC000000D => "对照请求也返回 INVALID_PARAMETER，未获得模块初始化标记。",
            0xC00000BB => "对照模块返回 NOT_SUPPORTED，请核对读出的板号。",
            _ => "请对照原模块和注册表对照模块的 NTSTATUS。"
        };
        return Result(report, stage, detail);
    }

    private static bool MatchesBoard(string? board) =>
        board?.Contains("P916F", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsProcessRunning(string name)
    {
        Process[] processes = Process.GetProcessesByName(name);
        foreach (Process process in processes)
            process.Dispose();
        return processes.Length > 0;
    }

    [SupportedOSPlatform("windows")]
    private static void ReportDriverImage(Action<string> report)
    {
        try
        {
            string? image = (Registry.GetValue(ServiceKey, "ImagePath", null) as string)?.Trim().Trim('"');
            report($"DRIVER_IMAGE configured={image ?? "<无>"}");
            if (string.IsNullOrWhiteSpace(image))
                return;
            if (image.StartsWith(@"\??\", StringComparison.Ordinal))
                image = image[4..];
            if (image.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
                image = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), image[12..]);
            else if (image.StartsWith(@"System32\", StringComparison.OrdinalIgnoreCase))
                image = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), image);
            image = Environment.ExpandEnvironmentVariables(image);
            using FileStream file = File.OpenRead(image);
            report($"DRIVER_IMAGE diskPath={image} sha256={Convert.ToHexString(SHA256.HashData(file))}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            report($"DRIVER_IMAGE unavailable={error.Message}");
        }
    }

    private static int Result(Action<string> report, string stage, string detail, int exitCode = 1)
    {
        report($"RESULT stage={stage} exit={exitCode} {detail}");
        return exitCode;
    }

    private readonly record struct IoResult(uint Status, uint SubmissionStatus, nuint Information, long ElapsedMs)
    {
        internal bool Succeeded => unchecked((int)Status) >= 0 && Status != 0x103;
        internal string Describe(string stage) =>
            $"{stage} ntstatus=0x{Status:X8} submission=0x{SubmissionStatus:X8} win32={RtlNtStatusToDosError(Status)} returnedBytes={Information} elapsedMs={ElapsedMs}";
    }

    private static unsafe IoResult Control(SafeFileHandle handle, uint code, byte[]? input, byte[]? output)
    {
        Stopwatch timer = Stopwatch.StartNew();
        IoStatusBlock io = default;
        fixed (byte* inPtr = input, outPtr = output)
        {
            uint submission = NtDeviceIoControlFile(handle, 0, 0, 0, &io, code,
                inPtr, (uint)(input?.Length ?? 0), outPtr, (uint)(output?.Length ?? 0));
            if (submission != 0x103) // STATUS_PENDING
                return new(submission, submission, io.Information, timer.ElapsedMilliseconds);

            // Keep the buffers pinned until completion if the driver returns STATUS_PENDING.
            uint wait = WaitForSingleObject(handle, uint.MaxValue);
            if (wait != 0)
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            return new(unchecked((uint)io.StatusOrPointer), submission, io.Information, timer.ElapsedMilliseconds);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        internal nuint StatusOrPointer;
        internal nuint Information;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security,
        uint creation, uint flags, nint template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeFileHandle handle, uint milliseconds);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern unsafe uint NtDeviceIoControlFile(SafeFileHandle handle, nint eventHandle,
        nint apc, nint context, IoStatusBlock* io, uint code, byte* input, uint inputLength,
        byte* output, uint outputLength);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern uint RtlNtStatusToDosError(uint status);
}
