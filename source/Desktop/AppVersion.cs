using System;
using System.Diagnostics;
using System.Reflection;

namespace MROToolkit.Desktop;

public static class AppVersion
{

	public static string Display { get; } = Resolve();

	private static string Resolve()
	{
		try
		{
			Assembly assembly = typeof(AppVersion).Assembly;
			string? informational = assembly
				.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
				.InformationalVersion;
			if (!string.IsNullOrWhiteSpace(informational))
			{
				// 去掉可能附带的 +<commit> 后缀
				int plus = informational.IndexOf('+');
				return (plus > 0 ? informational.Substring(0, plus) : informational).Trim();
			}
			string? product = FileVersionInfo.GetVersionInfo(assembly.Location).ProductVersion;
			if (!string.IsNullOrWhiteSpace(product))
			{
				return product.Trim();
			}
			return assembly.GetName().Version?.ToString() ?? string.Empty;
		}
		catch
		{
			return string.Empty;
		}
	}
}
