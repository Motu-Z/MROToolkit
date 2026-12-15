using MROToolkit.Hardware;
namespace MROToolkit.Desktop.Services;

/// <summary>
/// 单键 RGB 帧流的窗口侧门面：界面只按名字读写效果参数，具体的帧流对象留在服务层。
/// <para>成员名与帧流对象一致，便于界面按原来的写法调用。</para>
/// </summary>
public sealed class PerKeyRgbView
{
    private readonly KeyboardRgb _rgb;

    private PerKeyRgbView(KeyboardRgb rgb)
    {
        _rgb = rgb;
    }

    /// <summary>取当前帧流对象（没有就按配置新建并连接），失败返回 null。</summary>
    public static PerKeyRgbView? Attach()
    {
        try
        {
            KeyboardRgb? rgb = WpfBackend.EnsurePerKeyRgb();
            return rgb == null ? null : new PerKeyRgbView(rgb);
        }
        catch (Exception ex)
        {
            Logger.WriteError("[hid-fx] 打开单键灯效窗口失败：" + ex.Message);
            return null;
        }
    }

    public bool IsConnected => _rgb.IsConnected;

    public string LastError => _rgb.LastError;

    public bool KbPowerOn
    {
        get => _rgb.KbPowerOn;
        set => _rgb.KbPowerOn = value;
    }

    public bool UseGlobalInput
    {
        get => _rgb.UseGlobalInput;
        set => _rgb.UseGlobalInput = value;
    }

    public int Brightness
    {
        get => _rgb.Brightness;
        set => _rgb.Brightness = value;
    }

    public int KbHidMode
    {
        get => _rgb.KbHidMode;
        set => _rgb.KbHidMode = value;
    }

    public int TargetFps
    {
        get => _rgb.TargetFps;
        set => _rgb.TargetFps = value;
    }

    public int WaveAngle
    {
        get => _rgb.WaveAngle;
        set => _rgb.WaveAngle = value;
    }

    public int FirmwareSpeed
    {
        get => _rgb.FirmwareSpeed;
        set => _rgb.FirmwareSpeed = value;
    }

    public bool FirmwareReverse
    {
        get => _rgb.FirmwareReverse;
        set => _rgb.FirmwareReverse = value;
    }

    public bool RestartMode(int mode, bool persist = false) => _rgb.RestartMode(mode, persist);

    public MROToolkit.Hardware.FirmwareArchive? Archive => _rgb.Archive;

    public System.Drawing.Color[] FirmwareColors
    {
        get => _rgb.FirmwareColors;
        set => _rgb.FirmwareColors = value;
    }

    public bool SaveArchive(MROToolkit.Hardware.FirmwareArchive archive) => _rgb.SaveArchive(archive);

    public bool PreviewArchive(MROToolkit.Hardware.FirmwareArchive archive, int seconds = 3) => _rgb.PreviewArchive(archive, seconds);

    public void ClearArchive() => _rgb.ClearArchive();

    public (int Effect, int Speed, int Brightness, int Direction)? ReadStoredFirmware() => _rgb.ReadStoredFirmware();

    public int WaveSpeed
    {
        get => _rgb.WaveSpeed;
        set => _rgb.WaveSpeed = value;
    }

    public int MixSpeed
    {
        get => _rgb.MixSpeed;
        set => _rgb.MixSpeed = value;
    }

    public int RippleOSpeed
    {
        get => _rgb.RippleOSpeed;
        set => _rgb.RippleOSpeed = value;
    }

    public int ThinkSpeed
    {
        get => _rgb.ThinkSpeed;
        set => _rgb.ThinkSpeed = value;
    }

    public System.Drawing.Color BreathColor
    {
        get => _rgb.BreathColor;
        set => _rgb.BreathColor = value;
    }

    public int BreathSpeed
    {
        get => _rgb.BreathSpeed;
        set => _rgb.BreathSpeed = value;
    }

    public int BreathSmooth
    {
        get => _rgb.BreathSmooth;
        set => _rgb.BreathSmooth = value;
    }

    public int SparkleDensity
    {
        get => _rgb.SparkleDensity;
        set => _rgb.SparkleDensity = value;
    }

    public int SparkleSpeed
    {
        get => _rgb.SparkleSpeed;
        set => _rgb.SparkleSpeed = value;
    }

