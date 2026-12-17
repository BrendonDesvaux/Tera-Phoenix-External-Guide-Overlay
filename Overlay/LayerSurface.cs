using System.ComponentModel;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

internal sealed class LayerSurface : IDisposable
{
    private nint dc, dib, original;
    private Bitmap? bitmap;
    internal Graphics? Graphics { get; private set; }

    internal void Resize(int width, int height)
    {
        if (bitmap?.Width == width && bitmap.Height == height) return;
        Dispose();
        try
        {
            dc = CreateCompatibleDC(0);
            if (dc == 0) throw new Win32Exception();
            var info = new Info { Size = 40, Width = width, Height = -height, Planes = 1, Bits = 32 };
            dib = CreateDIBSection(dc, ref info, 0, out nint pixels, 0, 0);
            if (dib == 0) throw new Win32Exception();
            original = SelectObject(dc, dib);
            if (original == 0 || original == -1) throw new Win32Exception();
            bitmap = new Bitmap(width, height, width * 4, PixelFormat.Format32bppPArgb, pixels);
            Graphics = Graphics.FromImage(bitmap);
            Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        }
        catch { Dispose(); throw; }
    }

    internal void Present(nint handle, int x, int y)
    {
        var location = new Point(x, y);
        var source = Point.Empty;
        var size = new Size(bitmap!.Width, bitmap.Height);
        var blend = new Blend { ConstantAlpha = 255, AlphaFormat = 1 };
        Graphics!.Flush();
        if (!UpdateLayeredWindow(handle, 0, ref location, ref size, dc, ref source, 0, ref blend, 2))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    internal object InspectAlpha()
    {
        int min = 255, max = 0, nonTransparent = 0;
        for (int y = 0; y < bitmap!.Height; y++)
            for (int x = 0; x < bitmap.Width; x++)
            {
                int alpha = bitmap.GetPixel(x, y).A;
                min = Math.Min(min, alpha); max = Math.Max(max, alpha);
                if (alpha != 0) nonTransparent++;
            }
        return new { bitmap.Width, bitmap.Height, min, max, nonTransparent };
    }

    public void Dispose()
    {
        Graphics?.Dispose();
        Graphics = null;
        bitmap?.Dispose();
        bitmap = null;
        if (original != 0 && original != -1) SelectObject(dc, original);
        if (dib != 0) DeleteObject(dib);
        if (dc != 0) DeleteDC(dc);
        dc = dib = original = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Info
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, SizeImage;
        public int Xppm, Yppm;
        public uint Used, Important;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Blend
    {
        public byte Operation, Flags, ConstantAlpha, AlphaFormat;
    }

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateDIBSection(nint dc, ref Info info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(nint hwnd, nint dst, ref Point location, ref Size size,
        nint source, ref Point origin, uint colorKey, ref Blend blend, uint flags);
}
