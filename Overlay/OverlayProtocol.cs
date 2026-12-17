using System.Text.Json;
using System.IO;

internal sealed record DisplayFrame(string Type, string StreamId, long Seq, string SessionId, long ZoneEpoch,
    int AreaId, string? Reason, string? Id, string? ActionId, int? Phase, string? Category,
    string? Text, long CreatedUtcMs, long ExpiresUtcMs)
{
    internal static readonly DisplayFrame Clear = new("clear", "", 0, "", 0, 0,
        null, null, null, null, null, null, 0, 0);
}

internal sealed class OverlayProtocol
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private string? stream, session;
    private long seq, epoch;
    private int area;
    private bool active;

    internal DisplayFrame Accept(ReadOnlySpan<byte> bytes)
    {
        using var doc = JsonDocument.Parse(bytes.ToArray());
        var root = doc.RootElement;
        if (!root.TryGetProperty("v", out var version) || version.GetInt32() != 1)
            throw new InvalidDataException("Overlay protocol version");
        var row = root.Deserialize<DisplayFrame>(Options) ?? throw new InvalidDataException();
        if (row.StreamId is not { Length: > 0 and <= 80 } ||
            row.SessionId is not { Length: > 0 and <= 80 } || row.ZoneEpoch < 1 ||
            row.AreaId < 0 || row.Seq != seq + 1 || stream != null && row.StreamId != stream)
            throw new InvalidDataException("Overlay sequence or envelope");
        if (row.Type == "reset")
        {
            if (row.Reason is not ("initial" or "zone" or "zone-clear" or "disconnect" or "invalidated") ||
                session == row.SessionId && row.ZoneEpoch < epoch)
                throw new InvalidDataException("Overlay reset");
            stream = row.StreamId;
            session = row.SessionId;
            epoch = row.ZoneEpoch;
            area = row.AreaId;
            active = row.Reason is "initial" or "zone";
        }
        else if (row.Type != "alert" || !active || session != row.SessionId || epoch != row.ZoneEpoch || area != row.AreaId ||
            row.Id is not { Length: > 0 and <= 128 } || row.ActionId?.Length > 128 ||
            row.Text is not { Length: > 0 and <= 4096 } || row.Category is not { Length: > 0 and <= 48 } ||
            row.CreatedUtcMs <= 0 || row.ExpiresUtcMs <= row.CreatedUtcMs || row.ExpiresUtcMs - row.CreatedUtcMs > 10000)
            throw new InvalidDataException("Stale or invalid overlay alert");
        seq = row.Seq;
        return row;
    }
}
