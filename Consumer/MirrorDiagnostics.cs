using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;

internal sealed class MirrorDiagnostics
{
    internal string Stage = "prepare";
    internal int Frames, Events;

    // Exception messages, source file paths and network payloads are intentionally excluded.
    internal string Failure(Exception error, TcpClient? client, LivePipe? pipe)
    {
        var causes = new List<object>();
        for (Exception? ex = error; ex != null; ex = ex.InnerException)
        {
            var stack = new StackTrace(ex, false).GetFrames().Select(frame =>
            {
                var method = frame.GetMethod();
                return method?.DeclaringType?.FullName + "." + method?.Name;
            });
            causes.Add(new { type = ex.GetType().FullName, ex.HResult,
                socketError = (ex as SocketException)?.SocketErrorCode.ToString(), stack });
        }
        var stats = pipe?.Stats;
        return JsonSerializer.Serialize(new { type = "mirror-failure", stage = Stage, frames = Frames,
            typedEvents = Events, socketConnectedSnapshot = client?.Connected,
            pipe = stats is { } p ? new { hasReader = pipe!.HasReader, p.Published, p.Resets, p.Overflows, p.HighWater } : null,
            causes });
    }
}
