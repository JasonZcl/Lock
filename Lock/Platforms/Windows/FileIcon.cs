using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Lock.Platforms.Windows;

/// <summary>Render a shell icon into a top-down premultiplied BGRA buffer, releasing all GDI handles.</summary>
[SupportedOSPlatform("windows")]
internal static class FileIcon
{
    public const int Size = 32;

    public static byte[]? Read(string path)
    {
        if (!File.Exists(path)) return null;
        var count = ExtractIconExW(path, 0, out var icon, 0, 1);
        if (count != 1 || icon == 0) return null;
        nint dc = 0, bitmap = 0, old = 0;
        try
        {
            dc = CreateCompatibleDC(0);
            if (dc == 0) return null;
            var info = new BitmapHeader { Length = 40, Width = Size, Height = -Size, Planes = 1, Bits = 32 };
            bitmap = CreateDIBSection(dc, ref info, 0, out var pointer, 0, 0);
            if (bitmap == 0 || pointer == 0) return null;
            old = SelectObject(dc, bitmap);
            if (old == 0) return null;
            var pixels = new byte[Size * Size * 4];
            Marshal.Copy(pixels, 0, pointer, pixels.Length);
            if (!DrawIconEx(dc, 0, 0, icon, Size, Size, 0, 0, 3)) return null;
            GdiFlush();
            Marshal.Copy(pointer, pixels, 0, pixels.Length);
            for (var i = 3; i < pixels.Length; i += 4)
                if (pixels[i] != 0) return pixels;
            return null;
        }
        finally
        {
            if (old != 0) SelectObject(dc, old);
            if (bitmap != 0) DeleteObject(bitmap);
            if (dc != 0) DeleteDC(dc);
            DestroyIcon(icon);
        }
    }

    [StructLayout(LayoutKind.Sequential, Size = 40)]
    private struct BitmapHeader
    {
        public uint Length;
        public int Width, Height;
        public ushort Planes, Bits;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint ExtractIconExW(string file, int index, out nint large, nint small, uint count);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(nint dc, int x, int y, nint icon,
        int cx, int cy, uint step, nint background, uint flags);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapHeader header,
        uint usage, out nint data, nint section, uint offset);
}
