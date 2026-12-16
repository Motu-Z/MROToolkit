using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MROToolkit.Contracts;
using MROToolkit.Helpers;

namespace MROToolkit.Hardware;

/// <summary>自定义层混合模式（方案 4.4）：a=上层，b=下层累积，α=opacity/100。</summary>
internal enum UserMixMode
{
	Normal,
	Add,
	Screen,
	Multiply
}

/// <summary>自定义层配色方式。</summary>
internal enum UserColorMode
{
	None,
	Single,
	Palette7,
	Random
}

/// <summary>用户自定义效果的一层：引用一个本地渲染器并叠加运动/颜色/混合参数。</summary>
internal sealed class UserLayer
{
	internal const int MinOpacity = 0;
	internal const int MaxOpacity = 100;
	internal const int MinSpeed = 1;
	internal const int MaxSpeed = 10;
	internal const int MaxColors = 7;
	internal const int MaxAngle = 360;
	internal const int MaxDirection = 4;

	public int SourceMode { get; set; } = KeyboardRgb.ModeStatic;
	public string Style { get; set; } = "";
	public bool Enabled { get; set; } = true;
	public int Opacity { get; set; } = 100;
	public UserMixMode MixMode { get; set; } = UserMixMode.Normal;
	public UserColorMode ColorMode { get; set; } = UserColorMode.Single;
	public string[] Colors { get; set; } = Array.Empty<string>();
	public int Speed { get; set; } = 5;
	public int Direction { get; set; }
	public int Angle { get; set; } = 30;
	public Dictionary<string, int> Params { get; set; } = new();
}

/// <summary>用户自定义效果：1–3 层合成，独立保存在 custom-effects.json。</summary>
internal sealed class UserEffect
{
	internal const int MinLayers = 1;
	internal const int MaxLayers = 3;

	public Guid Id { get; set; }
	public string Name { get; set; } = "";
	public int Version { get; set; } = 1;
	public int Fps { get; set; } = 15;
	public List<UserLayer> Layers { get; set; } = new();

	/// <summary>默认两层：层 1 静态底色，层 2 波浪。</summary>
	internal static UserEffect CreateDefault(string name)
	{
		string color = UserColor.Format(UserColor.Default);
		return new UserEffect
		{
			Id = Guid.NewGuid(),
			Name = name,
			Version = 1,
			Fps = 15,
			Layers = new List<UserLayer>
			{
				new UserLayer
				{
					SourceMode = KeyboardRgb.ModeStatic,
					Style = "solid",
					ColorMode = UserColorMode.Single,
					Colors = new[] { color }
				},
				new UserLayer
				{
					SourceMode = KeyboardRgb.ModeLocalWave,
					Style = "single",
					ColorMode = UserColorMode.Single,
					Colors = new[] { color }
				}
			}
		};
	}
}

/// <summary>颜色与 JSON/rgb.cfg 文本的互转：十进制 ARGB（与 rgb.cfg 一致）或 #RRGGBB / #AARRGGBB。</summary>
internal static class UserColor
{
	internal static readonly Color Default = Color.FromArgb(255, 0, 120, 255);

	internal static string Format(Color color) => color.ToArgb().ToString(CultureInfo.InvariantCulture);

	internal static bool TryParse(string? text, out Color color)
	{
		color = Color.Empty;
		if (string.IsNullOrWhiteSpace(text)) return false;
		string value = text.Trim();
		if (value[0] == '#')
		{
			string hex = value.Substring(1);
			if (hex.Length == 6) hex = "FF" + hex;
			if (hex.Length == 8
				&& uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint argb))
			{
				color = Color.FromArgb(unchecked((int)argb));
				return true;
			}
			return false;
		}
		if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int decimalArgb))
		{
			color = Color.FromArgb(decimalArgb);
			return true;
		}
		return false;
	}

	internal static Color[] ParseAll(string[]? values, int max)
	{
		if (values == null || values.Length == 0 || max <= 0) return Array.Empty<Color>();
		var colors = new List<Color>(Math.Min(values.Length, max));
		foreach (string value in values)
		{
			if (colors.Count >= max) break;
			if (TryParse(value, out Color color)) colors.Add(color);
		}
		return colors.ToArray();
	}
}

/// <summary>自定义效果校验/归一化：加载时只回落不改写文件，非法字段夹到合法域。</summary>
internal static class UserEffectRules
{
	internal static bool IsAllowedFps(int fps) => fps == 15 || fps == 30 || fps == 45 || fps == 60;

	internal static int NormalizeFps(int fps) => IsAllowedFps(fps) ? fps : 15;

	/// <summary>SourceMode 只许已注册的本地渲染器（禁固件码与历史别名 13）。</summary>
	internal static bool IsLocalSourceMode(int mode)
	{
		if (mode < 0 || mode >= KeyboardRgb.CustomModeBase || mode == 13) return false;
		EffectVariant? variant = EffectRegistry.Find(mode);
		return variant != null && variant.Backend == EffectBackend.Local;
	}

	internal static bool Normalize(UserEffect? effect)
	{
		if (effect == null || effect.Id == Guid.Empty) return false;
		effect.Name = (effect.Name ?? "").Trim();
		if (effect.Version < 1) effect.Version = 1;
		effect.Fps = NormalizeFps(effect.Fps);
		if (effect.Layers == null) return false;
		var layers = new List<UserLayer>(UserEffect.MaxLayers);
		foreach (UserLayer? layer in effect.Layers)
		{
			if (layer == null) continue;
			if (layers.Count >= UserEffect.MaxLayers) break;
			if (!IsLocalSourceMode(layer.SourceMode)) continue;
			NormalizeLayer(layer);
			layers.Add(layer);
		}
		effect.Layers = layers;
		return layers.Count >= UserEffect.MinLayers;
	}

