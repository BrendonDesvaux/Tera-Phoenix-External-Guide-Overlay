internal sealed class UiInbox(Action wake, int capacity = 64)
{
    private readonly Queue<DisplayFrame> queue = new(capacity);
    private readonly object gate = new();
    private bool scheduled, blocked;
    internal int HighWater { get; private set; }
    internal int Overflows { get; private set; }

    internal bool Offer(DisplayFrame row)
    {
        bool notify;
        bool accepted = true;
        lock (gate)
        {
            if (row.Type is "reset" or "clear")
            {
                queue.Clear();
                blocked = false;
            }
            if (blocked) return false;
            if (queue.Count == capacity)
            {
                queue.Clear();
                queue.Enqueue(DisplayFrame.Clear);
                blocked = true;
                Overflows++;
                accepted = false;
            }
            else queue.Enqueue(row);
            HighWater = Math.Max(HighWater, queue.Count);
            notify = !scheduled;
            scheduled = true;
        }
        if (notify) wake();
        return accepted;
    }

    internal DisplayFrame[] Drain()
    {
        lock (gate)
        {
            var batch = queue.ToArray();
            queue.Clear();
            scheduled = false;
            return batch;
        }
    }
}
