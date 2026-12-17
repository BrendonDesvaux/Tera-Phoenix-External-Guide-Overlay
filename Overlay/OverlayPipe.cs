using System.IO;
using System.IO.Pipes;
using System.Text.Json;

internal static class OverlayPipe
{
    internal static async Task Listen(string name, UiInbox inbox, CancellationToken token, Action ready)
    {
        if (name.Length is < 1 or > 80 || name.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch != '-'))
            throw new ArgumentException("Invalid overlay pipe name", nameof(name));
        byte[] chunk = new byte[4096], line = new byte[16384];
        bool announced = false;
        while (!token.IsCancellationRequested)
        {
            // Node uses a duplex Windows handle. This endpoint only reads.
            using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 4096, 0);
            if (!announced) { ready(); announced = true; }
            try
            {
                await pipe.WaitForConnectionAsync(token);
                var protocol = new OverlayProtocol();
                int size = 0, read;
                while ((read = await pipe.ReadAsync(chunk.AsMemory(), token)) > 0)
                {
                    for (int i = 0; i < read; i++)
                    {
                        if (chunk[i] == 10)
                        {
                            if (!inbox.Offer(protocol.Accept(line.AsSpan(0, size))))
                                throw new InvalidDataException("Overlay queue saturated");
                            size = 0;
                        }
                        else
                        {
                            if (size == line.Length) throw new InvalidDataException("Overlay line limit");
                            line[size++] = chunk[i];
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or FormatException or JsonException or OperationCanceledException) { }
            finally { inbox.Offer(DisplayFrame.Clear); }
        }
    }
}
