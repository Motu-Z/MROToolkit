using System.Drawing;
using System.Linq;
using MROToolkit.Contracts;
using MROToolkit.Hardware;
using Xunit;

namespace MROToolkit.Tests;

public class LightingConfigTests
{
    [Fact]
    public void SchemaRoundTripsEverySerializedParam()
    {
        var source = new KeyboardRgb("unused.cfg")
        {
            BreathColor = Color.FromArgb(255, 12, 34, 56),
            BreathSpeed = 42,
            BreathSmooth = 17,
            WaveAngle = 123,
            WaveSpeed = 11,
            MixSpeed = 9,
            RippleOSpeed = 8,
            ThinkSpeed = 7,
            SparkleSpeed = 6,
            SparkleDensity = 5,
            ReactiveColor = Color.FromArgb(255, 9, 8, 7),
            ReactiveRandom = false,
            ReactiveDuration = 33,
            WheelReverse = true,
            WheelSpeed = 10,
            LightningSpeed = 12,
            LightningSmooth = 22,
            LightningWidth = 3,
            LightningConcurrent = 2,
            FlameSpeed = 13,
            FlameSmooth = 24,
            RainSpeed = 14,
            RainDensity = 4,
            RainColorCount = 3,
            MatrixSpeed = 15,
            MatrixStyle = 2,
            MatrixDensity = 4,
            MatrixColorCount = 2,
            StaticLayout = 1,
            StaticZones = 6,
            CloseTimerMinutes = 45,
            TargetFps = 45,
            FirmwareSpeed = 8,
            FirmwareReverse = true,
            EffectColor = Color.FromArgb(255, 11, 22, 33),
            EffectRandom = false,
            EffectSpeed = 17,
            UseGlobalInput = false
        };
        source.RainColors[0] = Color.FromArgb(255, 1, 2, 3);
        source.MatrixColors[1] = Color.FromArgb(255, 4, 5, 6);
        source.StaticColors[2] = Color.FromArgb(255, 7, 8, 9);
        source.StaticColor = Color.FromArgb(255, 7, 8, 9);

        string text = source.SerializeConfig();
        var loaded = new KeyboardRgb("unused.cfg");
        loaded.LoadConfigLines(text.Split('\n'));

        Assert.Equal(source.BreathColor.ToArgb(), loaded.BreathColor.ToArgb());
        Assert.Equal(42, loaded.BreathSpeed);
        Assert.Equal(17, loaded.BreathSmooth);
        Assert.Equal(123, loaded.WaveAngle);
        Assert.Equal(11, loaded.WaveSpeed);
        Assert.Equal(9, loaded.MixSpeed);
        Assert.Equal(8, loaded.RippleOSpeed);
        Assert.Equal(7, loaded.ThinkSpeed);
        Assert.Equal(6, loaded.SparkleSpeed);
        Assert.Equal(5, loaded.SparkleDensity);
        Assert.Equal(source.ReactiveColor.ToArgb(), loaded.ReactiveColor.ToArgb());
        Assert.False(loaded.ReactiveRandom);
        Assert.Equal(33, loaded.ReactiveDuration);
        Assert.True(loaded.WheelReverse);
        Assert.Equal(10, loaded.WheelSpeed);
        Assert.Equal(12, loaded.LightningSpeed);
        Assert.Equal(22, loaded.LightningSmooth);
        Assert.Equal(3, loaded.LightningWidth);
        Assert.Equal(2, loaded.LightningConcurrent);
        Assert.Equal(13, loaded.FlameSpeed);
        Assert.Equal(24, loaded.FlameSmooth);
        Assert.Equal(14, loaded.RainSpeed);
        Assert.Equal(4, loaded.RainDensity);
        Assert.Equal(3, loaded.RainColorCount);
        Assert.Equal(15, loaded.MatrixSpeed);
        Assert.Equal(2, loaded.MatrixStyle);
        Assert.Equal(4, loaded.MatrixDensity);
        Assert.Equal(2, loaded.MatrixColorCount);
        Assert.Equal(1, loaded.StaticLayout);
        Assert.Equal(6, loaded.StaticZones);
        Assert.Equal(45, loaded.CloseTimerMinutes);
        Assert.Equal(45, loaded.TargetFps);
        Assert.Equal(8, loaded.FirmwareSpeed);
        Assert.True(loaded.FirmwareReverse);
        Assert.Equal(source.EffectColor.ToArgb(), loaded.EffectColor.ToArgb());
        Assert.False(loaded.EffectRandom);
        Assert.Equal(17, loaded.EffectSpeed);
        Assert.False(loaded.UseGlobalInput);
        Assert.Equal(source.RainColors[0].ToArgb(), loaded.RainColors[0].ToArgb());
        Assert.Equal(source.MatrixColors[1].ToArgb(), loaded.MatrixColors[1].ToArgb());
        Assert.Equal(source.StaticColors[2].ToArgb(), loaded.StaticColors[2].ToArgb());
    }

