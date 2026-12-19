using System;
using System.Globalization;
using System.Management;
using System.Threading;
using System.Threading.Tasks;
using MROToolkit.Mode;

namespace MROToolkit.Hardware;

/// <summary>
/// 无界 16 Pro 的性能档 WMI 通道（<c>root\WMI:SetOemPowerSwitch</c>）。
/// <para>接口只有写方法 <c>SetOemPowerSwitch(u8Input)</c>，没有档位回读方法；
/// 当前档位只能记住本会话最近一次成功下发的值。</para>
/// </summary>
internal sealed class Wujie16ProWmi : IDisposable
{
	private const string WmiNamespace = @"root\WMI";
	private const string PowerClass = "SetOemPowerSwitch";
	private const string SetMethod = "SetOemPowerSwitch";
	private const string InputName = "u8Input";

	internal const byte QuietValue = 1;
	internal const byte BalancedValue = 2;
	internal const byte PerformanceValue = 3;

	private readonly ManagementObject _power;
	private readonly bool _inputIsArray;
	private readonly object _gate = new object();
	private int _reportedOperatingMode = -1;
	private long _version;
	private bool _disposed;

	private Wujie16ProWmi(ManagementObject power, bool inputIsArray)
	{
		_power = power;
		_inputIsArray = inputIsArray;
	}

	internal bool CanSetMode => _power != null && !_disposed;

	internal static Wujie16ProWmi TryCreate(MachineIdentity identity)
	{
		if (identity?.Wujie16ProFamily != true)
		{
			return null;
		}
		try
		{
			ManagementScope scope = new ManagementScope(WmiNamespace);
			scope.Connect();
			using ManagementObjectSearcher searcher = new ManagementObjectSearcher(scope,
				new ObjectQuery("SELECT * FROM " + PowerClass + " WHERE Active = TRUE"),
				new EnumerationOptions { Timeout = TimeSpan.FromSeconds(2), ReturnImmediately = true });
			using ManagementObjectCollection results = searcher.Get();
			ManagementPath path = null;
			foreach (ManagementObject instance in results)
			{
				using (instance)
				{
					if (instance["Active"] is false)
					{
						continue;
					}
					if (path != null)
					{
						path = null;
						break;
					}
					path = new ManagementPath(instance.Path.Path);
				}
			}
			if (path == null)
			{
				Logger.WriteLineIfChanged("wujie16pro-wmi-none",
					"[wujie16pro] 未找到唯一的活动 SetOemPowerSwitch 实例");
				return null;
			}
			ManagementObject power = new ManagementObject(scope, path, null);
			bool? inputIsArray = DetectInputIsArray(power);
			if (inputIsArray is null)
			{
				power.Dispose();
				Logger.WriteLineIfChanged("wujie16pro-wmi-method",
					"[wujie16pro] SetOemPowerSwitch 方法或 u8Input 参数缺失");
				return null;
			}
			Logger.WriteLine("[wujie16pro] 性能档 WMI 通道已就绪（SetOemPowerSwitch · u8Input "
				+ (inputIsArray.Value ? "数组" : "标量") + "）");
			return new Wujie16ProWmi(power, inputIsArray.Value);
		}
		catch (Exception ex)
		{
			Logger.WriteLine("[wujie16pro] 性能档 WMI 探测失败：" + ex.Message);
			return null;
		}
	}

	/// <summary>读 u8Input 参数是否为数组；null = 方法/参数不存在（探测失败）。</summary>
	private static bool? DetectInputIsArray(ManagementObject instance)
	{
		try
		{
			using ManagementClass classObject = new ManagementClass(instance.ClassPath);
			classObject.Get();
			MethodData method = classObject.Methods[SetMethod];
			if (method == null)
			{
				return null;
			}
			ManagementBaseObject input = method.InParameters;
			PropertyData parameter = input?.Properties[InputName];
			if (parameter == null)
			{
				return null;
			}
			return parameter.IsArray;
		}
		catch
		{
			return null;
		}
	}

	internal static byte? EncodeOperatingMode(int operatingMode) => (ConsoleOperatingMode)operatingMode switch
	{
		ConsoleOperatingMode.Office => QuietValue,
		ConsoleOperatingMode.Gaming => BalancedValue,
		ConsoleOperatingMode.Turbo => PerformanceValue,
		_ => null
	};

	internal static int? DecodeOperatingMode(byte value) => value switch
	{
		QuietValue => (int)ConsoleOperatingMode.Office,
		BalancedValue => (int)ConsoleOperatingMode.Gaming,
		PerformanceValue => (int)ConsoleOperatingMode.Turbo,
		_ => null
	};

	internal LegacyMifsSnapshot? ReadMode()
	{
		lock (_gate)
		{
			if (_disposed)
			{
				return null;
			}
			return new LegacyMifsSnapshot(_reportedOperatingMode, Interlocked.Increment(ref _version));
		}
	}

	internal async Task<bool> SetModeAsync(int operatingMode, CancellationToken ct)
	{
		if (EncodeOperatingMode(operatingMode) is not byte value)
		{
			return false;
		}
		return await Task.Run(() =>
		{
			lock (_gate)
			{
				ct.ThrowIfCancellationRequested();
				if (_disposed || _power == null)
				{
					return false;
				}
				using ManagementBaseObject input = _power.GetMethodParameters(SetMethod);
				if (input?.Properties[InputName] == null)
				{
					return false;
				}
				if (_inputIsArray)
				{
					input[InputName] = new byte[] { value };
				}
				else
				{
					input[InputName] = value;
				}
				using ManagementBaseObject output = _power.InvokeMethod(SetMethod, input,
					new InvokeMethodOptions { Timeout = TimeSpan.FromSeconds(10) });
				bool accepted = IsAccepted(output);
				if (accepted)
				{
					_reportedOperatingMode = operatingMode;
					Logger.WriteLine("[wujie16pro] 性能档下发：operatingMode=" + operatingMode
						+ " u8Input=" + value + " ⇒ 已受理（接口无回读，按上次下发值记录）");
				}
				else
				{
					Logger.WriteLine("[wujie16pro] 性能档下发被拒绝：u8Input=" + value);
				}
				return accepted;
			}
		}, ct).ConfigureAwait(false);
	}

	private static bool IsAccepted(ManagementBaseObject output)
	{
		if (output == null)
		{
			return true;
		}
		object returnValue = null;
		try
		{
			returnValue = output["ReturnValue"];
		}
		catch
		{
		}
		if (returnValue == null)
		{
			return true;
		}
		try
		{
			return Convert.ToUInt32(returnValue, CultureInfo.InvariantCulture) == 0;
		}
		catch
		{
			return false;
		}
	}

	public void Dispose()
	{
		lock (_gate)
		{
			if (_disposed)
			{
				return;
			}
			_disposed = true;
			try
			{
				_power?.Dispose();
			}
			catch
			{
			}
		}
	}
}
