using System.Diagnostics;
using System.Runtime.InteropServices;

internal sealed class OverlayWindow : Form
{
    private const int ExTopmost = 0x8;
    private const uint KeepGeometryAndFocus = 0x0001 | 0x0002 | 0x0010;
    private const uint KeepOwnerOrderAndSkipChanging = 0x0200 | 0x0400;
    private static readonly nint TopmostWindow = new(-1);
    private readonly LayerSurface surface = new();
    private readonly System.Windows.Forms.Timer expiry = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly AlertState state = new();
    private readonly nint target;
    private readonly uint targetPid;
    private readonly int? offsetX, offsetY;
    private readonly int widthDip;
    private readonly WinEvent callback;
    private readonly List<nint> hooks = new();
    private readonly StringFormat textFormat = new() { Trimming = StringTrimming.EllipsisCharacter,
        Alignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
    private readonly SolidBrush shadow = new(Color.FromArgb(225, 0, 0, 0));
    private Font? font;
    private uint fontDpi;
    private long draws;
    private bool posted;
    internal long Now => clock.ElapsedMilliseconds;
    internal AlertState State => state;
    internal long Draws => draws;
    internal long ExpiryWakes { get; private set; }

    internal OverlayWindow(nint target, int? offsetX, int? offsetY, int widthDip)
    {
        this.target = target;
        this.offsetX = offsetX;
        this.offsetY = offsetY;
        this.widthDip = widthDip;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        ShowIcon = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        expiry.Tick += (_, _) => { ExpiryWakes++; expiry.Stop(); if (state.Expire(Now)) Draw(); else Arm(); };
        callback = OnWinEvent;
        _ = Handle;
        if (target != 0)
        {
            AddHook(3, 3);       // foreground, any process
            AddHook(0x16, 0x17); // minimize/restore
            GetWindowThreadProcessId(target, out targetPid);
            AddHook(0x800B, 0x800B, 0, targetPid);
        }
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80000 | 0x20 | 0x08000000 | 0x80 | ExTopmost; // layered, transparent, noactivate, toolwindow
            return cp;
        }
    }

