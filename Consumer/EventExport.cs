using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading.Channels;
using Tera.Game;
using Tera.Game.Messages;

internal sealed class EventExport
{
    // Observe and transition calls belong to the single, ordered decoder loop.
    private readonly Stream? destination;
    private readonly LivePipe? live;
    private readonly Channel<Dictionary<string, object?>> queue;
    private readonly Task<bool> completion;
    private Task<bool>? result;
    private string? session;
    private int area;
    private long epoch, seq, previousMs;
    private bool active;
    private volatile bool invalid, closed;

    internal EventExport(Stream? destination, int capacity, LivePipe? live = null)
    {
        this.destination = destination;
        this.live = live;
        queue = Channel.CreateBounded<Dictionary<string, object?>>(capacity);
        completion = destination == null ? Task.FromResult(true) : Task.Run(Write);
    }

    private static object Position(Vector3f vector) => new { vector.X, vector.Y, vector.Z };
    private static string GameId(EntityId entity) => entity.Id.ToString(CultureInfo.InvariantCulture);

    internal bool Observe(ParsedMessage? message, long atMs, ReadOnlySpan<byte> packet = default)
    {
        if (closed || invalid) return false;
        switch (message)
        {
            case S_LOAD_TOPO topo:
                if (session is null)
                {
                    session = Guid.NewGuid().ToString("N");
                    epoch = seq = previousMs = 0;
                }
                active = true;
                area = topo.AreaId;
                epoch++;
                return Enqueue("S_LOAD_TOPO", atMs, new() { ["position"] = Position(topo.Position), ["quick"] = null });
            case SpawnNpcServerMessage npc when active:
                return Enqueue("S_SPAWN_NPC", atMs, new()
                {
                    ["gameId"] = GameId(npc.Id), ["npcArea"] = npc.NpcArea, ["npcId"] = npc.NpcId,
                    ["position"] = Position(npc.Position), ["headingRaw"] = npc.Heading.Raw, ["npcFlags"] = PacketDetails.Npc(packet)
                });
            case S_ACTION_STAGE action when active:
                var details = PacketDetails.Action(packet);
                return Enqueue("S_ACTION_STAGE", atMs, new()
                {
                    ["gameId"] = GameId(action.Entity), ["skillId"] = action.SkillId, ["stage"] = action.Stage,
                    ["model"] = action.Model, ["position"] = Position(action.Position),
                    ["headingRaw"] = action.Heading.Raw, ["animation"] = details.Animation,
                    ["skillRaw"] = details.SkillRaw?.ToString(CultureInfo.InvariantCulture)
                });
            default:
                return true;
        }
    }

    internal bool ObserveRk9(bool balloon, ReadOnlySpan<byte> packet, long atMs)
    {
        if (!active || area != 9935) return true;
        const int offsetField = 2;
        int fixedLength = balloon ? 12 : 13;
        if (packet.Length < fixedLength) return true;
        int offset = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(packet[offsetField..]) - 2;
        if (offset < fixedLength || offset > packet.Length - 2) return true;
        var body = packet[offset..];
        int length = 0;
        while (length + 1 < body.Length && length < 512 && (body[length] != 0 || body[length + 1] != 0))
            length += 2;
        if (length + 1 >= body.Length || length == 512) return true;
        var message = System.Text.Encoding.Unicode.GetString(body[..length]);
        var match = System.Text.RegularExpressions.Regex.Match(message,
            balloon ? @"@(?:monsterBehavior|dungeon):(93530[123])(?![0-9])" : @"@dungeon:(99353(?:0[234]|1[12]))(?![0-9])");
        if (!match.Success) return true;
        var row = new Dictionary<string, object?> { ["messageId"] = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) };
        if (balloon)
        {
            ulong source = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(packet[4..]);
            if (source == 0) return true;
            row["source"] = source.ToString(CultureInfo.InvariantCulture);
        }
        return Enqueue(balloon ? "S_QUEST_BALLOON" : "S_DUNGEON_EVENT_MESSAGE", atMs, row);
    }

    internal bool ClearZone(long atMs)
    {
        if (closed || invalid) return false;
        if (!active) return true;
        active = false;
        return Enqueue("zone-clear", atMs, new());
    }

    internal bool Disconnect(long atMs)
    {
        if (closed || invalid) return false;
        if (session is null) return true;
        bool accepted = Enqueue("disconnect", atMs, new());
        session = null;
        active = false;
        return accepted;
    }

    private bool Enqueue(string type, long atMs, Dictionary<string, object?> row)
    {
        if (atMs < previousMs || atMs > 9007199254740991L || area < 0 ||
            row.TryGetValue("gameId", out var id) && Equals(id, "0") ||
            row.TryGetValue("stage", out var stage) && stage is uint value && value > int.MaxValue)
        {
            Invalidate();
            return false;
        }
        row["v"] = 1;
        row["type"] = type;
        row["sessionId"] = session;
        row["seq"] = ++seq;
        row["atMs"] = previousMs = atMs;
        row["areaId"] = area;
        row["zoneEpoch"] = epoch;
        if (destination == null || queue.Writer.TryWrite(row))
        {
            live?.Offer(row);
            return true;
        }
        Invalidate();
        return false;
    }

    internal void Invalidate()
    {
        invalid = true;
        live?.Invalidate();
        queue.Writer.TryComplete();
    }

    internal Task<bool> Close()
    {
        if (result != null) return result;
        if (session is not null) Invalidate();
        closed = true;
        queue.Writer.TryComplete();
        return result = destination == null ? Task.FromResult(!invalid) : completion;
    }

    private async Task<bool> Write()
    {
        int bytes = 0;
        try
        {
            await foreach (var row in queue.Reader.ReadAllAsync())
            {
                if (invalid) return false;
                var json = JsonSerializer.SerializeToUtf8Bytes(row);
                bytes += json.Length + 1;
                if (json.Length > 16384 || bytes > 4194304)
                {
                    Invalidate();
                    return false;
                }
                await destination!.WriteAsync(json.AsMemory());
                await destination.WriteAsync(new byte[] { 10 }.AsMemory());
            }
            if (invalid || bytes == 0) return false;
            await destination!.FlushAsync();
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or UnauthorizedAccessException or ArgumentException)
        {
            Invalidate();
            return false;
        }
    }
}
