using System.IO;
using System.Text;
using System.Text.Json;

internal static class ExportTests
{
    internal static async Task Run(Decoder decoder, string? output)
    {
        using var buffer = new MemoryStream();
        var writer = new EventExport(buffer, 32);
        Feed(decoder, writer);
        var closing = writer.Close();
        DecodeTests.Expect(ReferenceEquals(closing, writer.Close()), "idempotent close");
        DecodeTests.Expect(await closing, "successful export");
        var data = buffer.ToArray();
        var rows = Encoding.UTF8.GetString(data).Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
        DecodeTests.Expect(rows.Length == 9, "selected rows");
        DecodeTests.Expect(rows[1].GetProperty("gameId").GetString() == "18446744073709551606", "UInt64");
        DecodeTests.Expect(rows[1].GetProperty("npcFlags").ValueKind == JsonValueKind.Null &&
            rows[2].GetProperty("animation").ValueKind == JsonValueKind.Null, "unknown data remains unknown");
        DecodeTests.Expect(rows[2].GetProperty("model").GetUInt32() == 1000, "model");
        DecodeTests.Expect(rows[4].GetProperty("zoneEpoch").GetInt64() == 2 &&
            rows[7].GetProperty("zoneEpoch").GetInt64() == 1, "zone epoch and reconnect");
        DecodeTests.Expect(!writer.Observe(decoder.Decode(DecodeTests.Topo()), 1), "closed writer");
        using var failed = new ControlledStream(true);
        var broken = new EventExport(failed, 2);
        broken.Observe(decoder.Decode(DecodeTests.Topo()), 0);
        await failed.Started.Task;
        var failing = broken.Close();
        DecodeTests.Expect(!failing.IsCompleted, "close waits for active write");
        failed.Release.SetResult();
        DecodeTests.Expect(!await failing, "failure invalidates recording");
        using var slowed = new ControlledStream(false);
        var full = new EventExport(slowed, 1);
        full.Observe(decoder.Decode(DecodeTests.Topo()), 0);
        await slowed.Started.Task;
        DecodeTests.Expect(full.Observe(decoder.Decode(DecodeTests.Npc()), 1), "queue one event");
        DecodeTests.Expect(!full.Observe(decoder.Decode(DecodeTests.Action()), 1), "overflow returns without waiting");
        slowed.Release.SetResult();
        DecodeTests.Expect(!await full.Close(), "overflow invalidates recording");
        if (output != null) await Recording.Publish(output, w => Feed(decoder, w));
        Console.WriteLine("PASS typed NDJSON: filtering, UInt64, unknowns, zone, reconnect, close, I/O failure and overflow");
    }

    private static void Feed(Decoder decoder, EventExport writer)
    {
        writer.Observe(decoder.Decode(DecodeTests.Action()), 0);
        writer.Observe(decoder.Decode(DecodeTests.Topo()), 0);
        writer.Observe(decoder.Decode(DecodeTests.Npc()), 1);
        writer.Observe(decoder.Decode(DecodeTests.Action()), 1);
        writer.ClearZone(2);
        writer.Observe(decoder.Decode(DecodeTests.Action()), 3);
        writer.Observe(decoder.Decode(DecodeTests.Topo()), 3);
        writer.Observe(decoder.Decode(DecodeTests.Npc()), 4);
        writer.Disconnect(5);
        writer.Observe(decoder.Decode(DecodeTests.Topo()), 0);
        writer.Disconnect(0);
    }

    private sealed class ControlledStream(bool fail) : MemoryStream
    {
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken token = default)
        {
            Started.TrySetResult();
            await Release.Task.WaitAsync(token);
            if (fail)
            {
                await base.WriteAsync(data[..2], token);
                throw new IOException("Synthetic partial write");
            }
            await base.WriteAsync(data, token);
        }
    }
}
