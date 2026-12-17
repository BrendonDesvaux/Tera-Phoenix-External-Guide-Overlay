using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading.Channels;

internal sealed class LivePipe : IAsyncDisposable
{
    private sealed class Peer(int capacity)
    {
        internal readonly Channel<Dictionary<string, object?>> Rows = Channel.CreateBounded<Dictionary<string, object?>>(capacity);
        internal readonly CancellationTokenSource Broken = new();
        internal bool Started;

        internal void Abort()
        {
            Rows.Writer.TryComplete();
            _ = Broken.CancelAsync();
        }
    }

    private readonly CancellationTokenSource stop = new();
    private readonly Task worker;
    private Peer? peer;
    private int overflows, highWater, published, resets;
    internal TaskCompletionSource ReaderAttached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal bool HasReader => Volatile.Read(ref peer) is { } p && !p.Broken.IsCancellationRequested;
    internal (int Published, int Resets, int Overflows, int HighWater) Stats =>
        (Volatile.Read(ref published), Volatile.Read(ref resets), Volatile.Read(ref overflows), Volatile.Read(ref highWater));

    internal LivePipe(string name, int capacity = 128, Action? ready = null)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 80 || name.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch != '-'))
            throw new ArgumentException("Invalid local pipe name", nameof(name));
        worker = Task.Run(() => Serve(name, capacity, ready));
    }

    // One ordered producer. The projection dictionary and its nested values are owned
    // by the exporter and are immutable after enqueueing. No serialization or I/O here.
    internal void Offer(Dictionary<string, object?> row)
    {
        var current = Volatile.Read(ref peer);
        if (current is null || current.Broken.IsCancellationRequested) return;
        if (!current.Started)
        {
            if (!Equals(row["type"], "S_LOAD_TOPO")) return;
            current.Started = true;
        }

        if (!current.Rows.Writer.TryWrite(row))
        {
            Interlocked.Increment(ref overflows);
            current.Abort();
            return;
        }
        int count = current.Rows.Reader.Count;
        if (count > highWater) Volatile.Write(ref highWater, count);
    }

    internal void Invalidate() => Volatile.Read(ref peer)?.Abort();

    private async Task Serve(string name, int capacity, Action? ready)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                using var pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 0, 4096);
                ready?.Invoke();
                ready = null;
                await pipe.WaitForConnectionAsync(stop.Token);
                var current = new Peer(capacity);
                Volatile.Write(ref peer, current);
                ReaderAttached.TrySetResult();
                if (stop.IsCancellationRequested) current.Rows.Writer.TryComplete();
                string? session = null;
                string streamId = Guid.NewGuid().ToString("N");
                try
                {
                    await foreach (var row in current.Rows.Reader.ReadAllAsync(current.Broken.Token))
                    {
                        if (session != (string?)row["sessionId"])
                        {
                            session = (string)row["sessionId"]!;
                            await Write(pipe, new { v = 1, type = "reset", streamId, sessionId = session,
                                zoneEpoch = row["zoneEpoch"], nextSeq = row["seq"] }, current.Broken.Token);
                            Interlocked.Increment(ref resets);
                        }
                        await Write(pipe, row, current.Broken.Token);
                        Interlocked.Increment(ref published);
                    }
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
                finally
                {
                    current.Rows.Writer.TryComplete();
                    Volatile.Write(ref peer, null);
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (IOException) { /* Optional endpoint unavailable. Capture remains independent. */ }
        catch (UnauthorizedAccessException) { /* Existing endpoint belongs to another instance. */ }
    }

    private static async Task Write(Stream stream, object row, CancellationToken token)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(row);
        if (bytes.Length > 16384) throw new IOException("IPC record exceeds the wire limit");
        await stream.WriteAsync(bytes.AsMemory(), token);
        await stream.WriteAsync(new byte[] { 10 }.AsMemory(), token);
    }

    public async ValueTask DisposeAsync()
    {
        stop.Cancel();
        Volatile.Read(ref peer)?.Rows.Writer.TryComplete();
        try { await worker.WaitAsync(TimeSpan.FromMilliseconds(250)); }
        catch (TimeoutException)
        {
            Invalidate();
            await worker;
        }
        stop.Dispose();
    }
}
