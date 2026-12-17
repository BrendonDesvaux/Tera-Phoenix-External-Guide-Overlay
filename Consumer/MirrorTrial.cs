using System.IO;
using System.Net;
using System.Net.Sockets;

internal static class MirrorTrial
{
    internal static async Task<int> Run(Decoder decoder, string? outputPath, string? livePipe = null, string? stopName = null)
    {
        outputPath = outputPath == null ? null : Path.GetFullPath(outputPath);
        string? finishPath = outputPath == null ? null : outputPath + ".finish";
        if (File.Exists(outputPath) || File.Exists(finishPath))
        {
            Console.Error.WriteLine("Mirror mode requires a new output and finish path");
            return 1;
        }
        using var duration = outputPath == null ? new CancellationTokenSource() : new CancellationTokenSource(TimeSpan.FromMinutes(15));
        using var finish = new CancellationTokenSource();
        using var monitorLifetime = new CancellationTokenSource();
        using var stopEvent = stopName == null ? null : EventWaitHandle.OpenExisting(stopName);
        var stopWait = stopEvent == null ? null : ThreadPool.RegisterWaitForSingleObject(stopEvent,
            (_, _) => finish.Cancel(), null, Timeout.Infinite, true);
        ConsoleCancelEventHandler abort = (_, e) => { e.Cancel = true; duration.Cancel(); };
        Console.CancelKeyPress += abort;
        Task monitor = Task.CompletedTask;
        var diagnostics = new MirrorDiagnostics();
        using var client = new TcpClient(AddressFamily.InterNetwork);
        LivePipe? live = null;
        try
        {
            diagnostics.Stage = "connect";
            using (var connect = CancellationTokenSource.CreateLinkedTokenSource(duration.Token))
            {
                connect.CancelAfter(TimeSpan.FromSeconds(5));
                await client.ConnectAsync(IPAddress.Loopback, 7803, connect.Token);
            }
            Console.WriteLine("Mirror connected");
            if (finishPath != null) monitor = WatchFinish(finishPath, finish, monitorLifetime.Token);
            diagnostics.Stage = "ipc-start";
            live = livePipe == null ? null : new LivePipe(livePipe, ready: () => Console.WriteLine("Event pipe ready"));
            if (outputPath == null && live != null)
            {
                diagnostics.Stage = "ipc-attach";
                using var attachment = CancellationTokenSource.CreateLinkedTokenSource(duration.Token, finish.Token);
                await live.ReaderAttached.Task.WaitAsync(TimeSpan.FromSeconds(8), attachment.Token);
            }
            diagnostics.Stage = "record-open";
            async Task Feed(EventExport writer)
            {
                var stats = await MirrorTransport.Read(client.GetStream(), decoder, writer,
                    TimeSpan.FromSeconds(45), duration.Token, finish.Token, diagnostics);
                string reason = finish.IsCancellationRequested ? "local finish" : "EOF";
                diagnostics.Stage = "record-finalize";
                Console.WriteLine($"Mirror {reason}: {stats.Frames} frames, {stats.TypedEvents} selected typed messages");
            }
            if (outputPath != null)
            {
                await Recording.Publish(outputPath, Feed, live);
                Console.WriteLine("NDJSON published");
            }
            else
            {
                var writer = new EventExport(null, 256, live);
                try { await Feed(writer); }
                catch { writer.Invalidate(); throw; }
                finally { await writer.Close(); }
                if (!finish.IsCancellationRequested)
                {
                    Console.Error.WriteLine("Mirror closed the session");
                    return 1;
                }
            }
            return 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Diagnostics may originate inside a third-party parser. Emit only the type.
            Console.Error.WriteLine(diagnostics.Failure(ex, client, live));
            return 1;
        }
        finally
        {
            try
            {
                if (live != null) await live.DisposeAsync();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                diagnostics.Stage = "ipc-close";
                Console.Error.WriteLine(diagnostics.Failure(ex, client, live));
            }
            finally
            {
                stopWait?.Unregister(null);
                monitorLifetime.Cancel();
                await monitor;
                Console.CancelKeyPress -= abort;
            }
        }
    }

    private static async Task WatchFinish(string path, CancellationTokenSource finish, CancellationToken lifetime)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        try
        {
            while (await timer.WaitForNextTickAsync(lifetime))
            {
                if (!File.Exists(path)) continue;
                finish.Cancel();
                break;
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
    }
}
