using System.Runtime.InteropServices;
using System.Text.Json;

internal static class VisibilityProbe
{
    private static readonly string? Mode = Environment.GetEnvironmentVariable("PHOENIX_VISIBILITY_FIXTURE");
    internal static readonly bool Enabled = Mode is "contrast" or "normal";
    internal static readonly bool Contrast = Mode == "contrast";

    internal static void Record(nint hwnd, nint target, Rectangle intended, Rectangle monitor, uint dpi, object alpha)
    {
        if (!Enabled) return;
        GetWindowRect(hwnd, out Rect actual);
        GetWindowRect(target, out Rect client);
        _ = GetWindowThreadProcessId(target, out uint pid);
        int rank = Rank(hwnd), targetRank = Rank(target);
        var foreground = GetForegroundWindow();
        int? pixel = null;
        try
        {
            using var image = new Bitmap(1, 1);
            using var graphics = Graphics.FromImage(image);
            graphics.CopyFromScreen(intended.Right - 4, intended.Bottom - 4, 0, 0, new Size(1, 1));
            pixel = image.GetPixel(0, 0).ToArgb();
        }
        catch (System.ComponentModel.Win32Exception) { }
        Console.WriteLine(JsonSerializer.Serialize(new { diagnostic = "presentation", hwnd = (long)hwnd,
            target = (long)target, pid, styles = GetWindowLong(hwnd, -20).ToString("X8"),
            visible = IsWindowVisible(hwnd), rank, targetRank, foreground = (long)foreground,
            bounds = actual, targetBounds = client, intended, monitor, dpi, alpha, updateLayeredWindow = true,
            pixel = pixel?.ToString("X8") }, new JsonSerializerOptions { IncludeFields = true }));
    }

    internal static void Gate(nint hwnd, nint target, nint foreground, bool hasAlerts, bool iconic, bool targetVisible)
    {
        GetWindowThreadProcessId(target, out uint targetPid);
        GetWindowThreadProcessId(foreground, out uint foregroundPid);
        Console.WriteLine(JsonSerializer.Serialize(new { diagnostic = "gate", hwnd = (long)hwnd,
            target = (long)target, targetPid, foreground = (long)foreground, foregroundPid, hasAlerts, iconic, targetVisible }));
    }

    private static int Rank(nint window)
    {
        int position = 0;
        for (nint w = GetTopWindow(0); w != 0 && position < 10000; w = GetWindow(w, 2), position++)
            if (w == window) return position;
        return -1;
    }

    [StructLayout(LayoutKind.Sequential)] internal struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint w, out Rect rect);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint w, out uint pid);
    [DllImport("user32.dll")] private static extern int GetWindowLong(nint w, int index);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint w);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetTopWindow(nint w);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint w, uint command);
}
