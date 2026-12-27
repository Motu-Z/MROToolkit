using MROToolkit.Hardware;
using Xunit;

namespace MROToolkit.Tests;

[CollectionDefinition("LegacyLightingGate", DisableParallelization = true)]
public class LegacyLightingGateCollection
{
}

[Collection("LegacyLightingGate")]
public class LegacyLightingGateTests
{
    [Fact]
    public void ApplyModeWithGateEnabledDoesNotStartEffectThread()
    {
        bool previous = LegacyLightingGate.DisableLegacyKeyboardRendering;
        LegacyLightingGate.DisableLegacyKeyboardRendering = true;
        try
        {
            var rgb = new KeyboardRgb();
            Assert.False(rgb.ApplyMode(KeyboardRgb.ModeStatic));
            Assert.Equal(-1, rgb.ActiveMode);
            Assert.False(rgb.SoftwareLightingActive);
            Assert.False(rgb.IsEffectRunning(KeyboardRgb.ModeStatic));
        }
        finally
        {
            LegacyLightingGate.DisableLegacyKeyboardRendering = previous;
        }
    }

    [Fact]
    public void StartModeWithGateEnabledDoesNotStartEffectThread()
    {
        bool previous = LegacyLightingGate.DisableLegacyKeyboardRendering;
        LegacyLightingGate.DisableLegacyKeyboardRendering = true;
        try
        {
            var rgb = new KeyboardRgb();
            rgb.StartMode(KeyboardRgb.ModeStatic);
            Assert.Equal(-1, rgb.ActiveMode);
            Assert.False(rgb.SoftwareLightingActive);
            Assert.False(rgb.IsEffectRunning(KeyboardRgb.ModeStatic));
        }
        finally
        {
            LegacyLightingGate.DisableLegacyKeyboardRendering = previous;
        }
    }
}
