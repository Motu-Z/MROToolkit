using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using MROToolkit.Helpers;

namespace MROToolkit.Hardware;

/// <summary>
/// custom-frame.json v1 读写：按按键名保存自定义逐键画面（#RRGGBB，未着色键不写）。
/// 原子写；损坏/版本不符整份回落空表，只报错不阻断。
/// </summary>
internal static class CustomFrameStore
{
	internal const int SchemaVersion = 1;
	internal const string FileName = "custom-frame.json";
	internal const string PathEnvVar = "LM_CUSTOM_FRAME_JSON";

	private static readonly JsonSerializerOptions ReadOptions = new()
	{
		PropertyNameCaseInsensitive = true,
		ReadCommentHandling = JsonCommentHandling.Skip,
		AllowTrailingCommas = true
	};

	private static readonly JsonSerializerOptions WriteOptions = new()
	{
		WriteIndented = true
	};

	internal sealed class CustomFrameFile
	{
		public int SchemaVersion { get; set; } = CustomFrameStore.SchemaVersion;
		public Dictionary<string, string>? Keys { get; set; }
	}

	/// <summary>Ok=结构有效（可当存档用）；Exists=文件存在；Error 非空时按严重程度看 Ok。</summary>
	internal sealed record LoadResult(Dictionary<string, Color> Keys, string Error, string Path, bool Exists, bool Ok);

	internal static string DefaultPath()
	{
		try
		{
			string? custom = Environment.GetEnvironmentVariable(PathEnvVar);
			if (!string.IsNullOrWhiteSpace(custom)) return custom;
		}
		catch
		{
		}
		return Path.Combine(SettingsBackup.RoamingDirectory, FileName);
	}

	internal static string Format(Color color) =>
		string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", color.R, color.G, color.B);

	internal static LoadResult Load(string path)
	{
		try
		{
			if (string.IsNullOrEmpty(path) || !File.Exists(path))
			{
				return new LoadResult(new Dictionary<string, Color>(), "", path ?? "", false, false);
			}
			return Parse(File.ReadAllText(path), path);
		}
		catch (Exception ex)
		{
			return new LoadResult(new Dictionary<string, Color>(), ex.GetType().Name + " " + ex.Message, path ?? "", true, false);
		}
	}

	/// <summary>JSON → 按键颜色表（纯函数，可离线断言）。</summary>
	internal static LoadResult Parse(string json, string path)
	{
		try
		{
			CustomFrameFile? file = JsonSerializer.Deserialize<CustomFrameFile>(json, ReadOptions);
			if (file == null)
			{
				return new LoadResult(new Dictionary<string, Color>(), "反序列化结果为空", path, true, false);
			}
			if (file.SchemaVersion != SchemaVersion)
			{
				return new LoadResult(new Dictionary<string, Color>(),
					"schemaVersion=" + file.SchemaVersion + "（只支持 " + SchemaVersion + "）", path, true, false);
			}
			if (file.Keys == null)
			{
				return new LoadResult(new Dictionary<string, Color>(), "keys 为空", path, true, false);
			}
			var keys = new Dictionary<string, Color>(StringComparer.Ordinal);
			int dropped = 0;
			foreach (KeyValuePair<string, string> pair in file.Keys)
			{
				if (string.IsNullOrWhiteSpace(pair.Key) || !UserColor.TryParse(pair.Value, out Color color))
				{
					dropped++;
					continue;
				}
				keys[pair.Key.Trim()] = Color.FromArgb(255, color.R, color.G, color.B);
			}
			string error = dropped > 0 ? "丢弃 " + dropped + " 个无效按键颜色" : "";
			return new LoadResult(keys, error, path, true, true);
		}
		catch (Exception ex)
		{
			return new LoadResult(new Dictionary<string, Color>(), ex.GetType().Name + " " + ex.Message, path, true, false);
		}
	}

	internal static bool Save(string path, IReadOnlyDictionary<string, Color> keys, out string error)
	{
		error = "";
		try
		{
			string? directory = Path.GetDirectoryName(path);
			if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
			var map = new SortedDictionary<string, string>(StringComparer.Ordinal);
			foreach (KeyValuePair<string, Color> pair in keys)
			{
				Color color = pair.Value;
				if (color.R == 0 && color.G == 0 && color.B == 0) continue;
				map[pair.Key] = Format(color);
			}
			var file = new CustomFrameFile
			{
				SchemaVersion = SchemaVersion,
				Keys = new Dictionary<string, string>(map, StringComparer.Ordinal)
			};
			string json = JsonSerializer.Serialize(file, WriteOptions);
			string temp = path + ".tmp";
			File.WriteAllText(temp, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
			File.Move(temp, path, overwrite: true);
			return true;
		}
		catch (Exception ex)
		{
			error = ex.GetType().Name + " " + ex.Message;
			return false;
		}
	}
}
