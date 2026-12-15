using System;
using System.Collections.Generic;
using MROToolkit.Hardware;

namespace MROToolkit.Desktop.Services;

/// <summary>自定义效果的一层（界面侧 DTO）：颜色用 #RRGGBB，枚举用名字，避免界面直接引用硬件层类型。</summary>
public sealed class UserLayerView
{
    public int SourceMode { get; set; } = 9;
    public string Style { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public int Opacity { get; set; } = 100;
    public string MixMode { get; set; } = "Normal";
    public string ColorMode { get; set; } = "Single";
    public List<string> Colors { get; set; } = new();
    public int Speed { get; set; } = 5;
    public int Direction { get; set; }
    public int Angle { get; set; } = 30;
    public Dictionary<string, int> Params { get; set; } = new();

    public UserLayerView Clone() => new()
    {
        SourceMode = SourceMode,
        Style = Style,
        Enabled = Enabled,
        Opacity = Opacity,
        MixMode = MixMode,
        ColorMode = ColorMode,
        Colors = new List<string>(Colors),
        Speed = Speed,
        Direction = Direction,
        Angle = Angle,
        Params = new Dictionary<string, int>(Params, StringComparer.Ordinal)
    };
}

/// <summary>自定义效果（界面侧 DTO）：1–3 层合成。</summary>
public sealed class UserEffectView
{
    public const int MaxLayers = 3;

    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "";
    public int Fps { get; set; } = 15;
    public List<UserLayerView> Layers { get; set; } = new();

    public UserEffectView Clone() => new()
    {
        Id = Id,
        Name = Name,
        Fps = Fps,
        Layers = Layers.ConvertAll(layer => layer.Clone())
    };

    /// <summary>默认两层：层 1 静态底色，层 2 波浪。</summary>
    public static UserEffectView CreateDefault(string name)
    {
        const string color = "#0078FF";
        return new UserEffectView
        {
            Id = Guid.NewGuid().ToString(),
            Name = name,
            Fps = 15,
            Layers = new List<UserLayerView>
            {
                new()
                {
                    SourceMode = 9,
                    Style = "solid",
                    ColorMode = "Single",
                    Colors = new List<string> { color }
                },
                new()
                {
                    SourceMode = 18,
                    Style = "single",
                    ColorMode = "Single",
                    Colors = new List<string> { color },
                    Speed = 5
                }
            }
        };
    }
}

internal static class UserEffectViewMapper
{
    internal static UserEffectView ToView(UserEffect effect)
    {
        var view = new UserEffectView
        {
            Id = effect.Id.ToString(),
            Name = effect.Name ?? "",
            Fps = effect.Fps
        };
        foreach (UserLayer layer in effect.Layers)
        {
            var layerView = new UserLayerView
            {
                SourceMode = layer.SourceMode,
                Style = layer.Style ?? "",
                Enabled = layer.Enabled,
                Opacity = layer.Opacity,
                MixMode = layer.MixMode.ToString(),
                ColorMode = layer.ColorMode.ToString(),
                Speed = layer.Speed,
                Direction = layer.Direction,
                Angle = layer.Angle
            };
            if (layer.Colors != null)
            {
                foreach (string stored in layer.Colors)
                {
                    if (UserColor.TryParse(stored, out System.Drawing.Color parsed))
                    {
                        layerView.Colors.Add($"#{parsed.R:X2}{parsed.G:X2}{parsed.B:X2}");
                    }
                }
            }
            if (layer.Params != null)
            {
                foreach (KeyValuePair<string, int> pair in layer.Params)
                {
                    layerView.Params[pair.Key] = pair.Value;
                }
            }
            view.Layers.Add(layerView);
        }
        return view;
    }

    internal static UserEffect ToModel(UserEffectView view)
    {
        var model = new UserEffect
        {
            Id = Guid.TryParse(view.Id, out Guid id) ? id : Guid.NewGuid(),
            Name = view.Name ?? "",
            Version = 1,
            Fps = view.Fps
        };
        foreach (UserLayerView layerView in view.Layers)
        {
            var layer = new UserLayer
            {
                SourceMode = layerView.SourceMode,
                Style = layerView.Style ?? "",
                Enabled = layerView.Enabled,
                Opacity = layerView.Opacity,
                MixMode = Enum.TryParse(layerView.MixMode, ignoreCase: true, out UserMixMode mix) ? mix : UserMixMode.Normal,
                ColorMode = Enum.TryParse(layerView.ColorMode, ignoreCase: true, out UserColorMode colorMode) ? colorMode : UserColorMode.Single,
                Speed = layerView.Speed,
                Direction = layerView.Direction,
                Angle = layerView.Angle
            };
            var colors = new List<string>();
            foreach (string hex in layerView.Colors)
            {
                if (UserColor.TryParse(hex, out System.Drawing.Color parsed))
                {
                    colors.Add(UserColor.Format(parsed));
                }
            }
            layer.Colors = colors.ToArray();
            foreach (KeyValuePair<string, int> pair in layerView.Params)
            {
                layer.Params[pair.Key] = pair.Value;
            }
            model.Layers.Add(layer);
        }
        return model;
    }
}
