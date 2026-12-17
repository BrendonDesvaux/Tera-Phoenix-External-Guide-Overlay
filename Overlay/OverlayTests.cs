internal static class OverlayTests
{
    internal static void Run()
    {
        var state = new AlertState();
        Check(!state.Visible && state.NextDue is null, "idle");
        state.Reset("session", 1);
        Check(state.Add("action0", "message", "  Out > In  ", 1000, 0), "initial alert");
        Check(!state.Add("action0", "message", "  Out > In  ", 1000, 0), "duplicate action");
        Check(state.Add("action1", "warning", "  Out > In  ", 2000, 0), "same text, next action");
        Check(state.Alerts.Count == 2 && state.Alerts[0].Text == "  Out > In  " && state.NextDue == 1000, "ordering");
        state.Expire(1000);
        Check(state.Alerts.Single().Id == "action1", "expiry");
        Check(!state.Add("stale", "message", "Expired", 999, 1000), "stale");
        state.Reset("session", 2);
        Check(!state.Visible, "zone reset");
        var unicode = string.Concat(Enumerable.Repeat("\u00C9vitez \u26A0\u2009\u2014\u2009\u5411\u53F3\uFF01", 100));
        Check(state.Add("unicode", "alert", unicode, 2000, 1000), "Unicode long message");
        Check(state.Alerts[0].Text == unicode, "unaltered original");
        for (int i = 0; i < 10; i++) state.Add("burst" + i, "message", "Alert " + i, 3000, 1000);
        Check(state.Alerts.Count == AlertState.MaxVisible, "bounded display");
        state.Reset(null, 0);
        Check(!state.Visible && state.NextDue is null, "disconnect cleanup");
        var second = new Rectangle(-1920, -180, 1920, 1080);
        var highDpi = OverlayLayout.Place(second, new Rectangle(-300,880,800,400), 144, 20, 20, 480, 5, true);
        Check(highDpi.Width == 720 && highDpi.Row == 42 && highDpi.Header == 42, "150% DPI");
        Check(highDpi.X + highDpi.Width <= second.Right && highDpi.Y + highDpi.Height <= second.Bottom,
            "secondary display clamps overlay");
        var resized = OverlayLayout.Place(new Rectangle(0, 0, 1280, 720), new Rectangle(0,0,1280,720), 96, 20, 20, 480, 2, false);
        Check(resized.Width == 480 && resized.Height == 56 && resized.Header == 0, "resolution and nonoverlapping rows");
        var centered = OverlayLayout.Place(new Rectangle(0,0,1920,1040),
            new Rectangle(0,0,1920,1080), 96, null, null, 480, 1, false);
        Check(centered.X == 720 && centered.Y == 324 && centered.Height == 28, "centered thirty percent down");
        state.Reset("navigation", 1, 9739);
        Check(state.Add("entry", "dungeon-present", "Dans le donjon", 4000, 0), "first topology notification");
        Check(state.Add("boss", "warning", "Danger", 3000, 10), "boss alert");
        Check(state.Alerts.Count == 1 && state.Alerts[0].Id == "boss", "boss supersedes entry");
        Check(!state.Add("late-entry", "dungeon-enter", "Entered", 4000, 10), "entry cannot cover boss");
        state.Reset("navigation", 2);
        Check(!state.Visible, "reset clears both priorities");
        Console.WriteLine("PASS alert state: order, expiry, Unicode, duplicate, cap and reset");
    }

    internal static void Protocol()
    {
        static byte[] Frame(object body) => System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(body);
        var protocol = new OverlayProtocol();
        var reset = protocol.Accept(Frame(new { v = 1, type = "reset", streamId = "fixture",
            seq = 1, sessionId = "a", zoneEpoch = 1, areaId = 9739, reason = "initial" }));
        var alert = protocol.Accept(Frame(new { v = 1, type = "alert", streamId = "fixture",
            seq = 2, sessionId = "a", zoneEpoch = 1, areaId = 9739,
            id = "a0", actionId = "0", phase = 0, category = "message", text = "Out > In",
            createdUtcMs = 1000, expiresUtcMs = 4000 }));
        Check(alert.Phase == 0, "phase contract");
        bool failed = false;
        try { protocol.Accept(Frame(new { v = 1, type = "reset", streamId = "fixture",
            seq = 4, sessionId = "a", zoneEpoch = 2, areaId = 9739, reason = "zone" })); }
        catch (System.IO.InvalidDataException) { failed = true; }
        Check(failed, "sequence gap");
        int wakeups = 0;
        var inbox = new UiInbox(() => wakeups++, 2);
        Check(inbox.Offer(reset) && inbox.Offer(alert), "initial notifications");
        Check(!inbox.Offer(alert) && inbox.Drain().Single().Type == "clear" && wakeups == 1, "overflow clears once");
        Check(!inbox.Offer(alert), "blocked until reset");
        Check(inbox.Offer(reset) && inbox.Drain().Single().Type == "reset", "recover by reset");
        Console.WriteLine("PASS overlay protocol sequence and bounded UI mailbox");
    }

    internal static void Window()
    {
        using var window = new OverlayWindow(0, 20, 20, 420);
        using var loop = new ApplicationContext();
        Check(!window.Visible && window.Draws == 0, "window initially hidden");
        var foreground = GetForegroundWindow();
        window.State.Reset("fixture", 1, 9739);
        long deadline = window.Now + 250;
        window.State.Add("phase0", "message", "Out > In", deadline, window.Now);
        window.State.Add("unicode", "warning", string.Concat(Enumerable.Repeat("\u26A0 \u5411\u53F3 ", 60)),
            deadline, window.Now);
        window.Draw();
        Check(window.Visible && window.Draws == 1, "layered presentation");
        Check(GetForegroundWindow() == foreground, "presentation preserves foreground");
        int styles = GetWindowLong(window.Handle, -20);
        Check((styles & 0x08080020) == 0x08080020, "layered, transparent, noactivate styles");
        using var stop = new System.Windows.Forms.Timer { Interval = 500 };
        stop.Tick += (_, _) => { stop.Stop(); loop.ExitThread(); };
        stop.Start();
        Application.Run(loop);
        Check(!window.Visible && window.Draws == 1, "expiry hides without redraw");
        Console.WriteLine("PASS Win32 layered present, foreground unchanged, expiration hides window");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetWindowLong(nint hwnd, int index);

    internal static void Check(bool success, string name)
    {
        if (!success) throw new InvalidOperationException(name);
    }
}