    public bool WheelReverse
    {
        get => _rgb.WheelReverse;
        set => _rgb.WheelReverse = value;
    }

    public int WheelSpeed
    {
        get => _rgb.WheelSpeed;
        set => _rgb.WheelSpeed = value;
    }

    public int LightningWidth
    {
        get => _rgb.LightningWidth;
        set => _rgb.LightningWidth = value;
    }

    public int LightningSpeed
    {
        get => _rgb.LightningSpeed;
        set => _rgb.LightningSpeed = value;
    }

    public int LightningSmooth
    {
        get => _rgb.LightningSmooth;
        set => _rgb.LightningSmooth = value;
    }

    public int LightningConcurrent
    {
        get => _rgb.LightningConcurrent;
        set => _rgb.LightningConcurrent = value;
    }

    public int FlameSpeed
    {
        get => _rgb.FlameSpeed;
        set => _rgb.FlameSpeed = value;
    }

    public int FlameSmooth
    {
        get => _rgb.FlameSmooth;
        set => _rgb.FlameSmooth = value;
    }

    public int RainDensity
    {
        get => _rgb.RainDensity;
        set => _rgb.RainDensity = value;
    }

    public int RainSpeed
    {
        get => _rgb.RainSpeed;
        set => _rgb.RainSpeed = value;
    }

    public int RainColorCount
    {
        get => _rgb.RainColorCount;
        set => _rgb.RainColorCount = value;
    }

    public System.Drawing.Color[] RainColors => _rgb.RainColors;

    public int MatrixDensity
    {
        get => _rgb.MatrixDensity;
        set => _rgb.MatrixDensity = value;
    }

    public int MatrixSpeed
    {
        get => _rgb.MatrixSpeed;
        set => _rgb.MatrixSpeed = value;
    }

    public int MatrixStyle
    {
        get => _rgb.MatrixStyle;
        set => _rgb.MatrixStyle = value;
    }

    public int MatrixColorCount
    {
        get => _rgb.MatrixColorCount;
        set => _rgb.MatrixColorCount = value;
    }

    public System.Drawing.Color[] MatrixColors => _rgb.MatrixColors;

    public System.Drawing.Color ReactiveColor
    {
        get => _rgb.ReactiveColor;
        set => _rgb.ReactiveColor = value;
    }

    public int ReactiveDuration
    {
        get => _rgb.ReactiveDuration;
        set => _rgb.ReactiveDuration = value;
    }

    public bool ReactiveRandom
    {
        get => _rgb.ReactiveRandom;
        set => _rgb.ReactiveRandom = value;
    }

    public System.Drawing.Color StaticColor
    {
        get => _rgb.StaticColor;
        set => _rgb.StaticColor = value;
    }

    public System.Drawing.Color[] StaticColors => _rgb.StaticColors;

    public int StaticLayout
    {
        get => _rgb.StaticLayout;
        set => _rgb.StaticLayout = value;
    }

    public int StaticZones
    {
        get => _rgb.StaticZones;
        set => _rgb.StaticZones = value;
    }

    public void SaveConfig() => _rgb.SaveConfig();

    public IReadOnlyList<string> CustomKeyNames => _rgb.CustomKeyNames;

    public bool HasSavedCustomFrame => _rgb.HasSavedCustomFrame;

    public System.Drawing.Color[]? LoadSavedCustomFrame(out string error) => _rgb.LoadSavedCustomFrame(out error);

    public bool SaveCustomFrame(IReadOnlyList<System.Drawing.Color> colors, out string error) => _rgb.SaveCustomFrame(colors, out error);

    public bool TryCaptureLocalFrame(out System.Drawing.Color[] colors) => _rgb.TryCaptureLocalFrame(out colors);

    public bool PlayFirmwareCustomFrame(IReadOnlyList<System.Drawing.Color> colors, bool persist = false) => _rgb.PlayFirmwareCustomFrame(colors, persist);

    public void StartMode(int mode, bool persist = false) => _rgb.StartMode(mode, persist);

    public void StopCurrentEffect() => _rgb.StopCurrentEffect();

    public bool ApplyBrightnessToDevice() => _rgb.ApplyBrightnessToDevice();

    public bool Connect() => _rgb.Connect();

    public Task<bool> EnsureHidReadyAsync() => _rgb.EnsureHidReadyAsync();
}
