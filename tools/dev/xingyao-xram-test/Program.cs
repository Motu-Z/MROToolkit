using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

internal static class Program
{
    private const string Board = "XINGYAO Series-P916F-PTL";
    private const int StateAddress = 0x0D01;
    private const int T1Address = 0x0D13;
    private const int T2Address = 0x0D14;
    private const int TrialT2 = 80;
    private const BindingFlags EcMethods = BindingFlags.Static | BindingFlags.NonPublic;
    private static readonly UTF8Encoding LogEncoding = new(encoderShouldEmitUTF8Identifier: true);
    private static string? _logPath;
    private delegate bool ReadByte(int address, out int value);
    private delegate bool WriteByte(int address, int value);
    private readonly record struct Snapshot(bool EnabledBit, int T1, int T2)
    {
        public bool IsValid => (T1 == 0 && T2 == 0) || (0 <= T1 && T1 < T2 && T2 <= 100);
        public override string ToString() => $"状态位={(EnabledBit ? 1 : 0)} · T1={T1}% · T2={T2}%";
    }

    private static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            _logPath = Path.Combine(AppContext.BaseDirectory, $"XingyaoXram-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}.log");
            Report($"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz} · 星耀 XRAM T2 试写");
            if (_logPath != null)
                Console.WriteLine($"日志保存到 {_logPath}");
            int result = Run();
            Report($"退出码 {result}");
            return result;
        }
        catch (Exception ex)
        {
            return Fail($"试写工具异常。{ex.Message}");
        }
        finally
        {
            if (args is ["--wait"] && !Console.IsInputRedirected)
            {
                Console.WriteLine("按回车关闭。");
                Console.ReadLine();
            }
        }
    }

    private static int Run()
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return Fail("请在 x64 Windows 上通过启动脚本运行。");
        string? board = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "BaseBoardProduct", null) as string;
        Report($"主板 {board ?? "未知"}");
        if (!string.Equals(board, Board, StringComparison.OrdinalIgnoreCase))
            return Fail($"此试写仅供 {Board}。当前板号为 {board ?? "未知"}。");
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            return Fail("请以管理员身份运行。");
        Process[] instances = Process.GetProcessesByName("L-Mechrevo");
        foreach (Process instance in instances)
            instance.Dispose();
        if (instances.Length != 0)
            return Fail("请先退出 LM 和之前打开的探针，再运行试写。");

        string probeDir = AppContext.BaseDirectory;
        Type ec = Assembly.LoadFrom(Path.Combine(probeDir, "MROToolkit.Core.dll"))
            .GetType("MROToolkit.Hardware.EcPortIo", throwOnError: true)!;
        ReadByte read = ec.GetMethod("TryReadByte", EcMethods)!.CreateDelegate<ReadByte>();
        WriteByte write = ec.GetMethod("TryWriteByte", EcMethods)!.CreateDelegate<WriteByte>();
        using var mutex = new Mutex(false, @"Global\Access_EC");
        bool held = false;
        try
        {
            held = mutex.WaitOne(300);
            if (!held)
                return Fail("EC 通道忙，本次未写入。");
            return TryWriteAndRestore(read, write);
        }
        catch (AbandonedMutexException)
        {
            held = true;
            return Fail("上一次 EC 操作异常退出，本次未写入。");
        }
        finally
        {
            if (held)
                mutex.ReleaseMutex();
        }
    }

    private static int TryWriteAndRestore(ReadByte read, WriteByte write)
    {
        if (!TryReadSnapshot(read, out Snapshot before))
            return Fail("读取原始值失败，本次未写入。");
        Report($"写入前  {before}");
        if (!before.IsValid)
            return Fail("原始阈值组合异常，本次未写入。");
        if (before.T2 == TrialT2)
        {
            Report($"T2 已为 {TrialT2}%，本次没有试写。");
            return 2;
        }
        if (before.T1 >= TrialT2)
        {
            Report($"T1 已达到或高于 {TrialT2}%，为保持 T1 < T2，本次没有试写。");
            return 2;
        }
        Thread.Sleep(50);
        if (!TryReadSnapshot(read, out Snapshot stable) || stable != before)
            return Fail("原始值不稳定，本次未写入。");

        Report($"尝试经 ACPI-EC 命令 0x93 写入 XRAM[0x{T2Address:X4}] · T2={TrialT2}%。");
        if (!write(T2Address, TrialT2))
            return Fail("写入接口返回失败，T2 状态未知。已停止。");
        Report("写入接口返回成功，开始回读。");
        Thread.Sleep(50);
        if (!TryReadSnapshot(read, out Snapshot after))
            return Fail("试写后回读失败，T2 可能已改变。已停止。");
        Report($"试写后  {after}");
        if (after != (before with { T2 = TrialT2 }))
            return Fail("回读与预期不符，已停止。");

        Report($"恢复原 T2＝{before.T2}%。");
        if (!write(T2Address, before.T2))
            return Fail($"恢复事务失败，T2 可能仍为 {TrialT2}%。请保存本窗口输出。");
        Thread.Sleep(50);
        if (!TryReadSnapshot(read, out Snapshot restored))
            return Fail("恢复后回读失败，无法确认原值是否已恢复。");
        Report($"恢复后  {restored}");
        if (restored != before)
            return Fail("恢复后读数与原值不符。");
        Report("T2 试写和恢复均已回读确认。");
        return 0;
    }

    private static bool TryReadSnapshot(ReadByte read, out Snapshot snapshot)
    {
        snapshot = default;
        if (!read(StateAddress, out int state) || !read(T1Address, out int t1) || !read(T2Address, out int t2) ||
            state is < 0 or > 255 || t1 is < 0 or > 100 || t2 is < 0 or > 100)
            return false;
        snapshot = new Snapshot((state & 0x10) != 0, t1, t2);
        return true;
    }

    private static void Report(string message)
    {
        Console.WriteLine(message);
        if (_logPath == null)
            return;
        try
        {
            File.AppendAllText(_logPath, message + Environment.NewLine, LogEncoding);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logPath = null;
            Console.WriteLine($"日志保存失败，请保留窗口输出。{ex.Message}");
        }
    }

    private static int Fail(string message)
    {
        Report(message);
        return 1;
    }
}
