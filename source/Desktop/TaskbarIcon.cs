using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MROToolkit.Desktop;

internal static class TaskbarIcon
{
    internal const string AppUserModelId = "MROToolkit.Desktop";
    internal static string AppearanceKey { get; private set; } = "";
    internal static ImageSource Image { get; private set; } = null!;
    internal static byte[] IconBytes { get; private set; } = Array.Empty<byte>();

    internal static bool Refresh(bool dark)
    {
        bool tinted = AppTheme.IconMode != "default";
        Color color = tinted ? AppTheme.CurrentIconColor : default;
        string key = tinted
            ? $"mark-color-{color.R:X2}{color.G:X2}{color.B:X2}"
            : dark ? "mark-dark" : "mark-light";
        if (key == AppearanceKey) return false;

        byte[] bytes;
        if (tinted)
        {
            bytes = RenderIcon(AppTheme.BuildAccentIcon(color));
        }
        else
        {
            using Stream source = Application.GetResourceStream(new Uri(
                $"pack://application:,,,/MROToolkit;component/Assets/{key}.ico"))!.Stream;
            using MemoryStream data = new();
            source.CopyTo(data);
            bytes = data.ToArray();
        }
        using MemoryStream stream = new(bytes);
        BitmapFrame image = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        image.Freeze();
        Image = image;
        IconBytes = bytes;
        AppearanceKey = key;
        return true;
    }

    private static byte[] RenderIcon(ImageSource image)
    {
        int[] sizes = { 16, 32, 48, 64, 128, 256 };
        List<byte[]> frames = new();
        foreach (int size in sizes)
        {
            DrawingVisual visual = new();
            using (DrawingContext drawing = visual.RenderOpen())
            {
                drawing.DrawImage(image, new Rect(0, 0, size, size));
            }
            RenderTargetBitmap bitmap = new(size, size, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            PngBitmapEncoder encoder = new();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using MemoryStream png = new();
            encoder.Save(png);
            frames.Add(png.ToArray());
        }
        using MemoryStream result = new();
        using BinaryWriter writer = new(result);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            writer.Write((byte)(sizes[i] % 256));
            writer.Write((byte)(sizes[i] % 256));
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(frames[i].Length);
            writer.Write(offset);
            offset += frames[i].Length;
        }
        foreach (byte[] frame in frames) writer.Write(frame);
        return result.ToArray();
    }

    internal static void Update(Window window, bool dark)
    {
        Refresh(dark);
        window.Icon = Image;
    }

    internal static void InitProcessIdentity()
    {
        try
        {
            SetCurrentProcessExplicitAppUserModelID(AppUserModelId);
        }
        catch
        {
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appUserModelId);
}
