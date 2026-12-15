using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using MROToolkit.Hardware;
using Xunit;

namespace MROToolkit.Tests;

public class CustomFrameTests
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

    private static Color[] EmptyColors(int count = 102) =>
        Enumerable.Repeat(Color.FromArgb(255, 0, 0, 0), count).ToArray();

    [Fact]
    public void KeyNamesCover102UniqueKeys()
    {
        var rgb = new KeyboardRgb();
        IReadOnlyList<string> names = rgb.CustomKeyNames;
        Assert.Equal(102, names.Count);
        Assert.Equal(102, names.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("Esc", names);
        Assert.Contains("Space", names);
        Assert.Contains("Enter", names);
        Assert.Contains("NumpadEnter", names);
        Assert.Contains("ArrowUp", names);
        Assert.Contains("FnLockCam", names);
        IReadOnlyList<(string Name, double X, double Y)> centers = rgb.CustomKeyCenters();
        Assert.Equal(102, centers.Count);
        Assert.Equal(names.ToArray(), centers.Select(c => c.Name).ToArray());
    }

    [Fact]
    public void BuildFrameWritesKeyColorsAndMirrorsAliases()
    {
        Color[] colors = EmptyColors();
        colors[0] = Color.FromArgb(255, 255, 0, 0);
        colors[1] = Color.FromArgb(255, 0, 128, 64);
        byte[] frame = KeyboardRgb.BuildCustomFrame(colors);
        Assert.Equal(512, frame.Length);
        Assert.Equal(new byte[] { 255, 0, 0 }, frame[21..24]);
        Assert.Equal(new byte[] { 0, 128, 64 }, frame[45..48]);
        Color[] back = KeyboardRgb.ColorsFromCustomFrame(frame);
        Assert.Equal(102, back.Length);
        Assert.Equal(Color.FromArgb(255, 255, 0, 0), back[0]);
        Assert.Equal(Color.FromArgb(255, 0, 128, 64), back[1]);
        Assert.Equal(Color.FromArgb(255, 0, 0, 0), back[2]);

        Color[] mirrored = EmptyColors();
        List<string> names = ((IReadOnlyList<string>)new KeyboardRgb().CustomKeyNames).ToList();
        int enterIndex = names.IndexOf("Enter");
        int shiftIndex = names.IndexOf("ShiftL");
        mirrored[enterIndex] = Color.FromArgb(255, 10, 20, 30);
        mirrored[shiftIndex] = Color.FromArgb(255, 40, 50, 60);
        byte[] mirrorFrame = KeyboardRgb.BuildCustomFrame(mirrored);
        Assert.Equal(new byte[] { 10, 20, 30 }, mirrorFrame[345..348]);
        Assert.Equal(new byte[] { 40, 50, 60 }, mirrorFrame[29..32]);
        Assert.Equal(new byte[] { 10, 20, 30 }, mirrorFrame[349..352]);
        Assert.Equal(new byte[] { 40, 50, 60 }, mirrorFrame[5..8]);
    }

    [Fact]
    public void StoreRoundTripsOmitsBlackAndDropsInvalidKeys()
    {
        using var temp = new TempDir();
        string path = Path.Combine(temp.Path, CustomFrameStore.FileName);
        var keys = new Dictionary<string, Color>
        {
            ["Esc"] = Color.FromArgb(255, 255, 0, 0),
            ["Space"] = Color.FromArgb(255, 0, 0, 255),
            ["Tab"] = Color.FromArgb(255, 0, 0, 0)
        };
        Assert.True(CustomFrameStore.Save(path, keys, out string error));
        Assert.Equal("", error);
        string json = File.ReadAllText(path);
        Assert.Contains("\"SchemaVersion\": 1", json);
        Assert.Contains("#FF0000", json);
        Assert.DoesNotContain("Tab", json);

        CustomFrameStore.LoadResult loaded = CustomFrameStore.Load(path);
        Assert.True(loaded.Exists);
        Assert.True(loaded.Ok);
        Assert.Equal("", loaded.Error);
        Assert.Equal(2, loaded.Keys.Count);
        Assert.Equal(Color.FromArgb(255, 255, 0, 0), loaded.Keys["Esc"]);
        Assert.Equal(Color.FromArgb(255, 0, 0, 255), loaded.Keys["Space"]);

        const string mixed = """
            {
              "schemaVersion": 1,
              "keys": {
                "Esc": "#FF0000",
                "": "#00FF00",
                "Space": "not-a-color",
                "Tab": "#0000FF"
              }
            }
            """;
        CustomFrameStore.LoadResult dropped = CustomFrameStore.Parse(mixed, "mem.json");
        Assert.True(dropped.Ok);
        Assert.Equal(2, dropped.Keys.Count);
        Assert.Equal(Color.FromArgb(255, 255, 0, 0), dropped.Keys["Esc"]);
        Assert.Equal(Color.FromArgb(255, 0, 0, 255), dropped.Keys["Tab"]);
        Assert.Contains("丢弃 2", dropped.Error);

        string missingPath = Path.Combine(temp.Path, "missing", CustomFrameStore.FileName);
        CustomFrameStore.LoadResult missing = CustomFrameStore.Load(missingPath);
        Assert.False(missing.Exists);
        Assert.False(missing.Ok);
        Assert.Equal("", missing.Error);
        Assert.Empty(missing.Keys);
    }

    [Fact]
    public void StoreRejectsCorruptOrVersionMismatch()
    {
        string[] cases =
        {
            "{ broken",
            "null",
            "{\"schemaVersion\": 2, \"keys\": {}}",
            "{\"schemaVersion\": 1, \"keys\": null}",
            "{\"schemaVersion\": 1}"
        };
        TestTable.Run("Parse", cases, json =>
        {
            CustomFrameStore.LoadResult result = CustomFrameStore.Parse(json, "mem.json");
            Assert.False(result.Ok);
            Assert.NotEqual("", result.Error);
            Assert.Empty(result.Keys);
        });
    }

    [Fact]
    public void SavedFrameConfigRoundTripsAndRejectsBadInput()
    {
        using var temp = new TempDir();
        string configPath = Path.Combine(temp.Path, "rgb.cfg");
        var rgb = new KeyboardRgb(configPath);
        Assert.False(rgb.HasSavedCustomFrame);
        Assert.Null(rgb.LoadSavedCustomFrame(out _));
        Assert.False(rgb.TryCaptureLocalFrame(out Color[] captured));
        Assert.Empty(captured);
        Assert.False(rgb.SaveCustomFrame(EmptyColors(10), out string shortError));
        Assert.NotEqual("", shortError);

        Color[] colors = EmptyColors();
        colors[0] = Color.FromArgb(255, 255, 0, 0);
        colors[10] = Color.FromArgb(255, 0, 200, 100);
        Assert.True(rgb.SaveCustomFrame(colors, out string error));
        Assert.Equal("", error);
        Assert.True(File.Exists(Path.Combine(temp.Path, CustomFrameStore.FileName)));
        Assert.True(rgb.HasSavedCustomFrame);

        var reloaded = new KeyboardRgb(configPath);
        Assert.True(reloaded.HasSavedCustomFrame);
        Color[] loaded = reloaded.LoadSavedCustomFrame(out string loadError);
        Assert.NotNull(loaded);
        Assert.Equal("", loadError);
        Assert.Equal(102, loaded.Length);
        Assert.Equal(Color.FromArgb(255, 255, 0, 0), loaded[0]);
        Assert.Equal(Color.FromArgb(255, 0, 200, 100), loaded[10]);
        Assert.Equal(Color.FromArgb(255, 0, 0, 0), loaded[1]);
    }

    [Fact]
    public void CustomFrameModeIsNeverPersistedAndFallsBack()
    {
        using var temp = new TempDir();
        string configPath = Path.Combine(temp.Path, "rgb.cfg");
        var rgb = new KeyboardRgb(configPath);
        rgb.LoadConfigLines(new[] { "mode=1051", "kbHidMode=1003" });
        string text = rgb.SerializeConfig();
        Assert.DoesNotContain("mode=1051", text);
        Assert.Contains("mode=0", text);
        Assert.Equal(1003, rgb.KbHidMode);

        var normal = new KeyboardRgb(configPath);
        normal.LoadConfigLines(new[] { "mode=1003" });
        Assert.Contains("mode=1003", normal.SerializeConfig());

        var saved = new KeyboardRgb(configPath);
        saved.LoadConfigLines(new[] { "kbHidMode=1051" });
        Assert.NotEqual(1051, saved.KbHidMode);
        Assert.Equal(1003, saved.KbHidMode);
    }
}
