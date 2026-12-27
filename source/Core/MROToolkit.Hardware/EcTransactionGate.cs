using System;
using System.Threading;
using System.Threading.Tasks;

namespace MROToolkit.Hardware;

/// <summary>
/// 串行化跨多个 EC 寄存器的逻辑事务，避免风扇表、功耗墙、灯光、限充等在字节之间互相插入。
/// 单字节读写仍由各自通道的锁保护。
/// </summary>
internal static class EcTransactionGate
{
	private static readonly SemaphoreSlim Gate = new(1, 1);
	private static readonly SemaphoreSlim StartupReplayGate = new(1, 1);
	[ThreadStatic]
	private static int _depth;

	internal static void Enter()
	{
		if (_depth > 0)
		{
			_depth++;
			return;
		}
		Gate.Wait();
		_depth = 1;
	}

	internal static void Exit()
	{
		if (--_depth == 0)
		{
			Gate.Release();
		}
	}

	internal static async Task RunStartupReplayAsync(Func<Task> action)
	{
		await StartupReplayGate.WaitAsync().ConfigureAwait(false);
		try
		{
			await action().ConfigureAwait(false);
		}
		finally
		{
			StartupReplayGate.Release();
		}
	}
}
