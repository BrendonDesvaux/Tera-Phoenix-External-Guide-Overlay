using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;
using Tera.Sniffing.Crypt;

internal static class MirrorTests
{
    internal static async Task Run(Decoder decoder)
    {
        using var buffer = new MemoryStream();
        var output = new EventExport(buffer, 32);
        var fixturePath = Environment.GetEnvironmentVariable("PHOENIX_TOOLBOX_DEFINITION_FIXTURES");
        var packets = fixturePath == null ? null : File.ReadAllLines(fixturePath).Select(Convert.FromBase64String).ToArray();
        var fixture = packets == null ? Fixture(DecodeTests.Topo(), DecodeTests.Npc(), DecodeTests.Action()) :
            Fixture(DecodeTests.Topo(), packets[1], packets[0]);
        var first = await Serve(fixture, decoder, output, fragment: true);
        var second = await Serve(fixture, decoder, output);
        DecodeTests.Expect(first == new MirrorStats(4, 3) && second == first, "real crypto, splitting and reconnect");
        DecodeTests.Expect(await output.Close(), "complete sessions");
        var rows = System.Text.Encoding.UTF8.GetString(buffer.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        DecodeTests.Expect(rows.Length == 8 && rows[0].Contains("S_LOAD_TOPO") &&
            rows[3].Contains("disconnect") && rows[6].Contains("S_ACTION_STAGE"), "two exported sessions");

        if (packets != null)
        {
            using var spawn = System.Text.Json.JsonDocument.Parse(rows[1]);
            using var action = System.Text.Json.JsonDocument.Parse(rows[2]);
            DecodeTests.Expect(spawn.RootElement.GetProperty("npcFlags").GetProperty("spawnType").GetInt32() == 7 &&
                action.RootElement.GetProperty("skillRaw").GetString() == 0x112e3051cUL.ToString() &&
                action.RootElement.GetProperty("animation")[0].GetProperty("duration").GetInt32() == 100,
                "compiled Toolbox layouts survive encrypted transport and NDJSON projection");
        }

        await Rejected(new byte[] { 1, 0, 3 }, decoder, "direction");
        await Rejected(new byte[] { 0, 0, 1 }, decoder, "length");
        await Rejected(fixture[..^1], decoder, "partial outer frame");
        await Rejected(Fixture(DecodeTests.Topo(), DecodeTests.Action()[..^1]), decoder, "typed decode");
        await Rejected(Fixture(DecodeTests.Topo(), new byte[] { 0, 0 }, wrapLast: false), decoder, "splitter resync");
        await Rejected(Fixture(DecodeTests.Topo(), new byte[] { 12, 0, 1 }, wrapLast: false), decoder, "partial inner packet");
        await Rejected(fixture, decoder, "timeout", stall: true);
        await Rejected(fixture[..^1], decoder, "TCP reset", reset: true);
        await VerifyVoluntaryStop(decoder);
        await VerifyFailureDiagnostics(decoder);
        Console.WriteLine("PASS loopback mirror: real crypto, splitter, reconnect, invalid length/direction, truncation, decoder failure, timeout, TCP reset");
    }

    private static async Task VerifyFailureDiagnostics(Decoder decoder)
    {
        var trace = new MirrorDiagnostics();
        var output = new EventExport(Stream.Null, 32);
        using var incomplete = new MemoryStream(new byte[] { 3, 0, 1, 0 });
        try
        {
            await MirrorTransport.Read(incomplete, decoder, output, TimeSpan.FromSeconds(1),
                CancellationToken.None, diagnostics: trace);
            throw new Exception("Truncated frame accepted");
        }
        catch (EndOfStreamException ex)
        {
            string json = trace.Failure(ex, null, null);
            DecodeTests.Expect(json.Contains("frame-payload") && json.Contains("EndOfStreamException") &&
                json.Contains("MirrorTransport") && !await output.Close(), "failure origin and cleanup");
        }
        var secret = new IOException("PRIVATE", new SocketException((int)SocketError.ConnectionReset));
        string report = trace.Failure(secret, null, null);
        DecodeTests.Expect(report.Contains("ConnectionReset") && !report.Contains("PRIVATE"), "sanitized socket cause");
        Console.WriteLine("PASS sanitized mirror failure origin, cause and counters");
    }
    private static async Task VerifyVoluntaryStop(Decoder decoder)
    {
        foreach (bool partial in new[] { false, true })
        {
            using var buffer = new MemoryStream();
            using var stop = new CancellationTokenSource();
            var output = new EventExport(buffer, 32);
            byte[] bytes = Fixture(DecodeTests.Topo(), DecodeTests.Action());
            using var stream = new StopBeforeEof(partial ? bytes[..^1] : bytes, stop);
            try
            {
                var stats = await MirrorTransport.Read(stream, decoder, output, TimeSpan.FromSeconds(2),
                    CancellationToken.None, stop.Token);
                DecodeTests.Expect(!partial && stats.TypedEvents == 2 && await output.Close(),
                    "voluntary stop publishes complete session without EOF");
                DecodeTests.Expect(System.Text.Encoding.UTF8.GetString(buffer.ToArray()).Contains("disconnect"),
                    "voluntary stop emits disconnect");
            }
            catch (OperationCanceledException) when (partial)
            {
                DecodeTests.Expect(!await output.Close(), "voluntary stop during frame rejects batch");
            }
        }
        Console.WriteLine("PASS voluntary stop: complete boundary published, partial frame rejected");
    }

    private sealed class StopBeforeEof(byte[] bytes, CancellationTokenSource stop) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> target, CancellationToken cancellationToken = default)
        {
            if (Position != Length) return base.ReadAsync(target, cancellationToken);
            stop.Cancel();
            return ValueTask.FromCanceled<int>(cancellationToken);
        }
    }
    private static async Task Rejected(byte[] bytes, Decoder decoder, string name, bool stall = false, bool reset = false)
    {
        using var buffer = new MemoryStream();
        var output = new EventExport(buffer, 32);
        bool failed = false;
        try { await Serve(bytes, decoder, output, stall: stall, reset: reset); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException) { failed = true; }
        DecodeTests.Expect(failed && !await output.Close(), name);
    }

    private static async Task<MirrorStats> Serve(byte[] bytes, Decoder decoder, EventExport output,
        bool fragment = false, bool stall = false, bool reset = false)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = Task.Run(async () =>
        {
            using var peer = await listener.AcceptTcpClientAsync(deadline.Token);
            var stream = peer.GetStream();
            if (stall)
            {
                await stream.WriteAsync(bytes.AsMemory(0, 1), deadline.Token);
                await Task.Delay(TimeSpan.FromMilliseconds(400), deadline.Token);
            }
            else if (fragment)
            {
                foreach (var b in bytes) await stream.WriteAsync(new byte[] { b }, deadline.Token);
            }
            else await stream.WriteAsync(bytes, deadline.Token);
            if (reset) peer.LingerState = new LingerOption(true, 0);
        });
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, deadline.Token);
        try
        {
            return await MirrorTransport.Read(client.GetStream(), decoder, output,
                stall ? TimeSpan.FromMilliseconds(100) : TimeSpan.FromSeconds(2), deadline.Token);
        }
        finally { await server; }
    }

    private static byte[] Fixture(params byte[][] messages) => Fixture(messages, true);
    private static byte[] Fixture(byte[] first, byte[] last, bool wrapLast) => Fixture(new[] { first, last }, wrapLast);
    private static byte[] Fixture(byte[][] messages, bool wrapLast)
    {
        var c1 = Enumerable.Repeat((byte)11, 128).ToArray();
        var c2 = Enumerable.Repeat((byte)22, 128).ToArray();
        var s1 = Enumerable.Repeat((byte)33, 128).ToArray();
        var s2 = Enumerable.Repeat((byte)44, 128).ToArray();
        var crypto = new Session(c1, c2, s1, s2, true);
        byte[] prefix = { 4, 0, 188, 77 };
        crypto.Decrypt(prefix);
        using var wire = new MemoryStream();
        Frame(wire, 1, c1.Concat(c2).Concat(prefix).ToArray());
        Frame(wire, 2, new byte[] { 1, 0, 0, 0 }.Concat(s1).Concat(s2).ToArray());
        using var plain = new MemoryStream();
        for (int i = 0; i < messages.Length; i++)
        {
            var message = messages[i];
            if (wrapLast || i != messages.Length - 1) Length(plain, message.Length + 2);
            plain.Write(message);
        }
        byte[] payload = plain.ToArray();
        crypto.Encrypt(payload);
        Frame(wire, 2, payload[..3]);
        Frame(wire, 2, payload[3..]);
        return wire.ToArray();
    }

    private static void Frame(Stream wire, byte direction, byte[] payload)
    {
        Length(wire, payload.Length + 1);
        wire.WriteByte(direction);
        wire.Write(payload);
    }

    private static void Length(Stream wire, int size)
    {
        Span<byte> length = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(length, checked((ushort)size));
        wire.Write(length);
    }
}
