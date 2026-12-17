using System.IO.Pipes;
using System.Diagnostics;
using System.Text.Json;

internal sealed class Dashboard : Form
{
    private readonly Label status = new() { AutoSize = true, MaximumSize = new(420, 0) };
    private readonly Label zone = new() { AutoSize = true, MaximumSize = new(420, 0) };
    private readonly Button start = new() { Text = "Start Guide", AutoSize = true };
    private readonly Button stop = new() { Text = "Stop Guide", AutoSize = true, Enabled = false };
    private readonly ComboBox locale = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Queue<string> log = new();
    private readonly string config = Path.Combine(Program.Data, "settings.json");
    private CancellationTokenSource? active;
    private Task? run;
    private bool testing;
    private CancellationTokenSource? zonePreview;
    private int? lastArea;

    private readonly NotifyIcon tray = new() { Text = "ILMAGUIDE" };
    private readonly ContextMenuStrip trayMenu = new();
    private readonly string? trialReport;
    internal Dashboard(string? trialReport)
    {
        this.trialReport = trialReport;
        Text = "ILMAGUIDE · 0.1.7-beta";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = true;
        ClientSize = new(660, 426);
        MinimumSize = new(625, 426);
        Padding = new(1);
        BackColor = Color.FromArgb(12, 16, 23);
        ForeColor = Color.FromArgb(237, 241, 245);
        Font = new Font("Segoe UI", 10);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;

        var muted = Color.FromArgb(163, 183, 199);
        var gold = Color.FromArgb(222, 187, 129);
        var teal = Color.FromArgb(114, 226, 209);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(24),
            ColumnCount = 1, RowCount = 3 };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.Absolute, 90));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.Absolute, 134));
        Controls.Add(layout);

        var header = new Panel { Dock = DockStyle.Fill, Margin = new(0, 0, 0, 14), BackColor = BackColor };
        header.Paint += (_, e) =>
        {
            var bounds = header.ClientRectangle;
            if (bounds.Width < 2 || bounds.Height < 2) return;
            using var brush = new System.Drawing.Drawing2D.LinearGradientBrush(bounds,
                Color.FromArgb(17, 29, 42), Color.FromArgb(23, 58, 65), 0f);
            e.Graphics.FillRectangle(brush, bounds);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            int edge = bounds.Right - 130;
            using var pen = new Pen(gold, 1f);
            for (int size = 14; size <= 30; size += 8)
                e.Graphics.DrawPolygon(pen, new Point[] { new(edge, 36 - size), new(edge + size, 36),
                    new(edge, 36 + size), new(edge - size, 36) });
            e.Graphics.DrawLine(pen, 0, bounds.Bottom - 1, bounds.Right, bounds.Bottom - 1);
        };
        var wordmark = new Label { Text = "ILMAGUIDE", AutoSize = true, BackColor = Color.Transparent,
            ForeColor = gold, Font = new Font("Georgia", 23, FontStyle.Bold), Location = new(17, 11) };
        header.Controls.Add(wordmark);

        var captionButtons = new FlowLayoutPanel { Dock = DockStyle.Right, Width = 84,
            FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Padding = new(0, 5, 5, 0),
            BackColor = Color.Transparent };
        captionButtons.Controls.Add(CaptionButton("\u00d7", "Close", (_, _) => Close()));
        captionButtons.Controls.Add(CaptionButton("\u2212", "Minimize to notification area", (_, _) => MinimizeToTray()));
        header.Controls.Add(captionButtons);
        header.MouseDown += DragCaption;
        wordmark.MouseDown += DragCaption;

        Button CaptionButton(string glyph, string name, EventHandler click)
        {
            var button = new Button { Text = glyph, AccessibleName = name, Width = 36, Height = 32,
                Margin = new(2, 0, 0, 0), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(22, 38, 48),
                ForeColor = gold, UseVisualStyleBackColor = false };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(40, 61, 70);
            button.Click += click;
            return button;
        }
        layout.Controls.Add(header, 0, 0);

        var card = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4,
            BackColor = Color.FromArgb(22, 32, 43), Padding = new(18, 12, 18, 10), Margin = new(0, 0, 0, 14) };
        card.RowStyles.Add(new(SizeType.AutoSize));
        card.RowStyles.Add(new(SizeType.AutoSize));
        card.RowStyles.Add(new(SizeType.Percent, 100));
        card.RowStyles.Add(new(SizeType.AutoSize));
        card.Controls.Add(new Label { Text = "DUNGEON", ForeColor = gold, AutoSize = true }, 0, 0);
        zone.Font = new Font("Segoe UI Semibold", 18);
        zone.MaximumSize = Size.Empty;
        zone.Dock = DockStyle.Fill;
        card.Controls.Add(zone, 0, 1);
        status.ForeColor = muted;
        status.MaximumSize = Size.Empty;
        status.Dock = DockStyle.Fill;
        card.Controls.Add(status, 0, 2);
        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        actions.Controls.Add(start);
        actions.Controls.Add(stop);
        card.Controls.Add(actions, 0, 3);
        layout.Controls.Add(card, 0, 1);

        var tools = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        tools.ColumnStyles.Add(new(SizeType.Percent, 48));
        tools.ColumnStyles.Add(new(SizeType.Percent, 52));
        var settings = Section("Dungeon names");
        var tests = Section("Display tests");
        tools.Controls.Add(settings, 0, 0);
        tools.Controls.Add(tests, 1, 0);
        layout.Controls.Add(tools, 0, 2);
        locale.Items.AddRange(Settings.Locales);
        locale.SelectedItem = Settings.Load(config).Locale;
        locale.FlatStyle = FlatStyle.Flat;
        locale.BackColor = Color.FromArgb(31, 44, 58);
        locale.ForeColor = ForeColor;
        settings.Controls.Add(locale);
        var export = new Button { Text = "Export diagnostics" };
        settings.Controls.Add(export);
        export.Click += (_, _) => Export();
        var entryTest = new Button { Text = "Test dungeon banner" };
        var centerTest = new Button { Text = "Test combat alert" };
        tests.Controls.Add(entryTest);
        tests.Controls.Add(centerTest);

        foreach (var button in new[] { start, stop, export, entryTest, centerTest })
        {
            button.AutoSize = true;
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderColor = Color.FromArgb(66, 87, 105);
            button.BackColor = Color.FromArgb(31, 44, 58);
            button.UseVisualStyleBackColor = false;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(42, 63, 77);
            button.Padding = new(9, 3, 9, 3);
            button.Margin = new(0, 3, 8, 3);
        }
        start.ForeColor = teal;
        start.BackColor = Color.FromArgb(23, 58, 58);
        start.FlatAppearance.BorderColor = Color.FromArgb(64, 144, 136);

        FlowLayoutPanel Section(string title)
        {
            var section = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
                WrapContents = false, Padding = new(13, 9, 13, 9), Margin = new(0, 0, 8, 0),
                BackColor = Color.FromArgb(18, 26, 36) };
            section.Controls.Add(new Label { Text = title, AutoSize = true, ForeColor = gold, Margin = new(0, 0, 0, 4) });
            return section;
        }
        entryTest.Click += async (_, _) => await Preview(true);
        centerTest.Click += async (_, _) => await Preview(false);
        start.Click += (_, _) => StartSession();
        stop.Click += (_, _) => active?.Cancel();
        Shown += (_, _) => StartSession();
        FormClosing += HandleClosing;
        status.Text = "Ready.";
        trayMenu.Items.Add("Open ILMAGUIDE", null, (_, _) => RestoreFromTray());
        trayMenu.Items.Add("Exit", null, (_, _) => Close());
        tray.ContextMenuStrip = trayMenu;
        tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) RestoreFromTray();
        };
        Disposed += (_, _) =>
        {
            tray.Dispose();
            trayMenu.Dispose();
        };
    }

    private void MinimizeToTray()
    {
        tray.Icon = Icon ?? SystemIcons.Application;
        tray.Visible = true;
        Hide();
    }

    private void RestoreFromTray()
    {
        WindowState = FormWindowState.Normal;
        Show();
        BringToFront();
        Activate();
        tray.Visible = false;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var edge = new Pen(Color.FromArgb(132, 108, 72));
        e.Graphics.DrawRectangle(edge, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
    }

    protected override void WndProc(ref Message message)
    {
        base.WndProc(ref message);
        if (message.Msg != 0x84 || message.Result.ToInt64() != 1) return;
        long coordinates = message.LParam.ToInt64();
        var point = PointToClient(new Point(unchecked((short)coordinates), unchecked((short)(coordinates >> 16))));
        const int grip = 6;
        int horizontal = point.X < grip ? 10 : point.X >= ClientSize.Width - grip ? 11 : 0;
        int vertical = point.Y < grip ? 12 : point.Y >= ClientSize.Height - grip ? 15 : 0;
        if (horizontal != 0 && vertical != 0) message.Result = vertical + (horizontal == 10 ? 1 : 2);
        else if (horizontal != 0 || vertical != 0) message.Result = horizontal + vertical;
    }

    private void DragCaption(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        ReleaseCapture();
        SendMessage(Handle, 0xa1, 2, 0);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint SendMessage(nint hwnd, uint message, nint wParam, nint lParam);

    private async Task Preview(bool entry, string? liveText = null, CancellationToken cancellation = default)
    {
        if (testing && liveText == null) return;
        var target = FindTeraWindow();
        if (target == 0)
        {
            if (liveText == null) MessageBox.Show(this, "Open TERA to test the overlay.");
            return;
        }

        if (liveText == null) testing = true;
        string key = "test-" + Guid.NewGuid().ToString("N");
        string stopName = @"Local\" + key;
        using var stopSignal = new EventWaitHandle(false, EventResetMode.ManualReset, stopName);
        Process? overlay = null;
        try
        {
            overlay = Program.Start("Overlay.exe", ["--pipe", key, "--stop", stopName,
                "--target", target.ToString("X")], line => NoteJson(line, "Draws"));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var pipe = new NamedPipeClientStream(".", key, PipeDirection.Out, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(timeout.Token);
            if (liveText == null)
            {
                MinimizeToTray();
                await Task.Delay(TimeSpan.FromSeconds(3), timeout.Token);
            }
            using var writer = new StreamWriter(pipe, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
            await writer.WriteLineAsync(JsonSerializer.Serialize(new { v = 1, type = "reset", streamId = key,
                seq = 1, sessionId = key, zoneEpoch = 1, areaId = 9935, reason = "initial" }));
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await writer.WriteLineAsync(JsonSerializer.Serialize(new { v = 1, type = "alert", streamId = key,
                seq = 2, sessionId = key, zoneEpoch = 1, areaId = 9935, id = key,
                category = entry ? "dungeon-present" : "warning",
                text = liveText ?? (entry ? "TEST \u00b7 Zone loaded\nGuide loaded" : "TEST \u00b7 In + Wave"),
                createdUtcMs = now, expiresUtcMs = now + 8000 }));
            await Task.Delay(TimeSpan.FromMilliseconds(8200), timeout.Token);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (!IsDisposed) Record("overlay-test " + ex.GetType().Name);
        }
        finally
        {
            stopSignal.Set();
            if (overlay != null) await CloseChild(overlay);
            if (liveText == null) testing = false;
        }
    }

    private void StartSession()
    {
        if (active != null) return;
        active = new CancellationTokenSource();
        start.Enabled = locale.Enabled = false;
        stop.Enabled = true;
        zone.Text = "";
        run = Run(active);
    }

    internal static bool WaitingForMirror(bool listening, bool gameReady) => !listening || !gameReady;

    private async Task Run(CancellationTokenSource session)
    {
        var cancel = session.Token;
        string key = "hsdn-" + Guid.NewGuid().ToString("N");
        using var acquireStop = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\" + key + "-capture");
        using var overlayStop = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\" + key + "-overlay");
        Process? consumer = null, guide = null, overlay = null;
        try
        {
            var settings = Settings.Load(config) with { Locale = (string)locale.SelectedItem! };
            try { Directory.CreateDirectory(Program.Data); Settings.Save(config, settings); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Record("settings-save-failed"); }

            nint hwnd;
            while (true)
            {
                hwnd = FindTeraWindow();
                if (!WaitingForMirror(Program.MirrorListening(), hwnd != 0)) break;
                status.Text = hwnd == 0 ? "Waiting for TERA..." : "Waiting for the Phoenix mirror...";
                await Task.Delay(TimeSpan.FromSeconds(2), cancel);
            }
            status.Text = "Starting overlay...";
            var overlayReady = NewSignal();
            overlay = Program.Start("Overlay.exe", ["--pipe", key + "-ui", "--stop",
                @"Local\" + key + "-overlay", "--target", hwnd.ToString("X")], line =>
                {
                    if (line == "{\"ready\":true}") overlayReady.TrySetResult(true);
                    else NoteJson(line, "Draws");
                });
            await Ready(overlayReady, overlay, cancel);

            status.Text = "Connecting to the Phoenix mirror...";
            var captureReady = NewSignal();
            consumer = Program.Start("Consumer.exe", [Program.FileAt("protocol.376012.map"), "--portable",
                key + "-events", @"Local\" + key + "-capture"], line =>
                {
                    if (line == "Event pipe ready") captureReady.TrySetResult(true);
                    else if (line == "Mirror connected" || line.StartsWith("Mirror local finish: ", StringComparison.Ordinal))
                        Post(() => Record(line));
                    else NoteJson(line, "mirror-failure");
                });
            await Ready(captureReady, consumer, cancel);
            var guideReady = NewSignal();
            guide = Program.Start("guide/node.exe", Program.GuideArgs(key + "-events", key + "-ui",
                settings.Locale, settings.DungeonMs), line =>
                {
                    if (line == "{\"type\":\"guide-ready\"}") guideReady.TrySetResult(true);
                    else NoteJson(line, "guide-status", "guide-metrics", "dungeon-catalog-unavailable");
                });
            await Ready(guideReady, guide, cancel);

            if (zone.Text.Length == 0) status.Text = "Connected. Waiting for a zone change...";
            Task acquireExit = consumer.WaitForExitAsync(cancel), guideExit = guide.WaitForExitAsync(cancel),
                overlayExit = overlay.WaitForExitAsync(cancel);
            Task finished = await Task.WhenAny(acquireExit, guideExit, overlayExit);
            cancel.ThrowIfCancellationRequested();
            string role = finished == acquireExit ? "Capture" : finished == guideExit ? "Guide" : "Overlay";
            int code = finished == acquireExit ? consumer.ExitCode : finished == guideExit ? guide.ExitCode : overlay.ExitCode;
            Record(role + " exit " + code);
            status.Text = role + " stopped. Check diagnostics before restarting.";
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            status.Text = "Guide stopped.";
        }
        catch (Exception ex)
        {
            Record("startup " + ex.GetType().Name);
            status.Text = "Startup stopped. See the diagnostics.";
        }
        finally
        {
            acquireStop.Set();
            overlayStop.Set();
            var children = new[] { consumer, guide, overlay }.OfType<Process>().ToArray();
            await Task.WhenAll(children.Select(CloseChild));
            zonePreview?.Cancel();
            lastArea = null;
            zone.Text = "";
            session.Dispose();
            active = null;
            start.Enabled = locale.Enabled = true;
            stop.Enabled = false;
        }
    }

    private static async Task CloseChild(Process child)
    {
        using (child)
        {
            try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (TimeoutException) { await Task.Run(() => Program.Stop(child)); }
        }
    }

    private static TaskCompletionSource<bool> NewSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task Ready(TaskCompletionSource<bool> ready, Process child, CancellationToken token)
    {
        var exited = child.WaitForExitAsync(token);
        if (await Task.WhenAny(ready.Task, exited).WaitAsync(TimeSpan.FromSeconds(8), token) != ready.Task)
        {
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException(child.ProcessName + " exited before readiness");
        }
    }

    private static nint FindTeraWindow()
    {
        nint result = 0;
        foreach (var process in Process.GetProcessesByName("TERA"))
        {
            using (process)
            {
                if (process.MainWindowHandle == 0) continue;
                if (result != 0) return 0;
                result = process.MainWindowHandle;
            }
        }
        return result;
    }

    private void NoteJson(string line, params string[] allowed)
    {
        if (line.Length is 0 or > 8192 || line[0] != '{') return;
        try
        {
            using var json = JsonDocument.Parse(line);
            var row = json.RootElement;
            string type = row.TryGetProperty("type", out var value) ? value.GetString() ?? "" :
                row.TryGetProperty("Draws", out _) ? "Draws" : "";
            if (!allowed.Contains(type)) return;
            Post(() =>
            {
                Record(line);
                if (type != "guide-status" || active?.IsCancellationRequested != false) return;
                int area = rowArea(line);
                var name = DungeonName(area);
                zone.Text = name == null ? $"Zone {area}" : $"{name} ({area})";
                if (lastArea != area)
                {
                    lastArea = area;
                    zonePreview?.Cancel();
                    if (name != null && IsDungeon(area))
                    {
                        string guideState = line.Contains("\"status\":\"partial\"", StringComparison.Ordinal) ||
                            line.Contains("\"status\":\"available\"", StringComparison.Ordinal)
                            ? "Guide loaded" : "Guide unavailable";
                        _ = ShowZone($"{name}\nZone loaded \u00b7 {guideState}");
                    }
                }
                status.Text = line.Contains("\"status\":\"partial\"", StringComparison.Ordinal) ? "Guide loaded (partial coverage)." :
                    line.Contains("\"status\":\"no-guide\"", StringComparison.Ordinal) ? "Connected. No guide for this zone." : "Guide loaded.";
            });
        }
        catch (JsonException) { }

        static int rowArea(string value)
        {
            using var json = JsonDocument.Parse(value);
            return json.RootElement.GetProperty("areaId").GetInt32();
        }
    }

    private async Task ShowZone(string text)
    {
        if (active == null) return;
        using var display = CancellationTokenSource.CreateLinkedTokenSource(active.Token);
        zonePreview = display;
        try { await Preview(true, text, display.Token); }
        finally { if (zonePreview == display) zonePreview = null; }
    }

    private static readonly IReadOnlyDictionary<int, string> DungeonAliases = new Dictionary<int, string>
    {
        [7031] = "Val Oriyn",
        [9056] = "Timescape Savage",
        [9156] = "Timescape Hardmode",
        [9068] = "Shadow sanguinary savage",
        [9168] = "Shadow sanguinary hardmode",
        [9756] = "Timescape",
        [9768] = "Shadow sanguinary",
        [9868] = "SS (Shadow Sanguinary, Classic+)"
    };

    private static bool IsDungeon(int area) =>
        (area != 7031 && DungeonAliases.ContainsKey(area)) ||
        File.ReadLines(Program.FileAt("catalog/default-dungeon-defs.tsv"))
            .Any(line => line.StartsWith(area + "\t", StringComparison.Ordinal));

    private string? DungeonName(int area)
    {
        if (DungeonAliases.TryGetValue(area, out var alias)) return alias;
        string prefix = area + "\t";
        string path = Program.FileAt($"catalog/dungeons/dungeons-{locale.SelectedItem}.tsv");
        if (!File.Exists(path)) return null;
        var line = File.ReadLines(path).FirstOrDefault(candidate => candidate.StartsWith(prefix, StringComparison.Ordinal));
        return line?.Split('\t').ElementAtOrDefault(1);
    }

    private void Post(Action work)
    {
        if (!IsDisposed && IsHandleCreated)
            try { BeginInvoke(work); }
            catch (InvalidOperationException) { }
    }

    private void Record(string line)
    {
        if (log.Count == 128) log.Dequeue();
        string entry = DateTimeOffset.Now.ToString("O") + " " + line;
        log.Enqueue(entry);
        if (trialReport != null)
        {
            try { File.AppendAllText(trialReport, entry + Environment.NewLine); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private void Export()
    {
        using var picker = new SaveFileDialog { Filter = "Text diagnostics (*.txt)|*.txt",
            FileName = "ILMAGUIDE-diagnostic.txt" };
        if (picker.ShowDialog(this) != DialogResult.OK) return;
        try { File.WriteAllLines(picker.FileName, log); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { MessageBox.Show(this, "Could not save diagnostics."); }
    }

    private async void HandleClosing(object? sender, FormClosingEventArgs e)
    {
        if (active == null) return;
        e.Cancel = true;
        active.Cancel();
        if (run != null) await run;
        Close();
    }
}
