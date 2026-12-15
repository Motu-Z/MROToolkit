using MROToolkit.Hardware;
using MROToolkit.Helpers;
using System;
using Xunit;

namespace MROToolkit.Tests;

public class AudioEffectTests
{
    [Fact]
    public void Fft_PeaksAtInputFrequency()
    {
        const int n = 64;
        var re = new float[n];
        var im = new float[n];
        for (int i = 0; i < n; i++)
        {
            re[i] = (float)Math.Cos(2.0 * Math.PI * 5 * i / n);
        }

        AudioSpectrumSource.Fft(re, im);

        int peak = 0;
        double best = 0;
        for (int i = 0; i < n / 2; i++)
        {
            double magnitude = Math.Sqrt(re[i] * re[i] + im[i] * im[i]);
            if (magnitude <= best) continue;
            best = magnitude;
            peak = i;
        }
        Assert.Equal(5, peak);
    }

    [Fact]
    public void MapBands_PutsTheLoudestBandFirst()
    {
        const int n = 1024;
        var re = new float[n];
        var im = new float[n];
        re[120] = 50f;
        var bands = new float[8];

        AudioSpectrumSource.MapBands(re, im, bands, 48000);

        int peak = 0;
        for (int i = 1; i < bands.Length; i++)
        {
            if (bands[i] > bands[peak]) peak = i;
        }
        Assert.InRange(peak, 1, 6);
        Assert.Equal(1f, bands[peak]);
    }

    [Fact]
    public void MapBands_IsSilentWithoutSignal()
    {
        var bands = new float[8];

        AudioSpectrumSource.MapBands(new float[1024], new float[1024], bands, 48000);

        Assert.All(bands, value => Assert.Equal(0f, value));
    }

    [Theory]
    [InlineData(0.0, 0, 0.0)]
    [InlineData(1.0, 0, 1.0)]
    [InlineData(1.0, 6, 1.0)]
    [InlineData(0.0, 6, 0.0)]
    public void AudioKeyLit_ClampsByRow(double level, int row, double expected) =>
        Assert.Equal(expected, KeyboardRgb.AudioKeyLit(level, row), 6);

    [Fact]
    public void AudioKeyLit_AppliesGammaInMiddleRange()
    {
        Assert.Equal(Math.Pow(0.86, 0.82), KeyboardRgb.AudioKeyLit(0.1, 6), 6);
        Assert.Equal(Math.Pow(0.43, 0.82), KeyboardRgb.AudioKeyLit(0.05, 6), 6);
    }

    [Fact]
    public void AudioColumnShape_RaisesBandsWithNeighbourBleed()
    {
        var bands = new float[] { 0f, 1f, 0f, 0f, 0f, 0f, 0f, 0f };

        double centre = KeyboardRgb.AudioColumnShape(bands, 1, 0.5);
        double silent = KeyboardRgb.AudioColumnShape(bands, 6, 0.5);

        Assert.InRange(centre, 0.55, 0.70);
        Assert.Equal(0.0, silent);
    }
}
