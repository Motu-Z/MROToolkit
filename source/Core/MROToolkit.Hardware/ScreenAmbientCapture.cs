using System;
using System.Runtime.InteropServices;

namespace MROToolkit.Hardware;

/// <summary>屏幕取色：96×54 缩略 GDI 抓屏缓冲。</summary>
internal sealed class ScreenAmbientCapture : IDisposable
{
	internal const int Width = 96;
	internal const int Height = 54;

	private const int SrcCopy = 0x00CC0020;
	private const int CaptureBlt = 0x40000000;
	private const int Halftone = 4;
	private const int DesktopHorzRes = 118;
	private const int DesktopVertRes = 119;

	private readonly IntPtr _screen;
	private readonly IntPtr _memory;
	private readonly IntPtr _bitmap;
	private readonly IntPtr _oldBitmap;
	private readonly IntPtr _pixels;
	private bool _disposed;

	internal bool Ready => _pixels != IntPtr.Zero;

	internal ScreenAmbientCapture()
	{
		_screen = GetDC(IntPtr.Zero);
		_memory = _screen != IntPtr.Zero ? CreateCompatibleDC(_screen) : IntPtr.Zero;
		if (_memory != IntPtr.Zero)
		{
			var info = new BitmapInfo
			{
				Header = new BitmapInfoHeader
				{
					Size = Marshal.SizeOf<BitmapInfoHeader>(),
					Width = Width,
					Height = -Height,
					Planes = 1,
					BitCount = 32,
					Compression = 0
				}
			};
			_bitmap = CreateDIBSection(_memory, ref info, 0, out _pixels, IntPtr.Zero, 0);
			if (_bitmap != IntPtr.Zero)
			{
				_oldBitmap = SelectObject(_memory, _bitmap);
				SetStretchBltMode(_memory, Halftone);
				SetBrushOrgEx(_memory, 0, 0, IntPtr.Zero);
			}
		}
	}

	internal bool Capture()
	{
		if (!Ready) return false;
		int width = GetDeviceCaps(_screen, DesktopHorzRes);
		int height = GetDeviceCaps(_screen, DesktopVertRes);
		if (width <= 0) width = GetSystemMetrics(0);
		if (height <= 0) height = GetSystemMetrics(1);
		if (width <= 0 || height <= 0) return false;
		return StretchBlt(_memory, 0, 0, Width, Height, _screen, 0, 0, width, height, SrcCopy | CaptureBlt);
	}

	internal void Sample(int x, int y, out byte b, out byte g, out byte r)
	{
		int offset = (y * Width + x) * 4;
		b = Marshal.ReadByte(_pixels, offset);
		g = Marshal.ReadByte(_pixels, offset + 1);
		r = Marshal.ReadByte(_pixels, offset + 2);
	}

	public void Dispose()
	{
		if (_disposed) return;
		_disposed = true;
		if (_bitmap != IntPtr.Zero)
		{
			if (_oldBitmap != IntPtr.Zero && _memory != IntPtr.Zero) SelectObject(_memory, _oldBitmap);
			DeleteObject(_bitmap);
		}
		if (_memory != IntPtr.Zero) DeleteDC(_memory);
		if (_screen != IntPtr.Zero) ReleaseDC(IntPtr.Zero, _screen);
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct BitmapInfoHeader
	{
		internal int Size;
		internal int Width;
		internal int Height;
		internal short Planes;
		internal short BitCount;
		internal int Compression;
		internal int SizeImage;
		internal int XPelsPerMeter;
		internal int YPelsPerMeter;
		internal int ClrUsed;
		internal int ClrImportant;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct BitmapInfo
	{
		internal BitmapInfoHeader Header;
		internal int Colors;
	}

	[DllImport("user32.dll")]
	private static extern IntPtr GetDC(IntPtr hwnd);

	[DllImport("user32.dll")]
	private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

	[DllImport("user32.dll")]
	private static extern int GetSystemMetrics(int index);

	[DllImport("gdi32.dll")]
	private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

	[DllImport("gdi32.dll")]
	private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BitmapInfo info, int usage,
		out IntPtr bits, IntPtr section, int offset);

	[DllImport("gdi32.dll")]
	private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

	[DllImport("gdi32.dll")]
	private static extern bool DeleteObject(IntPtr obj);

	[DllImport("gdi32.dll")]
	private static extern bool DeleteDC(IntPtr hdc);

	[DllImport("gdi32.dll")]
	private static extern int SetStretchBltMode(IntPtr hdc, int mode);

	[DllImport("gdi32.dll")]
	private static extern bool SetBrushOrgEx(IntPtr hdc, int x, int y, IntPtr point);

	[DllImport("gdi32.dll")]
	private static extern bool StretchBlt(IntPtr dst, int xDest, int yDest, int width, int height,
		IntPtr src, int xSrc, int ySrc, int srcWidth, int srcHeight, int rop);

	[DllImport("gdi32.dll")]
	private static extern int GetDeviceCaps(IntPtr hdc, int index);
}