    internal void Draw()
    {
        Arm();
        nint foreground = target == 0 ? 0 : GetForegroundWindow();
        bool inGame = target == 0 || IsGameWindow(foreground);
        if (!state.Visible || !inGame || foreground != 0 && (IsIconic(foreground) || !IsWindowVisible(foreground)))
        {
            if (VisibilityProbe.Enabled)
                VisibilityProbe.Gate(Handle,target,foreground,state.Visible,
                    foreground != 0 && IsIconic(foreground),foreground != 0 && IsWindowVisible(foreground));
            if (Visible) Hide();
            return;
        }
        Rectangle area = target == 0 ? Screen.PrimaryScreen!.WorkingArea : Screen.FromHandle(foreground).WorkingArea;
        Rectangle client = area;
        var origin = Point.Empty;
        if (target != 0 && GetClientRect(foreground, out var rect) && ClientToScreen(foreground, ref origin))
            client = new Rectangle(origin.X, origin.Y, rect.Right - rect.Left, rect.Bottom - rect.Top);
        uint dpi = GetDpiForWindow(target == 0 ? Handle : foreground);
        if (dpi == 0) dpi = 96;
        if (fontDpi != dpi)
        {
            font?.Dispose();
            font = new Font("Segoe UI", 21 * dpi / 96f, FontStyle.Bold, GraphicsUnit.Pixel);
            fontDpi = dpi;
        }
        bool navigation = state.Alerts[0].Category is "dungeon-enter" or "dungeon-present";
        int displayWidth = navigation ? Math.Min(widthDip, 360) : widthDip;
        var layout = OverlayLayout.Place(area, client, dpi,
            navigation ? Math.Max(0, client.Width * 96 / (int)dpi - displayWidth - 20) : offsetX,
            navigation ? 20 : offsetY, displayWidth, state.Alerts.Count, navigation);
        var (x, y, width, height, row, _) = layout;
        surface.Resize(width, height);
        var g = surface.Graphics!;
        g.Clear(Color.Transparent);

        if (navigation)
        {
            float scale = dpi / 96f;
            using var background = new SolidBrush(Color.FromArgb(240, 19, 26, 39));
            using var accent = new SolidBrush(Color.FromArgb(110, 228, 194));
            using var muted = new SolidBrush(Color.FromArgb(194, 208, 226));
            using var titleFont = new Font("Segoe UI", 16 * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            using var detailFont = new Font("Segoe UI", 13 * scale, GraphicsUnit.Pixel);
            using var format = new StringFormat(textFormat) {
                Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center
            };
            g.FillRectangle(background, 0, 0, width, height);
            g.FillRectangle(accent, 0, 0, 3 * scale, height);
            var lines = state.Alerts[0].Text.Split('\n', 2);
            var first = new RectangleF(13 * scale, 3 * scale, Math.Max(1, width - 26 * scale), row);
            g.DrawString(lines[0], titleFont, Brushes.White, first, format);
            if (lines.Length == 2)
            {
                first.Offset(0, row - 5 * scale);
                g.DrawString(lines[1], detailFont, muted, first, format);
            }
        }
        if (VisibilityProbe.Contrast) g.FillRectangle(Brushes.Magenta, 0, 0, width, height);
        for (int i = 0; !navigation && i < state.Alerts.Count; i++)
        {
            var alert = state.Alerts[i];
            var brush = alert.Category switch {
                "message" => Brushes.LightGreen, "alert" => Brushes.Salmon,
                "warning" => Brushes.LightSkyBlue, _ => Brushes.White
            };
            DrawLabel(alert.Text, brush, i * row);
        }

        void DrawLabel(string label, Brush brush, int top)
        {
            var box = new RectangleF(9, top + 1, width - 18, row - 1);
            if (!VisibilityProbe.Contrast)
            {
                var shade = box;
                shade.Offset(1, Math.Max(1, 2 * dpi / 96));
                g.DrawString(label, font!, shadow, shade, textFormat);
            }
            g.DrawString(label, font!, VisibilityProbe.Contrast ? Brushes.Black : brush, box, textFormat);
        }
        surface.Present(Handle, x, y);
        draws++;
        if (!Visible) Show();
        if (!SetWindowPos(Handle, TopmostWindow, 0, 0, 0, 0, KeepGeometryAndFocus | KeepOwnerOrderAndSkipChanging))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        if (VisibilityProbe.Enabled)
        {
            var alpha = surface.InspectAlpha();
            BeginInvoke(() => VisibilityProbe.Record(Handle, foreground, new Rectangle(x,y,width,height), area, dpi, alpha));
        }
    }

    private bool IsGameWindow(nint hwnd)
    {
        if (hwnd == 0) return false;
        GetWindowThreadProcessId(hwnd, out uint pid);
        return targetPid != 0 && pid == targetPid;
    }
    private void AddHook(uint first, uint last, uint thread = 0, uint pid = 0)
    {
        nint hook = SetWinEventHook(first, last, 0, callback, pid, thread, 0);
        if (hook != 0) hooks.Add(hook);
    }

    private void OnWinEvent(nint hook, uint type, nint hwnd, int obj, int child, uint thread, uint time)
    {
        if (IsDisposed || posted || !state.Visible || type != 3 && (!IsGameWindow(hwnd) || obj != 0 || child != 0)) return;
        posted = true;
        BeginInvoke(() => { posted = false; if (!IsDisposed) Draw(); });
    }

    protected override void WndProc(ref Message message)
    {
        base.WndProc(ref message);
        if ((message.Msg is 0x007e or 0x02e0) && IsHandleCreated && state.Visible && !posted)
        {
            posted = true;
            BeginInvoke(() => { posted = false; if (!IsDisposed) Draw(); });
        }
    }

    private void Arm()
    {
        expiry.Stop();
        if (state.NextDue is not long due) return;
        expiry.Interval = (int)Math.Clamp(due - Now, 1, int.MaxValue);
        expiry.Start();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var hook in hooks) UnhookWinEvent(hook);
            hooks.Clear();
            expiry.Dispose();
            surface.Dispose();
            font?.Dispose();
            textFormat.Dispose();
            shadow.Dispose();
        }
        base.Dispose(disposing);
    }

    private delegate void WinEvent(nint hook, uint type, nint hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint min, uint max, nint dll, WinEvent callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint hwnd, ref Point point);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd, out VisibilityProbe.Rect rect);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
}