    [Fact]
    public void LegacyKeysStillLoadAndDisabledFirmwareFallsBack()
    {
        var rgb = new KeyboardRgb("unused.cfg");
        rgb.LoadConfigLines(new[]
        {
            "breathSpeed=999",
            "waveAngle=-5",
            "reactiveRandom=5",
            "staticColor=255",
            "kbHidMode=1007",
            "rainColors=255,65280",
            "firmwareSpeed=99"
        });

        Assert.Equal(100, rgb.BreathSpeed);
        Assert.Equal(0, rgb.WaveAngle);
        Assert.True(rgb.ReactiveRandom);
        Assert.Equal(Color.FromArgb(255).ToArgb(), rgb.StaticColor.ToArgb());
        Assert.Equal(HidStreamerEffects.FirmwareBase + 3, rgb.KbHidMode);
        Assert.Equal(Color.FromArgb(255).ToArgb(), rgb.RainColors[0].ToArgb());
        Assert.Equal(Color.FromArgb(65280).ToArgb(), rgb.RainColors[1].ToArgb());
        Assert.Equal(10, rgb.FirmwareSpeed);
    }

    [Fact]
    public void EffectParametersRoundTrip()
    {
        var source = new KeyboardRgb("unused.cfg")
        {
            EffectColor = Color.FromArgb(255, 1, 2, 3),
            EffectRandom = false,
            EffectSpeed = 4
        };
        string text = source.SerializeConfig();
        Assert.Contains("effectColor=", text);
        Assert.Contains("effectRandom=", text);
        Assert.Contains("effectSpeed=", text);
        Assert.DoesNotContain("rogColor=", text);
        var loaded = new KeyboardRgb("unused.cfg");
        loaded.LoadConfigLines(text.Split('\n'));
        Assert.Equal(source.EffectColor.ToArgb(), loaded.EffectColor.ToArgb());
        Assert.False(loaded.EffectRandom);
        Assert.Equal(4, loaded.EffectSpeed);

        var random = new KeyboardRgb("unused.cfg");
        random.LoadConfigLines(new[] { "effectColor=-1" });
        Assert.True(random.EffectRandom);

        // 旧键仍作别名读取，新键优先覆盖。
        var legacy = new KeyboardRgb("unused.cfg");
        legacy.LoadConfigLines(new[] { "rogColor=255", "rogRandom=0", "rogSpeed=99" });
        Assert.Equal(Color.FromArgb(255).ToArgb(), legacy.EffectColor.ToArgb());
        Assert.False(legacy.EffectRandom);
        Assert.Equal(20, legacy.EffectSpeed);
        legacy.LoadConfigLines(new[] { "rogColor=-1", "effectColor=65280", "rogSpeed=3", "effectSpeed=7" });
        Assert.Equal(Color.FromArgb(65280).ToArgb(), legacy.EffectColor.ToArgb());
        Assert.Equal(7, legacy.EffectSpeed);
    }

