using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;

internal static class LivePipeTests
{
    internal static async Task Run(Decoder decoder)
    {
        var baseline = await Record(decoder, null);
        string name = "phoenix-p72-test-" + Guid.NewGuid().ToString("N");
        await using var live = new LivePipe(name, 16);
        DecodeTests.Expect((await Record(decoder, live)).SequenceEqual(baseline), "absent reader cannot affect recorder");

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var client = new NamedPipeClientStream(".", name, PipeDirection.In, PipeOptions.Asynchronous);
        await client.ConnectAsync(limit.Token);
        await WaitFor(() => live.HasReader, limit.Token);
        var bytes = await Record(decoder, live);
        DecodeTests.Expect(bytes.SequenceEqual(baseline), "IPC and recorder rows identical");
        using var reader = new StreamReader(client);
        var reset = await Row(reader, limit.Token);
        DecodeTests.Expect(reset.GetProperty("type").GetString() == "reset", "mandatory reset");
        var rows = new List<string>();
        for (int i = 0; i < bytes.Length; i++)
            rows.Add((await Row(reader, limit.Token)).GetRawText());
        DecodeTests.Expect(rows.SequenceEqual(bytes), "NDJSON rows arrive in order");
        client.Dispose();
        Flood(live);
        await WaitFor(() => !live.HasReader, limit.Token);
        using var slow = new NamedPipeClientStream(".", name, PipeDirection.In, PipeOptions.Asynchronous);
        await slow.ConnectAsync(limit.Token);
        await WaitFor(() => live.HasReader, limit.Token);
        var clock = Stopwatch.StartNew();
        Flood(live);
        DecodeTests.Expect(clock.Elapsed < TimeSpan.FromSeconds(1), "slow writer cannot block producer");
        await WaitFor(() => !live.HasReader, limit.Token);
        DecodeTests.Expect(live.Stats.Overflows > 0 && live.Stats.HighWater <= 16, "bounded saturation");
        DecodeTests.Expect((await Record(decoder, live)).SequenceEqual(baseline), "recording after saturation");
        using var again = new NamedPipeClientStream(".", name, PipeDirection.In, PipeOptions.Asynchronous);
        await again.ConnectAsync(limit.Token);
        await WaitFor(() => live.HasReader, limit.Token);
        await Record(decoder, live);
        using var nextReader = new StreamReader(again);
        var next = await Row(nextReader, limit.Token);
        DecodeTests.Expect(next.GetProperty("streamId").GetString() != reset.GetProperty("streamId").GetString(),
            "replacement reader gets fresh stream");
        Console.WriteLine($"PASS local pipe and independent recorder: {live.Stats}");
        await VerifyLiveOnly(decoder);
        await Measure();
    }



