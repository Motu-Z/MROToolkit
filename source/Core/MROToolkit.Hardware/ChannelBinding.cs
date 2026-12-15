using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;

namespace MROToolkit.Hardware;

public sealed class ChannelBinding
{

	public const string NoneChannel = "none";

	private static readonly IReadOnlyDictionary<string, string> EmptyParameters =
		new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal));

	public ChannelBinding(string channel, IReadOnlyDictionary<string, string>? parameters = null, bool declaredAsString = false)
	{
		Channel = channel;
		Parameters = parameters ?? EmptyParameters;
		DeclaredAsString = declaredAsString;
	}

	public bool DeclaredAsString { get; }

	public string Channel { get; }

	public IReadOnlyDictionary<string, string> Parameters { get; }

	public bool IsNone => string.Equals(Channel, NoneChannel, StringComparison.OrdinalIgnoreCase);

	public static ChannelBinding Disabled { get; } = new ChannelBinding(NoneChannel);

	public string? Param(string key)
	{
		return Parameters.TryGetValue(key, out string value) ? value : null;
	}

	public int Address(string key, int fallback)
	{
		string text = Param(key);
		if (string.IsNullOrWhiteSpace(text))
		{
			return fallback;
		}
		text = text.Trim();
		int value;
		try
		{
			bool hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
			value = hex
				? Convert.ToInt32(text.Substring(2), 16)
				: Convert.ToInt32(text, CultureInfo.InvariantCulture);
		}
		catch (Exception)
		{
			Logger.WriteLine($"[model-manifest] 地址参数 {key}={text} 无法解析 ⇒ 用默认 0x{fallback:X3}");
			return fallback;
		}
		if (value < 0 || value > 0xFFF)
		{
			Logger.WriteLine($"[model-manifest] 地址参数 {key}={text} 超出范围 ⇒ 用默认 0x{fallback:X3}");
			return fallback;
		}
		return value;
	}

	public override string ToString()
	{
		if (IsNone)
		{
			return NoneChannel;
		}
		return Parameters.Count == 0 ? Channel : Channel + "{" + string.Join(",", Parameters.Keys) + "}";
	}
}
