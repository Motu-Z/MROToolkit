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

    public System.Drawing.Color EffectColor
    {
        get => _rgb.EffectColor;
        set => _rgb.EffectColor = value;
    }

    public bool EffectRandom
    {
        get => _rgb.EffectRandom;
        set => _rgb.EffectRandom = value;
    }

    public int EffectSpeed
    {
        get => _rgb.EffectSpeed;
        set => _rgb.EffectSpeed = value;
    }

    public int RainbowSpeed
    {
        get => _rgb.RainbowSpeed;
        set => _rgb.RainbowSpeed = value;
    }

    public int TouchRippleSpeed
    {
        get => _rgb.TouchRippleSpeed;
        set => _rgb.TouchRippleSpeed = value;
    }

    public int QuicksandSpeed
    {
        get => _rgb.QuicksandSpeed;
        set => _rgb.QuicksandSpeed = value;
    }

    public int CurrentSpeed
    {
        get => _rgb.CurrentSpeed;
        set => _rgb.CurrentSpeed = value;
    }

    public int TouchCurrentSpeed
    {
        get => _rgb.TouchCurrentSpeed;
        set => _rgb.TouchCurrentSpeed = value;
    }

    public System.Drawing.Color[] QuicksandColors => _rgb.QuicksandColors;

    public System.Drawing.Color[] CurrentColors => _rgb.CurrentColors;

    public System.Drawing.Color[] TouchCurrentColors => _rgb.TouchCurrentColors;

    public System.Drawing.Color RippleColor
    {
        get => _rgb.RippleColor;
        set => _rgb.RippleColor = value;
    }

    public bool RippleRandom
    {
        get => _rgb.RippleRandom;
        set => _rgb.RippleRandom = value;
    }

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

    public IReadOnlyList<(string Name, double X, double Y)> CustomKeyCenters() => _rgb.CustomKeyCenters();

    public bool HasSavedCustomFrame => _rgb.HasSavedCustomFrame;

    public System.Drawing.Color[]? LoadSavedCustomFrame(out string error) => _rgb.LoadSavedCustomFrame(out error);

    public bool SaveCustomFrame(IReadOnlyList<System.Drawing.Color> colors, out string error) => _rgb.SaveCustomFrame(colors, out error);

    public bool TryCaptureLocalFrame(out System.Drawing.Color[] colors) => _rgb.TryCaptureLocalFrame(out colors);

    public bool PlayFirmwareCustomFrame(IReadOnlyList<System.Drawing.Color> colors, bool persist = false) => _rgb.PlayFirmwareCustomFrame(colors, persist);

    public IReadOnlyList<UserEffectView> ListUserEffects()
    {
        var list = new List<UserEffectView>();
        foreach (UserEffect effect in _rgb.UserEffects) list.Add(UserEffectViewMapper.ToView(effect));
        return list;
    }

    public string? CustomEffectsError => _rgb.CustomEffectsError;

    public string? SelectedUserEffectId => _rgb.CustomModeId;

    public int SelectedUserEffectMode => _rgb.CustomMode;

    public bool IsUserEffectMode(int mode) => KeyboardRgb.IsCustomMode(mode);

    public int UserEffectModeFor(string id) => Guid.TryParse(id, out Guid guid) ? _rgb.CustomModeFor(guid) : -1;

    public bool SaveUserEffect(UserEffectView view, out string error) =>
        _rgb.SaveUserEffect(UserEffectViewMapper.ToModel(view), out error);

    public bool DeleteUserEffect(string id, out string error)
    {
        error = "";
        if (!Guid.TryParse(id, out Guid guid))
        {
            error = "无效的效果 ID";
            return false;
        }
        return _rgb.DeleteUserEffect(guid, out error);
    }

    public int PreviewUserEffect(UserEffectView view, out string error) =>
        _rgb.PreviewUserEffect(UserEffectViewMapper.ToModel(view), out error);

    public void ReloadUserEffects() => _rgb.ReloadUserEffects();

    public void SelectUserEffect(string id)
    {
        if (Guid.TryParse(id, out Guid guid)) _rgb.SelectUserEffect(guid);
    }

    public void SelectUserEffectMode(int mode) => _rgb.SelectUserEffectMode(mode);

    /// <summary>保存并选中自定义效果：写 custom-effects.json、customMode/kbHidMode 与通道存档。</summary>
    public bool SaveAndSelectUserEffect(UserEffectView view, out int mode, out string error)
    {
        mode = -1;
        error = "";
        if (!_rgb.SaveUserEffect(UserEffectViewMapper.ToModel(view), out error)) return false;
        if (!Guid.TryParse(view.Id, out Guid id)) id = Guid.Empty;
        int slot = _rgb.CustomModeFor(id);
        if (slot < 0)
        {
            error = "保存后未找到该自定义效果";
            return false;
        }
        mode = slot;
        _rgb.SelectUserEffectMode(slot);
        _rgb.KbHidMode = slot;
        _rgb.SaveConfig();
        try
        {
            var savedChannel = WpfBackend.LoadLightChannelSettings("Keyboard/Ctrl", "hid:" + slot) with
            {
                Effect = "hid:" + slot,
                BrightnessPct = _rgb.Brightness,
                Light = WpfBackend.MapPercentToLevel(_rgb.Brightness)
            };
            WpfBackend.SaveLightChannelSettings("Keyboard/Ctrl", savedChannel);
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[light-cfg] 自定义效果存档失败：" + ex.GetType().Name);
        }
        return true;
    }

    public void StartMode(int mode, bool persist = false) => _rgb.StartMode(mode, persist);

    public void StopCurrentEffect() => _rgb.StopCurrentEffect();

    public bool ApplyBrightnessToDevice() => _rgb.ApplyBrightnessToDevice();

    public bool Connect() => _rgb.Connect();

    public bool ReInitCustomMode() => _rgb.ReInitCustomMode();

    public Task<bool> EnsureHidReadyAsync() => _rgb.EnsureHidReadyAsync();
}
