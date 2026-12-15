using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace MROToolkit.Helpers;

/// <summary>默认输出设备的 WASAPI 回环采样，交给灯效按帧取频谱。</summary>
internal sealed class AudioSpectrumSource : IDisposable
{
    private const int FftSize = 1024;
    private const int RingSize = FftSize * 2;
    private const uint LoopbackFlag = 0x00020000;
    private const int DataFlowRender = 0;

    private readonly object _ringLock = new();
    private readonly float[] _ring = new float[RingSize];
    private readonly float[] _re = new float[FftSize];
    private readonly float[] _im = new float[FftSize];
    private readonly float[] _window = new float[FftSize];
    private int _ringWrite;
    private int _ringCount;
    private long _lastSampleTick;
    private bool _disposed;
    private Thread? _capture;
    private IAudioClient? _client;
    private IAudioCaptureClient? _captureClient;
    private int _channels;
    private int _bytesPerSample;
    private bool _isFloat;
    private int[]? _bandEdges;

    internal AudioSpectrumSource()
    {
        for (int i = 0; i < FftSize; i++)
        {
            _window[i] = (float)(0.5 - 0.5 * Math.Cos(2.0 * Math.PI * i / (FftSize - 1)));
        }
        Open();
        _capture = new Thread(CaptureLoop) { IsBackground = true, Name = "audio-loopback" };
        _capture.Start();
    }

    internal bool IsActive => _captureClient != null;

