internal readonly record struct OverlayLayout(int X, int Y, int Width, int Height, int Row, int Header)
{
    internal static OverlayLayout Place(Rectangle screen, Rectangle client, uint dpi,
        int? xDip, int? yDip, int widthDip, int count, bool header)
    {
        int Pixels(int dip) => dip * (int)dpi / 96;
        int width = Math.Min(screen.Width, Pixels(widthDip));
        int rows = count + (header ? 1 : 0);
        int row = Math.Min(Math.Max(24, Pixels(28)), Math.Max(1, screen.Height / rows));
        int height = row * rows;
        return new(Math.Clamp(client.Left + (xDip is int x ? Pixels(x) : (client.Width - width) / 2), screen.Left, screen.Right - width),
            Math.Clamp(client.Top + (yDip is int y ? Pixels(y) : client.Height * 3 / 10), screen.Top, screen.Bottom - height),
            width, height, row, header ? row : 0);
    }
}
