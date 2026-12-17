using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using Tera;
using Tera.Sniffing;

internal readonly record struct MirrorStats(int Frames, int TypedEvents);

internal static class MirrorTransport
{
    internal static async Task<MirrorStats> Read(Stream stream, Decoder decoder,
        EventExport output, TimeSpan frameTimeout, CancellationToken cancellation, CancellationToken finish = default, MirrorDiagnostics? diagnostics = null)
    {
        var clock = Stopwatch.StartNew();
        var crypto = new ConnectionDecrypter("EUC");
        var splitter = new MessageSplitter();
        var pending = new int[2];
        int frames = 0, events = 0, handshakeBytes = 0;
        splitter.Resync += (_, _, _) => throw new InvalidDataException("Game packet stream lost alignment");
        splitter.MessageReceived += message =>
        {
            int side = message.Direction == MessageDirection.ClientToServer ? 0 : 1;
            pending[side] -= message.Data.Count + 2;
            if (pending[side] < 0) throw new InvalidDataException("Inconsistent game packet length");
            if (side == 0) return;
            if (message.OpCode == decoder.DungeonMessage || message.OpCode == decoder.QuestBalloon)
            {
                if (!output.ObserveRk9(message.OpCode == decoder.QuestBalloon, message.Data.AsSpan(), clock.ElapsedMilliseconds))
                    throw new IOException("RK-9 event export failed");
                return;
            }
            var typed = decoder.Decode(message);
            if (typed is null) return;
            events++;
            if (diagnostics != null) diagnostics.Events = events;
            if (!output.Observe(typed, clock.ElapsedMilliseconds, message.Data.AsSpan()))
            {
                if (diagnostics != null) diagnostics.Stage = "event-export";
                throw new IOException("Event export rejected a decoded event");
            }
        };
        crypto.ClientToServerDecrypted += bytes =>
        {
            pending[0] += bytes.Length;
            splitter.ClientToServer(DateTime.UnixEpoch, bytes);
        };
        crypto.ServerToClientDecrypted += bytes =>
        {
            pending[1] += bytes.Length;
            splitter.ServerToClient(DateTime.UnixEpoch, bytes);
        };
        try
        {
            var header = new byte[2];
            while (true)
            {
                if (diagnostics != null) diagnostics.Stage = "frame-header";
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation, finish);
                deadline.CancelAfter(frameTimeout);
                try
                {
                    if (await stream.ReadAsync(header.AsMemory(0, 1), deadline.Token) == 0) break;
                }
                catch (OperationCanceledException) when (finish.IsCancellationRequested && !cancellation.IsCancellationRequested)
                {
                    break;
                }
                await stream.ReadExactlyAsync(header.AsMemory(1, 1), deadline.Token);
                int length = BinaryPrimitives.ReadUInt16LittleEndian(header);
                if (length < 2) throw new InvalidDataException("Invalid mirror frame length");
                byte[] frame = new byte[length];
                if (diagnostics != null) diagnostics.Stage = "frame-payload";
                await stream.ReadExactlyAsync(frame, deadline.Token);
                if (diagnostics != null) diagnostics.Stage = "decode";
                if (frame[0] is not (1 or 2)) throw new InvalidDataException("Invalid mirror direction");
                byte[] payload = frame[1..];
                cancellation.ThrowIfCancellationRequested();
                if (!crypto.Initialized)
                {
                    handshakeBytes += payload.Length;
                    if (handshakeBytes > 131072) throw new InvalidDataException("Mirror initialization limit exceeded");
                }
                frames++;
                if (diagnostics != null) diagnostics.Frames = frames;
                if (frame[0] == 1) crypto.ClientToServer(payload, 0);
                else crypto.ServerToClient(payload, 0);
                if (pending.Any(count => count > ushort.MaxValue))
                    throw new InvalidDataException("Game packet buffer limit exceeded");
            }
            cancellation.ThrowIfCancellationRequested();
            if (!crypto.Initialized || pending.Any(count => count != 0))
                throw new InvalidDataException("Incomplete mirror session");
            if (diagnostics != null) diagnostics.Stage = "disconnect";
            if (!output.Disconnect(clock.ElapsedMilliseconds))
                throw new IOException("Event export rejected disconnect");
            return new(frames, events);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested && !finish.IsCancellationRequested)
        {
            output.Invalidate();
            throw new TimeoutException("Mirror frame deadline exceeded");
        }
        catch
        {
            output.Invalidate();
            throw;
        }
    }
}