    private void Open()
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        Marshal.ThrowExceptionForHR(enumerator.GetDefaultAudioEndpoint(DataFlowRender, 0, out IMMDevice device));
        Guid iid = typeof(IAudioClient).GUID;
        Marshal.ThrowExceptionForHR(device.Activate(ref iid, 1u, IntPtr.Zero, out object clientObject));
        _client = (IAudioClient)clientObject;
        try
        {
            Marshal.ThrowExceptionForHR(_client.GetMixFormat(out IntPtr formatPtr));
            try
            {
                ReadFormat(formatPtr, out _channels, out _bytesPerSample, out _isFloat);
                Marshal.ThrowExceptionForHR(_client.Initialize(0, LoopbackFlag, 2_000_000L, 0L, formatPtr, IntPtr.Zero));
            }
            finally
            {
                Marshal.FreeCoTaskMem(formatPtr);
            }
            Guid captureIid = typeof(IAudioCaptureClient).GUID;
            Marshal.ThrowExceptionForHR(_client.GetService(ref captureIid, out object captureObject));
            _captureClient = (IAudioCaptureClient)captureObject;
            Marshal.ThrowExceptionForHR(_client.Start());
        }
        catch
        {
            _client = null;
            throw;
        }
    }

    private static void ReadFormat(IntPtr formatPtr, out int channels, out int bytesPerSample, out bool isFloat)
    {
        ushort tag = (ushort)Marshal.ReadInt16(formatPtr, 0);
        channels = Math.Max(1, (int)Marshal.ReadInt16(formatPtr, 2));
        ushort blockAlign = (ushort)Marshal.ReadInt16(formatPtr, 12);
        ushort bits = (ushort)Marshal.ReadInt16(formatPtr, 14);
        bytesPerSample = Math.Max(1, (bits + 7) / 8);
        if (tag == 0xFFFE)
        {
            // WAVEFORMATEXTENSIBLE：子格式 GUID 前两字节即 1(PCM) / 3(IEEE float)。
            tag = (ushort)Marshal.ReadInt16(formatPtr, 24);
        }
        isFloat = tag == 3 && bytesPerSample == 4;
        bool supported = isFloat || (tag == 1 && bytesPerSample is 2 or 4);
        if (!supported || blockAlign < bytesPerSample * channels)
        {
            throw new NotSupportedException($"回环格式不支持 tag={tag} bits={bits} align={blockAlign}");
        }
    }

    private void CaptureLoop()
    {
        byte[]? scratch = null;
        while (!Volatile.Read(ref _disposed))
        {
            try
            {
                if (_captureClient == null || _client == null) return;
                Marshal.ThrowExceptionForHR(_captureClient.GetNextPacketSize(out uint packetFrames));
                if (packetFrames == 0)
                {
                    Thread.Sleep(5);
                    continue;
                }
                for (int guard = 0; guard < 8 && packetFrames > 0; guard++)
                {
                    Marshal.ThrowExceptionForHR(_captureClient.GetBuffer(out IntPtr data, out uint frames,
                        out uint flags, out _, out _));
                    int bytes = (int)frames * _channels * _bytesPerSample;
                    if (bytes > 0 && data != IntPtr.Zero && (flags & 2u) == 0)
                    {
                        if (scratch == null || scratch.Length < bytes) scratch = new byte[bytes];
                        Marshal.Copy(data, scratch, 0, bytes);
                        Append(scratch, (int)frames);
                    }
                    Marshal.ThrowExceptionForHR(_captureClient.ReleaseBuffer(frames));
                    Marshal.ThrowExceptionForHR(_captureClient.GetNextPacketSize(out packetFrames));
                }
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
                return;
            }
        }
    }

    private void Append(byte[] buffer, int frames)
    {
        lock (_ringLock)
        {
            for (int frame = 0; frame < frames; frame++)
            {
                double sum = 0;
                int baseOffset = frame * _channels * _bytesPerSample;
                for (int channel = 0; channel < _channels; channel++)
                {
                    int offset = baseOffset + channel * _bytesPerSample;
                    sum += _isFloat
                        ? BitConverter.ToSingle(buffer, offset)
                        : _bytesPerSample == 4
                            ? BitConverter.ToInt32(buffer, offset) / 2147483648.0
                            : BitConverter.ToInt16(buffer, offset) / 32768.0;
                }
                _ring[_ringWrite] = (float)(sum / _channels);
                _ringWrite = (_ringWrite + 1) % RingSize;
                if (_ringCount < RingSize) _ringCount++;
            }
            Volatile.Write(ref _lastSampleTick, Environment.TickCount64);
        }
    }

    /// <summary>取一帧频谱：各频段 0..1，按峰值归一。超过 250 毫秒没有新采样即视为无声，返回全零。</summary>
    internal float[] ReadSpectrum(int bands)
    {
        float[] result = new float[Math.Max(1, bands)];
        ReadSpectrum(result);
        return result;
    }

    /// <summary>写入调用方复用缓冲，避免每帧分配。</summary>
    internal void ReadSpectrum(float[] result)
    {
        Array.Clear(result);
        if (Environment.TickCount64 - Volatile.Read(ref _lastSampleTick) > 250) return;
        lock (_ringLock)
        {
            if (_ringCount < FftSize) return;
            int start = (_ringWrite - FftSize + RingSize) % RingSize;
            for (int i = 0; i < FftSize; i++)
            {
                _re[i] = _ring[(start + i) % RingSize] * _window[i];
                _im[i] = 0f;
            }
        }
        Fft(_re, _im);
        if (_bandEdges == null || _bandEdges.Length != result.Length + 1)
        {
            _bandEdges = BuildBandEdges(result.Length, 44100, FftSize / 2);
        }
        MapBands(_re, _im, result, _bandEdges);
    }

    internal static void MapBands(float[] re, float[] im, float[] bands, int sampleRate)
        => MapBands(re, im, bands, BuildBandEdges(bands.Length, sampleRate, re.Length / 2));

    private static int[] BuildBandEdges(int bandCount, int sampleRate, int half)
    {
        double nyquist = sampleRate / 2.0;
        double low = 40.0;
        double high = Math.Min(12000.0, nyquist);
        var edges = new int[bandCount + 1];
        for (int i = 0; i <= bandCount; i++)
        {
            double freq = low * Math.Pow(high / low, (double)i / bandCount);
            edges[i] = Math.Clamp((int)Math.Round(freq / nyquist * half), 1, half - 1);
        }
        return edges;
    }

    private static void MapBands(float[] re, float[] im, float[] bands, int[] edges)
    {
        double peak = 1e-6;
        for (int i = 0; i < bands.Length; i++)
        {
            double sum = 0;
            int count = 0;
            for (int bin = edges[i]; bin < Math.Max(edges[i] + 1, edges[i + 1]); bin++)
            {
                sum += Math.Sqrt(re[bin] * re[bin] + im[bin] * im[bin]);
                count++;
            }
            bands[i] = (float)(sum / Math.Max(1, count));
            peak = Math.Max(peak, bands[i]);
        }
        for (int i = 0; i < bands.Length; i++)
        {
            bands[i] = (float)Math.Clamp(bands[i] / peak * 1.6, 0.0, 1.0);
        }
    }

    internal static void Fft(float[] re, float[] im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            double angle = -2.0 * Math.PI / len;
            float wRe = (float)Math.Cos(angle);
            float wIm = (float)Math.Sin(angle);
            for (int i = 0; i < n; i += len)
            {
                float curRe = 1f, curIm = 0f;
                for (int k = 0; k < len / 2; k++)
                {
                    int a = i + k;
                    int b = a + len / 2;
                    float bRe = re[b] * curRe - im[b] * curIm;
                    float bIm = re[b] * curIm + im[b] * curRe;
                    re[b] = re[a] - bRe;
                    im[b] = im[a] - bIm;
                    re[a] += bRe;
                    im[a] += bIm;
                    float nextRe = curRe * wRe - curIm * wIm;
                    curIm = curRe * wIm + curIm * wRe;
                    curRe = nextRe;
                }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_client != null) _client.Stop();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
        }
        _capture?.Join(200);
        _captureClient = null;
        _client = null;
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject
    {
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
        [PreserveSig] int GetDevice(string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid interfaceId, uint classContext, IntPtr activationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object activated);
        [PreserveSig] int OpenPropertyStore(uint access, out IntPtr properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }

    [ComImport]
    [Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity,
            IntPtr format, IntPtr audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid interfaceId,
            [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport]
    [Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out long devicePosition,
            out long qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}
