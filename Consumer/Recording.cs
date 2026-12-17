using System.IO;

internal static class Recording
{
    internal static Task Publish(string destination, Action<EventExport> feed) =>
        Publish(destination, writer => { feed(writer); return Task.CompletedTask; });

    internal static async Task Publish(string destination, Func<EventExport, Task> feed, LivePipe? live = null)
    {
        destination = Path.GetFullPath(destination);
        string staged = destination + "." + Guid.NewGuid().ToString("N") + ".partial";
        bool created = false;
        try
        {
            await using (var stream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.Asynchronous))
            {
                created = true;
                var writer = new EventExport(stream, 256, live);
                try { await feed(writer); }
                catch
                {
                    writer.Invalidate();
                    await writer.Close();
                    throw;
                }
                if (!await writer.Close()) throw new IOException("Incomplete event recording");
            }
            File.Move(staged, destination);
        }
        finally
        {
            if (created) File.Delete(staged);
        }
    }
}
