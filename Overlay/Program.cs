using System.Globalization;
using System.Diagnostics;
using System.Text.Json;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args is ["--test"]) { OverlayTests.Run(); OverlayTests.Protocol(); return; }
        ApplicationConfiguration.Initialize();
        if (args is ["--window-test"]) { OverlayTests.Window(); return; }
        var config = Parse(args);
        if (!config.TryGetValue("--pipe", out string? name))
            throw new ArgumentException("Expected --pipe name");
        int? x = config.ContainsKey("--x") ? Int(config, "--x", 20, -4096, 4096) : null;
        int? y = config.ContainsKey("--y") ? Int(config, "--y", 20, -4096, 4096) : null;
        int width = Int(config, "--width", 480, 160, 1200);
        nint target = config.TryGetValue("--target", out var handle) ?
            (nint)long.Parse(handle, NumberStyles.HexNumber, CultureInfo.InvariantCulture) : 0;
        Run(name, target, x, y, width, config.GetValueOrDefault("--stop"));
    }

    private static void Run(string name, nint target, int? x, int? y, int width, string? stopName)
    {
        using var window = new OverlayWindow(target, x, y, width);
        using var statusWindow = new OverlayWindow(target, null, null, width);
        using var loop = new ApplicationContext();
        using var process = Process.GetCurrentProcess();
        using var lifetime = new CancellationTokenSource();
        long rejected = 0, accepted = 0;
        var latencies = new Queue<long>(2048);
        UiInbox inbox = null!;
        inbox = new UiInbox(() => window.BeginInvoke(Consume));
        using var stop = stopName == null ? null : new EventWaitHandle(false, EventResetMode.ManualReset, stopName);
        var waiter = stop == null ? null : ThreadPool.RegisterWaitForSingleObject(stop,
            (_, _) => Exit(), null, Timeout.Infinite, true);
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; Exit(); };
        Console.CancelKeyPress += cancel;
        var reader = Task.Run(() => OverlayPipe.Listen(name, inbox, lifetime.Token, () => Console.WriteLine(JsonSerializer.Serialize(new { ready = true }))));
        _ = reader.ContinueWith(task => {
            if (!task.IsFaulted) return;
            Console.Error.WriteLine(task.Exception?.GetBaseException().GetType().Name);
            Exit();
        }, TaskScheduler.Default);
        window.FormClosed += (_, _) => loop.ExitThread();
        try { Application.Run(loop); }
        finally
        {
            waiter?.Unregister(null);
            Console.CancelKeyPress -= cancel;
            lifetime.Cancel();
            try { reader.GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
        }
        process.Refresh();
        var samples = latencies.Order().ToArray();
        Console.WriteLine(JsonSerializer.Serialize(new { Draws = window.Draws + statusWindow.Draws, ExpiryWakes = window.ExpiryWakes + statusWindow.ExpiryWakes, accepted, rejected,
            inbox.HighWater, inbox.Overflows, cpuMs = process.TotalProcessorTime.TotalMilliseconds,
            privateBytes = process.PrivateMemorySize64, alertToPresentP95Ms = samples.Length == 0 ? (long?)null :
                samples[(int)Math.Ceiling(samples.Length * .95) - 1], allocated = GC.GetTotalAllocatedBytes() }));

        void Exit()
        {
            if (!window.IsDisposed) window.BeginInvoke(loop.ExitThread);
        }

        void Consume()
        {
            bool changed = false;
            long created = 0;
            foreach (var row in inbox.Drain())
            {
                if (row.Type is "reset" or "clear")
                {
                    bool active = row.Reason is "initial" or "zone";
                    window.State.Reset(active ? row.SessionId : null, row.ZoneEpoch, row.AreaId);
                    statusWindow.State.Reset(active ? row.SessionId : null, row.ZoneEpoch, row.AreaId);
                    changed = true;
                    created = 0;
                    continue;
                }
                var view = row.Category is "dungeon-enter" or "dungeon-present" ? statusWindow : window;
                long utc = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), mono = view.Now;
                bool match = view.State.Session == row.SessionId && view.State.Epoch == row.ZoneEpoch;
                string id = row.ActionId is null ? row.Id! :
                    $"{row.ActionId}\0{row.Phase}\0{row.Category}\0{row.Text}";
                if (match && row.CreatedUtcMs <= utc + 250 &&
                    view.State.Add(id, row.Category!, row.Text!, mono + row.ExpiresUtcMs - utc, mono))
                {
                    accepted++;
                    changed = true;
                    if (created == 0 || row.CreatedUtcMs < created) created = row.CreatedUtcMs;
                }
                else rejected++;
            }
            if (!changed) return;
            long draws = window.Draws + statusWindow.Draws;
            window.Draw();
            statusWindow.Draw();
            if (created > 0 && window.Draws + statusWindow.Draws != draws)
            {
                if (latencies.Count == 2048) latencies.Dequeue();
                latencies.Enqueue(Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - created));
            }
        }
    }

    private static Dictionary<string, string> Parse(string[] args)
    {
        if (args.Length % 2 != 0) throw new ArgumentException("Expected option/value pairs");
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < args.Length; i += 2)
        {
            if (args[i] is not ("--pipe" or "--target" or "--stop" or "--x" or "--y" or "--width"))
                throw new ArgumentException("Unknown overlay option");
            result.Add(args[i], args[i + 1]);
        }
        return result;
    }

    private static int Int(Dictionary<string, string> config, string key, int fallback, int min, int max)
    {
        if (!config.TryGetValue(key, out var value)) return fallback;
        int n = int.Parse(value, CultureInfo.InvariantCulture);
        return n >= min && n <= max ? n : throw new ArgumentOutOfRangeException(key);
    }
}