    private static async Task VerifyLiveOnly(Decoder decoder)
    {
        string name = "portable-test-" + Guid.NewGuid().ToString("N");
        await using var live = new LivePipe(name);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var client = new NamedPipeClientStream(".", name, PipeDirection.In, PipeOptions.Asynchronous);
        await client.ConnectAsync(limit.Token);
        await WaitFor(() => live.HasReader, limit.Token);
        var writer = new EventExport(null, 1, live);
        DecodeTests.Expect(writer.Observe(decoder.Decode(DecodeTests.Topo()), 1) &&
            writer.Observe(decoder.Decode(DecodeTests.Npc()), 2) &&
            writer.Observe(decoder.Decode(DecodeTests.Action()), 3) && writer.Disconnect(3) &&
            await writer.Close(), "direct IPC with no recorder");
        using var reader = new StreamReader(client);
        foreach (var type in new[] { "reset", "S_LOAD_TOPO", "S_SPAWN_NPC", "S_ACTION_STAGE", "disconnect" })
            DecodeTests.Expect((await Row(reader, limit.Token)).GetProperty("type").GetString() == type, "live-only order");
        Console.WriteLine("PASS live-only output without disk, sequence and close");
    }
    private static async Task Measure()
    {
        const int rows = 2048, batch = 32;
        var samples = new List<double>();
        var payloads = Enumerable.Range(1, rows).Select(i => new Dictionary<string, object?> {
            ["type"] = i == 1 ? "S_LOAD_TOPO" : "S_ACTION_STAGE", ["sessionId"] = "measurement",
            ["zoneEpoch"] = 1, ["seq"] = i, ["fixture"] = new string('x', 240)
        }).ToArray();
        using var host = Process.GetCurrentProcess();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        string name = "phoenix-p72-measure-" + Guid.NewGuid().ToString("N");
        await using var live = new LivePipe(name, 128);
        host.Refresh();
        var idleCpu = host.TotalProcessorTime;
        await Task.Delay(250, limit.Token);
        host.Refresh();
        Console.WriteLine($"P72 pipe idle 250ms CPU_ms={(host.TotalProcessorTime - idleCpu).TotalMilliseconds:F2}");

        using var client = new NamedPipeClientStream(".", name, PipeDirection.In, PipeOptions.Asynchronous);
        await client.ConnectAsync(limit.Token);
        await WaitFor(() => live.HasReader, limit.Token);
        using var reader = new StreamReader(client);
        host.Refresh();
        var cpu = host.TotalProcessorTime;
        long allocated = GC.GetTotalAllocatedBytes(true), memory = host.PrivateMemorySize64, wireChars = 0;
        var timer = Stopwatch.StartNew();
        for (int i = 0; i < rows; i += batch)
        {
            long[] sent = new long[batch];
            for (int j = 0; j < batch; j++)
            {
                sent[j] = Stopwatch.GetTimestamp();
                live.Offer(payloads[i + j]);
            }
            if (i == 0) await reader.ReadLineAsync(limit.Token);
            for (int j = 0; j < batch; j++)
            {
                var line = await reader.ReadLineAsync(limit.Token) ?? throw new EndOfStreamException();
                wireChars += line.Length + 1;
                samples.Add(Stopwatch.GetElapsedTime(sent[j]).TotalMilliseconds);
            }
        }
        samples.Sort();
        host.Refresh();
        DecodeTests.Expect(live.Stats.Overflows == 0, "fast benchmark has no losses");
        Console.WriteLine($"P72 pipe burst rows={rows} ASCII_bytes={wireChars} elapsed_ms={timer.Elapsed.TotalMilliseconds:F2} " +
            $"CPU_ms={(host.TotalProcessorTime - cpu).TotalMilliseconds:F2} alloc_bytes={GC.GetTotalAllocatedBytes(true)-allocated} " +
            $"private_delta_bytes={host.PrivateMemorySize64-memory} p95_ms={samples[(rows * 95 / 100) - 1]:F3} stats={live.Stats}");
    }
    private static async Task<string[]> Record(Decoder decoder, LivePipe? live)
    {
        using var bytes = new MemoryStream();
        var output = new EventExport(bytes, 32, live);
        output.Observe(decoder.Decode(DecodeTests.Topo()), 0);
        output.Observe(decoder.Decode(DecodeTests.Npc()), 1);
        output.Observe(decoder.Decode(DecodeTests.Action()), 2);
        output.Disconnect(3);
        DecodeTests.Expect(await output.Close(), "complete fixture");
        return System.Text.Encoding.UTF8.GetString(bytes.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => System.Text.RegularExpressions.Regex.Replace(line,
                "(?<=\"sessionId\":\")[a-f0-9]{32}", "fixture")).ToArray();
    }

    private static async Task<JsonElement> Row(StreamReader reader, CancellationToken token)
    {
        string line = await reader.ReadLineAsync(token) ?? throw new EndOfStreamException();
        var parsed = JsonSerializer.Deserialize<JsonElement>(line);
        if (parsed.GetProperty("type").GetString() == "reset") return parsed;
        return JsonSerializer.Deserialize<JsonElement>(System.Text.RegularExpressions.Regex.Replace(line,
            "(?<=\"sessionId\":\")[a-f0-9]{32}", "fixture"));
    }

    private static void Flood(LivePipe live)
    {
        var filler = new string('x', 8192);
        for (int i = 0; i < 2048; i++) live.Offer(new() {
            ["type"] = i == 0 ? "S_LOAD_TOPO" : "S_ACTION_STAGE", ["fixture"] = filler, ["sessionId"] = "burst", ["zoneEpoch"] = 1L, ["seq"] = i + 1
        });
    }

    private static async Task WaitFor(Func<bool> condition, CancellationToken token)
    {
        while (!condition()) await Task.Delay(5, token);
    }
}