    [Fact]
    public void ArchiveConfigSanitizesDisabledModeAndDirection()
    {
        var rgb = new KeyboardRgb("unused.cfg");
        rgb.LoadConfigLines(new[] { "archiveMode=1007", "archiveReverse=1" });
        Assert.Equal(HidStreamerEffects.FirmwareBase + 3, rgb.Archive!.Mode);
        Assert.Equal(2, rgb.Archive.Direction);

        var wave = new KeyboardRgb("unused.cfg");
        wave.LoadConfigLines(new[] { "archiveMode=1003", "archiveDirection=4" });
        Assert.Equal(4, wave.Archive!.Direction);

        var local = new KeyboardRgb("unused.cfg");
        local.LoadConfigLines(new[] { "archiveMode=7" });
        Assert.Equal(HidStreamerEffects.FirmwareBase + 3, local.Archive!.Mode);

        var custom = new KeyboardRgb("unused.cfg");
        custom.LoadConfigLines(new[] { "archiveMode=1051" });
        Assert.Equal(HidStreamerEffects.FirmwareBase + 3, custom.Archive!.Mode);
    }

    [Fact]
    public void LegacyLocalHidModesFallBackOnLoad()
    {
        var mode12 = new KeyboardRgb("unused.cfg");
        mode12.LoadConfigLines(new[] { "kbHidMode=12" });
        Assert.Equal(18, mode12.KbHidMode);

        var alias = new KeyboardRgb("unused.cfg");
        alias.LoadConfigLines(new[] { "kbHidMode=13" });
        Assert.Equal(19, alias.KbHidMode);

        var disabled = new KeyboardRgb("unused.cfg");
        disabled.LoadConfigLines(new[] { "kbHidMode=2" });
        Assert.Equal(2, disabled.KbHidMode);

        var custom = new KeyboardRgb("unused.cfg");
        custom.LoadConfigLines(new[] { "kbHidMode=1051" });
        Assert.Equal(HidStreamerEffects.FirmwareBase + 3, custom.KbHidMode);
    }

    [Fact]
    public void PortedExtraEffectsRoundTripThroughConfig()
    {
        var source = new KeyboardRgb("unused.cfg")
        {
            RippleColor = Color.FromArgb(255, 7, 8, 9),
            RippleRandom = false,
            TouchRippleSpeed = 9,
            TouchRippleWidth = 3,
            RainbowSpeed = 17,
            QuicksandSpeed = 8,
            QuicksandScale = 6,
            CurrentSpeed = 7,
            CurrentWidth = 5,
            TouchCurrentSpeed = 4,
            TouchCurrentWidth = 3,
            AmbientBlur = 6,
            AmbientResponse = 9
        };
        source.QuicksandColors[1] = Color.FromArgb(255, 1, 2, 3);
        source.CurrentColors[2] = Color.FromArgb(255, 4, 5, 6);
        source.TouchCurrentColors[0] = Color.FromArgb(255, 10, 11, 12);

        string text = source.SerializeConfig();
        var loaded = new KeyboardRgb("unused.cfg");
        loaded.LoadConfigLines(text.Split('\n'));

        Assert.Equal(source.RippleColor.ToArgb(), loaded.RippleColor.ToArgb());
        Assert.False(loaded.RippleRandom);
        Assert.Equal(9, loaded.TouchRippleSpeed);
        Assert.Equal(3, loaded.TouchRippleWidth);
        Assert.Equal(17, loaded.RainbowSpeed);
        Assert.Equal(8, loaded.QuicksandSpeed);
        Assert.Equal(6, loaded.QuicksandScale);
        Assert.Equal(7, loaded.CurrentSpeed);
        Assert.Equal(5, loaded.CurrentWidth);
        Assert.Equal(4, loaded.TouchCurrentSpeed);
        Assert.Equal(3, loaded.TouchCurrentWidth);
        Assert.Equal(6, loaded.AmbientBlur);
        Assert.Equal(9, loaded.AmbientResponse);
        Assert.Equal(source.QuicksandColors[1].ToArgb(), loaded.QuicksandColors[1].ToArgb());
        Assert.Equal(source.CurrentColors[2].ToArgb(), loaded.CurrentColors[2].ToArgb());
        Assert.Equal(source.TouchCurrentColors[0].ToArgb(), loaded.TouchCurrentColors[0].ToArgb());
    }

    [Fact]
    public void ParamKeysAreUnique()
    {
        var keys = LightingParams.All.Select(p => p.Key).ToArray();
        Assert.Equal(keys.Length, keys.Distinct().Count());
    }
}
