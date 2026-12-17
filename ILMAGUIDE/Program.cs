using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;

internal static class Program
{
    internal static readonly string Root = AppContext.BaseDirectory;
    internal static readonly string Data = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "PhoenixHsdnOverlay");
    internal static string FileAt(string path) => Path.Combine(Root, path);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--verify", var report]) return Verify(report).GetAwaiter().GetResult();
        using var instance = new Mutex(true, @"Local\PhoenixHsdnOverlay-beta", out bool first);
        if (!first)
        {
            MessageBox.Show("ILMAGUIDE is already running.", "ILMAGUIDE");
            return 2;
        }
        ApplicationConfiguration.Initialize();
        using var icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        using var dashboard = new Dashboard(args is ["--trial-report", var reportPath] ? reportPath : null);
        if (icon != null) dashboard.Icon = icon;
        Application.Run(dashboard);
        return 0;
    }

    internal static Process Start(string file, IEnumerable<string> arguments, Action<string> line)
    {
        var info = new ProcessStartInfo(FileAt(file)) { UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = Root, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        info.Environment.Remove("NODE_OPTIONS");
        info.Environment.Remove("NODE_PATH");
        info.Environment.Remove("PHOENIX_VISIBILITY_FIXTURE");
        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => { if (e.Data is { } text) line(text); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is { } text) line(text); };
        try
        {
            process.Start();
            if (!ChildJob.Attach(process) && !process.HasExited)
                throw new InvalidOperationException("Child process containment unavailable");
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            return process;
        }
        catch
        {
            Stop(process);
            process.Dispose();
            throw;
        }
    }

    internal static void Stop(Process child)
    {
        try { if (!child.HasExited) { child.Kill(entireProcessTree: true); child.WaitForExit(2000); } }
        catch (InvalidOperationException) { }
    }

    internal static bool MirrorListening() => IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
        .Any(socket => socket.Port == 7803 && socket.Address.Equals(IPAddress.Loopback));

    internal static string[] GuideArgs(string events, string overlay, string locale, int duration) =>
        ["guide/p72/live-guide.cjs", events, FileAt("guide/shinra-guide-adapter.js"), "Elinu",
            "--overlay-pipe", overlay, "--dungeon-data", FileAt("catalog"),
            "--dungeon-locale", locale, "--dungeon-ms", duration.ToString(), "--metrics"];

    private static async Task<int> Verify(string report)
    {
        try
        {
            async Task<bool> Check(string file, params string[] arguments)
            {
                using var child = Start(file, arguments, _ => {});
                try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8)); return child.ExitCode == 0; }
                finally { Stop(child); }
            }

            var decoder = await Check("Consumer.exe", FileAt("protocol.376012.map"), "--verify-decoder");
            var overlay = await Check("Overlay.exe", "--test") && await Check("Overlay.exe", "--window-test");
            async Task<(bool Connected, bool Exited)> Guide()
            {
                string key = "verify-" + Guid.NewGuid().ToString("N");
                using var events = new NamedPipeServerStream(key, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var node = Start("guide/node.exe", GuideArgs(key, key + "-ui", "EU-FR", 4000), line =>
                {
                    if (line.Contains("\"type\":\"guide-ready\"", StringComparison.Ordinal)) ready.TrySetResult(true);
                });
                try
                {
                    var connected = await Task.WhenAny(ready.Task, node.WaitForExitAsync())
                        .WaitAsync(TimeSpan.FromSeconds(6)) == ready.Task;
                    events.Dispose();
                    await node.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(6));
                    return (connected, node.HasExited);
                }
                finally { Stop(node); }
            }
            var first = await Guide();
            var second = await Guide();
            var config = Path.Combine(Path.GetTempPath(), "hsdn-config-" + Guid.NewGuid().ToString("N") + ".json");
            bool configuration;
            try
            {
                Settings.Save(config, new("EU-FR", 4250));
                configuration = Settings.Load(config) == new Settings("EU-FR", 4250);
            }
            finally { File.Delete(config); }

            // Verify Windows' interprocess singleton independently of the real application mutex.
            string name = "Local\\HsdnSmoke-" + Guid.NewGuid().ToString("N");
            using var primary = new Mutex(false, name, out bool created);
            using var duplicate = new Mutex(false, name, out bool createdAgain);
            bool doubleLaunch = created && !createdAgain;
            var timeout = new TaskCompletionSource<bool>();
            bool mirrorUnavailable = !timeout.Task.IsCompleted && Dashboard.WaitingForMirror(false, true);
            bool childFailure = first.Exited && second.Exited;
            var result = new { decoder, guide = first.Connected, overlay, restart = second.Connected && second.Exited,
                doubleLaunch, mirrorUnavailable, childFailure, configuration };
            File.WriteAllText(report, JsonSerializer.Serialize(result));
            return decoder && overlay && first.Connected && second.Connected && configuration && childFailure ? 0 : 1;
        }
        catch (Exception ex)
        {
            File.WriteAllText(report, JsonSerializer.Serialize(new { failure = ex.GetType().FullName, step = ex.StackTrace }));
            return 1;
        }
    }
}

internal sealed record Settings(string Locale = "EU-EN", int DungeonMs = 4000)
{
    internal static readonly string[] Locales = ["EU-EN", "EU-FR", "EU-GER", "JP", "KR", "RU", "TW"];
    internal static Settings Load(string file)
    {
        try
        {
            var value = JsonSerializer.Deserialize<Settings>(File.ReadAllText(file));
            if (value != null && Locales.Contains(value.Locale) && value.DungeonMs is >= 500 and <= 10000)
                return value;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return new();
    }

    internal static void Save(string file, Settings value)
    {
        File.WriteAllText(file + ".new", JsonSerializer.Serialize(value));
        File.Move(file + ".new", file, true);
    }
}
