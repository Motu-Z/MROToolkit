using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using MROToolkit.Hardware;
using Xunit;

namespace MROToolkit.Tests;

public class UserEffectTests
{
    private sealed class TempDir : IDisposable
    {
        internal string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mrotoolkit-tests", Guid.NewGuid().ToString("N"));

        internal TempDir() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch
            {
            }
        }
    }

    [Fact]
    public void MixChannelMatchesSpecAndClampsOpacity()
    {
        // 0=Normal 1=Add 2=Screen 3=Multiply
        var cases = new (int Mode, byte Lower, byte Upper, int Opacity, byte Expected)[]
        {
            (0, 100, 200, 50, 150),
            (0, 100, 200, 100, 200),
            (0, 100, 200, 0, 100),
            (1, 200, 100, 100, 255),
            (1, 200, 100, 50, 250),
            (1, 10, 20, 100, 30),
            (2, 0, 255, 100, 255),
            (2, 255, 0, 100, 255),
            (2, 100, 200, 100, 222),
            (3, 255, 100, 100, 100),
            (3, 128, 255, 100, 128),
            (3, 128, 255, 50, 64),
            (3, 0, 255, 100, 0)
        };
        TestTable.Run("MixChannel", cases, c =>
            Assert.Equal(c.Expected, UserEffectCompositor.MixChannel(c.Lower, c.Upper, c.Opacity, (UserMixMode)c.Mode)));

        Assert.Equal(200, UserEffectCompositor.MixChannel(100, 200, 500, UserMixMode.Normal));
        Assert.Equal(100, UserEffectCompositor.MixChannel(100, 200, -20, UserMixMode.Normal));
    }

    [Fact]
    public void CompositorBlendsAndStacksLayersReusingBuffers()
    {
        byte[] lower = Enumerable.Repeat((byte)100, KeyboardRgb.BufSize).ToArray();
        byte[] upper = Enumerable.Repeat((byte)200, KeyboardRgb.BufSize).ToArray();
        byte[] blended = new byte[KeyboardRgb.BufSize];
        UserEffectCompositor.Blend(lower, upper, blended, 50, UserMixMode.Normal);
        Assert.All(blended, value => Assert.Equal(150, value));

        var compositor = new UserEffectCompositor();
        byte[] accumulatedRef = compositor.Accumulated;
        byte[] layerRef = compositor.LayerScratch;
        byte[] previousRef = compositor.Previous;
        byte[] bottom = new byte[KeyboardRgb.BufSize];
        byte[] top = new byte[KeyboardRgb.BufSize];
        for (int i = 0; i + 2 < KeyboardRgb.BufSize; i += 3)
        {
            bottom[i] = 255;
            top[i + 2] = 255;
        }

        compositor.Begin();
        compositor.ApplyLayer(bottom, 100, UserMixMode.Normal);
        Assert.True(compositor.Changed());
        compositor.ApplyLayer(top, 50, UserMixMode.Normal);
        byte[] output = compositor.Accumulated;
        Assert.Equal(128, output[0]);
        Assert.Equal(0, output[1]);
        Assert.Equal(128, output[2]);
        Assert.Equal(128, output[3]);
        Assert.Equal(0, output[4]);
        Assert.Equal(128, output[5]);
        Assert.True(compositor.Changed());
        compositor.Commit();
        Assert.False(compositor.Changed());

        Assert.Same(accumulatedRef, compositor.Accumulated);
        Assert.Same(layerRef, compositor.LayerScratch);
        Assert.Same(previousRef, compositor.Previous);
    }

    [Fact]
    public void CompositorDoesNotAllocatePerFrame()
    {
        var compositor = new UserEffectCompositor();
        byte[] upper = new byte[KeyboardRgb.BufSize];
        for (int i = 0; i < upper.Length; i++) upper[i] = (byte)(i * 7);
        for (int i = 0; i < 8; i++)
        {
            compositor.Begin();
            compositor.ApplyLayer(upper, 100, UserMixMode.Normal);
            _ = compositor.Changed();
            compositor.Commit();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int frame = 0; frame < 200; frame++)
        {
            compositor.Begin();
            compositor.ApplyLayer(upper, 60, UserMixMode.Add);
            compositor.ApplyLayer(upper, 40, UserMixMode.Screen);
            compositor.ApplyLayer(upper, 25, UserMixMode.Multiply);
            _ = compositor.Changed();
            compositor.Commit();
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void JsonRoundTripsAndNormalizesLayers()
    {
        using var temp = new TempDir();
        string path = Path.Combine(temp.Path, UserEffectStore.FileName);
        Guid id = Guid.NewGuid();
        var effect = new UserEffect
        {
            Id = id,
            Name = "  测试层  ",
            Version = 1,
            Fps = 45,
            Layers = new List<UserLayer>
            {
                new UserLayer
                {
                    SourceMode = 9, Style = "solid", Enabled = true, Opacity = 80,
                    MixMode = UserMixMode.Normal, ColorMode = UserColorMode.Palette7,
                    Colors = new[] { "#FF0000", UserColor.Format(Color.FromArgb(255, 1, 2, 3)), "bad" },
                    Speed = 5, Direction = 0, Angle = 30,
                    Params = new Dictionary<string, int> { ["staticZones"] = 2 }
                },
                new UserLayer
                {
                    SourceMode = 18, Style = "single", Enabled = false, Opacity = 55,
                    MixMode = UserMixMode.Screen, ColorMode = UserColorMode.Single,
                    Colors = new[] { "255" }, Speed = 7, Angle = 120,
                    Params = new Dictionary<string, int> { ["waveAngle"] = 200 }
                },
                new UserLayer
                {
                    SourceMode = 24, Style = "sync", Enabled = true, Opacity = 100,
                    MixMode = UserMixMode.Add, ColorMode = UserColorMode.Random,
                    Speed = 10, Params = new Dictionary<string, int> { ["effectSpeed"] = 15 }
                }
            }
        };

        Assert.True(UserEffectStore.Save(path, new[] { effect }, out string error));
        Assert.Equal("", error);
        Assert.False(File.Exists(path + ".tmp"));
        string json = File.ReadAllText(path);
        Assert.Contains("\"SchemaVersion\": 1", json);
        Assert.Contains("\"MixMode\": \"Screen\"", json);

        UserEffectStore.LoadResult result = UserEffectStore.Load(path);
        Assert.Equal("", result.Error);
        UserEffect loaded = Assert.Single(result.Effects);
        Assert.Equal(id, loaded.Id);
        Assert.Equal("测试层", loaded.Name);
        Assert.Equal(45, loaded.Fps);
        Assert.Equal(3, loaded.Layers.Count);

        UserLayer first = loaded.Layers[0];
        Assert.Equal(9, first.SourceMode);
        Assert.Equal(80, first.Opacity);
        Assert.Equal(UserColorMode.Palette7, first.ColorMode);
        Assert.Equal(2, first.Colors.Length);
        Assert.True(UserColor.TryParse(first.Colors[0], out Color red));
        Assert.Equal(Color.FromArgb(255, 255, 0, 0).ToArgb(), red.ToArgb());
        Assert.True(UserColor.TryParse(first.Colors[1], out Color custom));
        Assert.Equal(Color.FromArgb(255, 1, 2, 3).ToArgb(), custom.ToArgb());
        Assert.Equal(2, first.Params["staticZones"]);

        UserLayer second = loaded.Layers[1];
        Assert.False(second.Enabled);
        Assert.Equal(55, second.Opacity);
        Assert.Equal(UserMixMode.Screen, second.MixMode);
        Assert.Equal(120, second.Angle);
        Assert.Equal(200, second.Params["waveAngle"]);

        UserLayer third = loaded.Layers[2];
        Assert.Equal(UserMixMode.Add, third.MixMode);
        Assert.Equal(UserColorMode.Random, third.ColorMode);
        Assert.Equal(15, third.Params["effectSpeed"]);
    }

    [Fact]
    public void DefaultEffectAndCloneAreNormalizedAndDeepCopied()
    {
        UserEffect effect = UserEffect.CreateDefault("默认");
        Assert.Equal(15, effect.Fps);
        Assert.Equal(2, effect.Layers.Count);
        Assert.Equal(KeyboardRgb.ModeStatic, effect.Layers[0].SourceMode);
        Assert.Equal(KeyboardRgb.ModeLocalWave, effect.Layers[1].SourceMode);
        Assert.True(UserEffectRules.Normalize(effect));
        Assert.Equal(2, effect.Layers.Count);
        Assert.All(effect.Layers, layer => Assert.Single(layer.Colors));

        UserEffect source = UserEffect.CreateDefault("source");
        source.Layers[1].Colors = new[] { "#FF0000", "#00FF00" };
        source.Layers[1].Params["waveSpeed"] = 7;
        UserEffect copy = KeyboardRgb.CloneUserEffect(source);
        copy.Name = "copy";
        copy.Layers[0].Opacity = 10;
        copy.Layers[1].Colors[0] = "#0000FF";
        copy.Layers[1].Params["waveSpeed"] = 3;
        Assert.Equal("source", source.Name);
        Assert.Equal(100, source.Layers[0].Opacity);
        Assert.Equal("#FF0000", source.Layers[1].Colors[0]);
        Assert.Equal(7, source.Layers[1].Params["waveSpeed"]);
    }

    [Fact]
    public void CorruptOrVersionMismatchFallsBackToEmpty()
    {
        var cases = new (string Json, string ExpectedErrorPart)[]
        {
            ("{ not json", ""),
            ("null", ""),
            ("{\"SchemaVersion\": 2, \"Effects\": []}", "schemaVersion"),
            ("{\"SchemaVersion\": 1, \"Effects\": null}", "effects"),
            ("[]", "")
        };
        TestTable.Run("Parse", cases, c =>
        {
            UserEffectStore.LoadResult result = UserEffectStore.Parse(c.Json, "custom-effects.json");
            Assert.Empty(result.Effects);
            Assert.NotEqual("", result.Error);
            if (c.ExpectedErrorPart.Length > 0)
            {
                Assert.Contains(c.ExpectedErrorPart, result.Error);
            }
        });
    }

    [Fact]
    public void InvalidEffectsAndLayersAreDroppedOnLoad()
    {
        Guid firmwareOnly = Guid.NewGuid();
        Guid mixed = Guid.NewGuid();
        string json = $$"""
        {
          "SchemaVersion": 1,
          "Effects": [
            { "Id": "{{firmwareOnly}}", "Name": "fw", "Layers": [ { "SourceMode": 1003 } ] },
            {
              "Id": "{{mixed}}",
              "Name": "mixed",
              "Fps": 20,
              "Layers": [
                { "SourceMode": 1003 },
                { "SourceMode": 13 },
                { "SourceMode": 9, "Opacity": 500, "Speed": 99, "Angle": 999, "MixMode": 99, "ColorMode": 99,
                  "Colors": [ "#112233", "x" ], "Params": { "breathSpeed": 999, "unknown": 1, "breathColor": 5, "reactiveRandom": 5 } },
                { "SourceMode": 18 },
                { "SourceMode": 19 },
                { "SourceMode": 23 }
              ]
            },
            { "Id": "{{Guid.Empty}}", "Name": "no-id", "Layers": [ { "SourceMode": 9 } ] }
          ]
        }
        """;

        UserEffectStore.LoadResult result = UserEffectStore.Parse(json, "custom-effects.json");
        UserEffect effect = Assert.Single(result.Effects);
        Assert.Equal(mixed, effect.Id);
        Assert.Equal(15, effect.Fps);
        Assert.Equal(3, effect.Layers.Count);
        Assert.Equal(new[] { 9, 18, 19 }, effect.Layers.Select(layer => layer.SourceMode).ToArray());
        Assert.Contains("丢弃 2", result.Error);

        UserLayer layer = effect.Layers[0];
        Assert.Equal(100, layer.Opacity);
        Assert.Equal(10, layer.Speed);
        Assert.Equal(360, layer.Angle);
        Assert.Equal(UserMixMode.Normal, layer.MixMode);
        Assert.Equal(UserColorMode.Single, layer.ColorMode);
        Assert.Single(layer.Colors);
        Assert.True(UserColor.TryParse(layer.Colors[0], out Color color));
        Assert.Equal(Color.FromArgb(255, 0x11, 0x22, 0x33).ToArgb(), color.ToArgb());
        Assert.Equal(2, layer.Params.Count);
        Assert.Equal(100, layer.Params["breathSpeed"]);
        Assert.Equal(1, layer.Params["reactiveRandom"]);
    }

    [Fact]
    public void FpsAndSourceModeAreNormalizedToAllowedSets()
    {
        var fpsCases = new (int Input, int Expected)[]
        {
            (15, 15),
            (30, 30),
            (45, 45),
            (60, 60),
            (20, 15),
            (0, 15)
        };
        TestTable.Run("NormalizeFps", fpsCases,
            c => Assert.Equal(c.Expected, UserEffectRules.NormalizeFps(c.Input)));

        var modeCases = new (int Mode, bool Expected)[]
        {
            (0, true),
            (9, true),
            (18, true),
            (50, true),
            (12, false),
            (13, false),
            (22, false),
            (-1, false),
            (500, false),
            (1003, false)
        };
        TestTable.Run("IsLocalSourceMode", modeCases,
            c => Assert.Equal(c.Expected, UserEffectRules.IsLocalSourceMode(c.Mode)));
    }

    [Fact]
    public void LayerBinderMapsSpeedColorDirectionAndParams()
    {
        var breath = new KeyboardRgb();
        UserEffectLayerBinder.Apply(breath, new UserLayer
        {
            SourceMode = 0, Speed = 10, ColorMode = UserColorMode.Single,
            Colors = new[] { UserColor.Format(Color.FromArgb(255, 10, 20, 30)) },
            Params = new Dictionary<string, int> { ["breathSmooth"] = 33 }
        });
        Assert.Equal(100, breath.BreathSpeed);
        Assert.Equal(33, breath.BreathSmooth);
        Assert.Equal(Color.FromArgb(255, 10, 20, 30).ToArgb(), breath.BreathColor.ToArgb());

        var wave = new KeyboardRgb();
        UserEffectLayerBinder.Apply(wave, new UserLayer
        {
            SourceMode = 18, Speed = 5, Angle = 210, ColorMode = UserColorMode.Single, Colors = new[] { "255" }
        });
        Assert.Equal(UserEffectLayerBinder.ScaleSpeed(5, 20), wave.WaveSpeed);
        Assert.Equal(210, wave.WaveAngle);
        Assert.Equal(Color.FromArgb(255).ToArgb(), wave.StaticColor.ToArgb());

        var tint = new KeyboardRgb();
        UserEffectLayerBinder.Apply(tint, new UserLayer
        {
            SourceMode = 24, Speed = 10, ColorMode = UserColorMode.Single, Colors = new[] { "255" }
        });
        Assert.Equal(20, tint.EffectSpeed);
        Assert.False(tint.EffectRandom);
        Assert.Equal(Color.FromArgb(255).ToArgb(), tint.EffectColor.ToArgb());

        var tintRandom = new KeyboardRgb();
        UserEffectLayerBinder.Apply(tintRandom, new UserLayer { SourceMode = 26, Speed = 3, ColorMode = UserColorMode.Random });
        Assert.True(tintRandom.EffectRandom);
        Assert.Equal(UserEffectLayerBinder.ScaleSpeed(3, 20), tintRandom.EffectSpeed);

        var rain = new KeyboardRgb();
        UserEffectLayerBinder.Apply(rain, new UserLayer
        {
            SourceMode = 7, ColorMode = UserColorMode.Palette7, Colors = new[] { "255", "65280", "16711680" }
        });
        Assert.Equal(3, rain.RainColorCount);
        Assert.Equal(Color.FromArgb(255).ToArgb(), rain.RainColors[0].ToArgb());
        Assert.Equal(Color.FromArgb(65280).ToArgb(), rain.RainColors[1].ToArgb());
        Assert.Equal(Color.FromArgb(16711680).ToArgb(), rain.RainColors[2].ToArgb());

        var reactiveRandom = new KeyboardRgb();
        UserEffectLayerBinder.Apply(reactiveRandom, new UserLayer { SourceMode = 3, ColorMode = UserColorMode.Random });
        Assert.True(reactiveRandom.ReactiveRandom);

        var reactiveFixed = new KeyboardRgb();
        UserEffectLayerBinder.Apply(reactiveFixed, new UserLayer
        {
            SourceMode = 3, ColorMode = UserColorMode.Single, Colors = new[] { "65280" }
        });
        Assert.False(reactiveFixed.ReactiveRandom);
        Assert.Equal(Color.FromArgb(65280).ToArgb(), reactiveFixed.ReactiveColor.ToArgb());

        var wheel = new KeyboardRgb();
        UserEffectLayerBinder.Apply(wheel, new UserLayer { SourceMode = 4, Direction = 1 });
        Assert.True(wheel.WheelReverse);

        Assert.Equal(1, UserEffectLayerBinder.ScaleSpeed(1, 20));
        Assert.Equal(20, UserEffectLayerBinder.ScaleSpeed(10, 20));
        Assert.Equal(5, UserEffectLayerBinder.ScaleSpeed(5, 10));
    }

    [Fact]
    public void ConfigCustomModeRoundTripsThroughJsonStore()
    {
        using var temp = new TempDir();
        string configPath = Path.Combine(temp.Path, "rgb.cfg");
        string effectsPath = Path.Combine(temp.Path, UserEffectStore.FileName);
        Guid id = Guid.NewGuid();
        UserEffect effect = UserEffect.CreateDefault("cfg");
        effect.Id = id;
        Assert.True(UserEffectStore.Save(effectsPath, new[] { effect }, out _));

        var rgb = new KeyboardRgb(configPath);
        rgb.LoadConfigLines(new[] { "kbHidMode=500", "customMode=" + id });
        Assert.Equal(KeyboardRgb.CustomModeBase, rgb.KbHidMode);
        Assert.Equal(id.ToString(), rgb.CustomModeId);
        Assert.Equal(KeyboardRgb.CustomModeBase, rgb.CustomMode);
        Assert.NotNull(rgb.UserEffectForMode(KeyboardRgb.CustomModeBase));
        Assert.Null(rgb.CustomEffectsError);

        string text = rgb.SerializeConfig();
        Assert.Contains("customMode=" + id, text);
        var reloaded = new KeyboardRgb(configPath);
        reloaded.LoadConfigLines(text.Split('\n'));
        Assert.Equal(KeyboardRgb.CustomModeBase, reloaded.KbHidMode);
        Assert.Equal(id.ToString(), reloaded.CustomModeId);
    }

    [Fact]
    public void ConfigCustomModeReconcilesSlotIdAndFallsBack()
    {
        using var temp = new TempDir();
        string configPath = Path.Combine(temp.Path, "rgb.cfg");
        string effectsPath = Path.Combine(temp.Path, UserEffectStore.FileName);

        // 存档缺失/损坏/版本不符时回落静态。
        var missing = new KeyboardRgb(configPath);
        missing.LoadConfigLines(new[] { "kbHidMode=500", "customMode=" + Guid.NewGuid() });
        Assert.Equal(KeyboardRgb.ModeStatic, missing.KbHidMode);
        Assert.Null(missing.CustomModeId);
        Assert.Equal(-1, missing.CustomMode);

        File.WriteAllText(effectsPath, "{ broken");
        string original = "kbHidMode=500\ncustomMode=" + Guid.NewGuid() + "\n";
        File.WriteAllText(configPath, original);
        var corrupt = new KeyboardRgb(configPath);
        corrupt.LoadConfig();
        Assert.Equal(KeyboardRgb.ModeStatic, corrupt.KbHidMode);
        Assert.Null(corrupt.CustomModeId);
        Assert.NotNull(corrupt.CustomEffectsError);
        Assert.Equal(original, File.ReadAllText(configPath));

        File.WriteAllText(effectsPath, "{\"SchemaVersion\": 2, \"Effects\": []}");
        var version = new KeyboardRgb(configPath);
        version.LoadConfigLines(new[] { "kbHidMode=500" });
        Assert.Equal(KeyboardRgb.ModeStatic, version.KbHidMode);
        Assert.NotNull(version.CustomEffectsError);

        UserEffect first = UserEffect.CreateDefault("first");
        UserEffect second = UserEffect.CreateDefault("second");
        Assert.True(UserEffectStore.Save(effectsPath, new[] { first, second }, out _));

        // 只有槽位号：采纳该槽位的 ID。
        var slotOnly = new KeyboardRgb(configPath);
        slotOnly.LoadConfigLines(new[] { "kbHidMode=501" });
        Assert.Equal(501, slotOnly.KbHidMode);
        Assert.Equal(second.Id.ToString(), slotOnly.CustomModeId);
        Assert.Equal(501, slotOnly.CustomMode);

        // 槽位越界且没有可用 ID：回落静态。
        var outOfRange = new KeyboardRgb(configPath);
        outOfRange.LoadConfigLines(new[] { "kbHidMode=505" });
        Assert.Equal(KeyboardRgb.ModeStatic, outOfRange.KbHidMode);

        // customMode 的 ID 优先于旧槽位号。
        var mismatch = new KeyboardRgb(configPath);
        mismatch.LoadConfigLines(new[] { "kbHidMode=500", "customMode=" + second.Id });
        Assert.Equal(501, mismatch.KbHidMode);
        Assert.Equal(second.Id.ToString(), mismatch.CustomModeId);

        // 非自定义模式保持原样，仅记录选中的自定义 ID。
        var plain = new KeyboardRgb(configPath);
        plain.LoadConfigLines(new[] { "kbHidMode=18", "customMode=" + first.Id });
        Assert.Equal(18, plain.KbHidMode);
        Assert.Equal(500, plain.CustomMode);
        Assert.Equal(first.Id.ToString(), plain.CustomModeId);
    }

    [Fact]
    public void SaveUserEffectUpsertsAndPersistsToStore()
    {
        using var temp = new TempDir();
        string configPath = Path.Combine(temp.Path, "rgb.cfg");
        string effectsPath = Path.Combine(temp.Path, UserEffectStore.FileName);
        var rgb = new KeyboardRgb(configPath);
        UserEffect effect = UserEffect.CreateDefault("first");
        Assert.True(rgb.SaveUserEffect(effect, out string error));
        Assert.Equal("", error);
        Assert.Single(rgb.UserEffects);
        Assert.True(File.Exists(effectsPath));
        Assert.Equal(KeyboardRgb.CustomModeBase, rgb.CustomModeFor(effect.Id));

        // 同名同 ID 更新，不新增条目。
        UserEffect updated = KeyboardRgb.CloneUserEffect(effect);
        updated.Name = "renamed";
        updated.Layers[0].Opacity = 40;
        Assert.True(rgb.SaveUserEffect(updated, out _));
        Assert.Single(rgb.UserEffects);
        Assert.Equal("renamed", rgb.UserEffects[0].Name);
        Assert.Equal(40, rgb.UserEffects[0].Layers[0].Opacity);

        // 重新加载后仍在。
        var reloaded = new KeyboardRgb(configPath);
        Assert.Single(reloaded.UserEffects);
        Assert.Equal("renamed", reloaded.UserEffects[0].Name);
        Assert.Equal(KeyboardRgb.CustomModeBase, reloaded.CustomModeFor(effect.Id));

        // 无效效果（没有有效层）被拒绝。
        UserEffect broken = new() { Id = Guid.NewGuid(), Name = "bad", Layers = new List<UserLayer>() };
        Assert.False(rgb.SaveUserEffect(broken, out string brokenError));
        Assert.NotEqual("", brokenError);
        Assert.Single(rgb.UserEffects);
    }

    [Fact]
    public void DeleteUserEffectPersistsAndFallsBackToStaticWhenSelected()
    {
        using var temp = new TempDir();
        string configPath = Path.Combine(temp.Path, "rgb.cfg");
        string effectsPath = Path.Combine(temp.Path, UserEffectStore.FileName);
        UserEffect first = UserEffect.CreateDefault("first");
        UserEffect second = UserEffect.CreateDefault("second");
        Assert.True(UserEffectStore.Save(effectsPath, new[] { first, second }, out _));

        var rgb = new KeyboardRgb(configPath);
        rgb.LoadConfigLines(new[] { "kbHidMode=500", "customMode=" + first.Id });
        Assert.Equal(500, rgb.CustomMode);

        Assert.True(rgb.DeleteUserEffect(first.Id, out string error));
        Assert.Equal("", error);
        Assert.Single(rgb.UserEffects);
        Assert.Equal(second.Id, rgb.UserEffects[0].Id);
        Assert.Null(rgb.CustomModeId);
        Assert.Equal(KeyboardRgb.ModeStatic, rgb.KbHidMode);
        Assert.Equal(-1, rgb.CustomModeFor(first.Id));

        // 磁盘同步删除。
        var reloaded = new KeyboardRgb(configPath);
        Assert.Single(reloaded.UserEffects);
        Assert.Equal(second.Id, reloaded.UserEffects[0].Id);

        Assert.False(rgb.DeleteUserEffect(Guid.NewGuid(), out string missingError));
        Assert.NotEqual("", missingError);
    }

    [Fact]
    public void PreviewUserEffectStaysInMemoryAndReloadDiscards()
    {
        using var temp = new TempDir();
        string configPath = Path.Combine(temp.Path, "rgb.cfg");
        string effectsPath = Path.Combine(temp.Path, UserEffectStore.FileName);
        UserEffect saved = UserEffect.CreateDefault("saved");
        Assert.True(UserEffectStore.Save(effectsPath, new[] { saved }, out _));

        var rgb = new KeyboardRgb(configPath);
        UserEffect draft = UserEffect.CreateDefault("draft");
        int mode = rgb.PreviewUserEffect(draft, out string error);
        Assert.Equal("", error);
        Assert.Equal(KeyboardRgb.CustomModeBase + 1, mode);
        Assert.Equal(2, rgb.UserEffects.Count);
        Assert.NotNull(rgb.UserEffectForMode(mode));
        // 预览不改写磁盘。
        var onDisk = new KeyboardRgb(configPath);
        Assert.Single(onDisk.UserEffects);

        // 再预览同 ID 是更新同一槽位。
        UserEffect edited = KeyboardRgb.CloneUserEffect(draft);
        edited.Layers[0].Speed = 9;
        Assert.Equal(mode, rgb.PreviewUserEffect(edited, out _));
        Assert.Equal(9, rgb.UserEffectForMode(mode)!.Layers[0].Speed);

        // Reload 丢弃未保存预览。
        rgb.ReloadUserEffects();
        Assert.Single(rgb.UserEffects);
        Assert.Null(rgb.UserEffectForMode(mode));

        // 编辑现有已保存效果也只改内存。
        UserEffect editSaved = KeyboardRgb.CloneUserEffect(saved);
        editSaved.Name = "preview-name";
        Assert.Equal(KeyboardRgb.CustomModeBase, rgb.PreviewUserEffect(editSaved, out _));
        Assert.Equal("preview-name", rgb.UserEffectForMode(KeyboardRgb.CustomModeBase)!.Name);
        var stillOnDisk = new KeyboardRgb(configPath);
        Assert.Equal("saved", stillOnDisk.UserEffects[0].Name);
    }

    [Fact]
    public void SelectUserEffectWritesCustomModeId()
    {
        using var temp = new TempDir();
        string configPath = Path.Combine(temp.Path, "rgb.cfg");
        string effectsPath = Path.Combine(temp.Path, UserEffectStore.FileName);
        UserEffect first = UserEffect.CreateDefault("first");
        UserEffect second = UserEffect.CreateDefault("second");
        Assert.True(UserEffectStore.Save(effectsPath, new[] { first, second }, out _));

        var rgb = new KeyboardRgb(configPath);
        rgb.SelectUserEffect(second.Id);
        Assert.Equal(second.Id.ToString(), rgb.CustomModeId);
        Assert.Equal(501, rgb.CustomMode);
        Assert.Contains("customMode=" + second.Id, rgb.SerializeConfig());

        rgb.SelectUserEffectMode(KeyboardRgb.CustomModeBase);
        Assert.Equal(first.Id.ToString(), rgb.CustomModeId);
        Assert.Equal(500, rgb.CustomMode);

        // 不存在的 ID 不改变选中。
        rgb.SelectUserEffect(Guid.NewGuid());
        Assert.Equal(first.Id.ToString(), rgb.CustomModeId);
    }
}