	internal static void NormalizeLayer(UserLayer layer)
	{
		layer.Style = layer.Style ?? "";
		layer.Opacity = Math.Clamp(layer.Opacity, UserLayer.MinOpacity, UserLayer.MaxOpacity);
		layer.Speed = Math.Clamp(layer.Speed, UserLayer.MinSpeed, UserLayer.MaxSpeed);
		layer.Direction = Math.Clamp(layer.Direction, 0, UserLayer.MaxDirection);
		layer.Angle = Math.Clamp(layer.Angle, 0, UserLayer.MaxAngle);
		if (!Enum.IsDefined(typeof(UserMixMode), layer.MixMode)) layer.MixMode = UserMixMode.Normal;
		if (!Enum.IsDefined(typeof(UserColorMode), layer.ColorMode)) layer.ColorMode = UserColorMode.Single;
		LayerColorBinding binding = UserEffectLayerBinder.ColorBindingOf(layer.SourceMode);
		if (binding == LayerColorBinding.None)
		{
			layer.ColorMode = UserColorMode.None;
		}
		else if (binding != LayerColorBinding.Palette && layer.ColorMode == UserColorMode.Palette7)
		{
			layer.ColorMode = UserColorMode.Single;
		}

		var colors = new List<string>(UserLayer.MaxColors);
		if (layer.Colors != null)
		{
			foreach (string value in layer.Colors)
			{
				if (colors.Count >= UserLayer.MaxColors) break;
				if (UserColor.TryParse(value, out Color parsed)) colors.Add(UserColor.Format(parsed));
			}
		}
		layer.Colors = colors.ToArray();

		var clean = new Dictionary<string, int>(StringComparer.Ordinal);
		if (layer.Params != null)
		{
			foreach (KeyValuePair<string, int> pair in layer.Params)
			{
				if (!LightingParams.TryGet(pair.Key, out LightingParam? param) || param == null) continue;
				if (param.Kind == LightingParamKind.Color) continue;
				int value = pair.Value;
				value = param.Kind == LightingParamKind.Bool
					? (value != 0 ? 1 : 0)
					: Math.Clamp(value, param.Min, param.Max);
				clean[pair.Key] = value;
			}
		}
		layer.Params = clean;
	}
}

/// <summary>custom-effects.json v1 读写：原子写；版本不符/损坏整份回落空表，只报错不阻断。</summary>
internal static class UserEffectStore
{
	internal const int SchemaVersion = 1;
	internal const string FileName = "custom-effects.json";
	internal const string PathEnvVar = "LM_CUSTOM_EFFECTS_JSON";

	private static readonly JsonSerializerOptions ReadOptions = new()
	{
		PropertyNameCaseInsensitive = true,
		ReadCommentHandling = JsonCommentHandling.Skip,
		AllowTrailingCommas = true,
		Converters = { new JsonStringEnumConverter() }
	};

	private static readonly JsonSerializerOptions WriteOptions = new()
	{
		WriteIndented = true,
		Converters = { new JsonStringEnumConverter() }
	};

	internal sealed class UserEffectFile
	{
		public int SchemaVersion { get; set; } = UserEffectStore.SchemaVersion;
		public List<UserEffect> Effects { get; set; } = new();
	}

	internal sealed record LoadResult(List<UserEffect> Effects, string Error, string Path);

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

	internal static LoadResult Load(string path)
	{
		try
		{
			if (string.IsNullOrEmpty(path) || !File.Exists(path))
			{
				return new LoadResult(new List<UserEffect>(), "", path ?? "");
			}
			return Parse(File.ReadAllText(path), path);
		}
		catch (Exception ex)
		{
			return new LoadResult(new List<UserEffect>(), ex.GetType().Name + " " + ex.Message, path ?? "");
		}
	}

	/// <summary>JSON → 效果表（纯函数，可离线断言）。</summary>
	internal static LoadResult Parse(string json, string path)
	{
		try
		{
			UserEffectFile? file = JsonSerializer.Deserialize<UserEffectFile>(json, ReadOptions);
			if (file == null)
			{
				return new LoadResult(new List<UserEffect>(), "反序列化结果为空", path);
			}
			if (file.SchemaVersion != SchemaVersion)
			{
				return new LoadResult(new List<UserEffect>(),
					"schemaVersion=" + file.SchemaVersion + "（只支持 " + SchemaVersion + "）", path);
			}
			if (file.Effects == null)
			{
				return new LoadResult(new List<UserEffect>(), "effects 为空", path);
			}
			var effects = new List<UserEffect>();
			var ids = new HashSet<Guid>();
			int dropped = 0;
			foreach (UserEffect? effect in file.Effects)
			{
				if (effect == null || !UserEffectRules.Normalize(effect) || !ids.Add(effect.Id)
					|| effects.Count >= KeyboardRgb.CustomModeSlots)
				{
					dropped++;
					continue;
				}
				effects.Add(effect);
			}
			string error = dropped > 0 ? "丢弃 " + dropped + " 个无效自定义效果" : "";
			return new LoadResult(effects, error, path);
		}
		catch (Exception ex)
		{
			return new LoadResult(new List<UserEffect>(), ex.GetType().Name + " " + ex.Message, path);
		}
	}

	internal static bool Save(string path, IReadOnlyList<UserEffect> effects, out string error)
	{
		error = "";
		try
		{
			string? directory = Path.GetDirectoryName(path);
			if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
			var file = new UserEffectFile
			{
				SchemaVersion = SchemaVersion,
				Effects = effects.ToList()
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
