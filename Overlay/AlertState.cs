internal sealed record Alert(string Id, string Category, string Text, long Due);

internal sealed class AlertState
{
    internal const int MaxVisible = 5;
    private readonly List<Alert> alerts = new(MaxVisible);
    private readonly HashSet<string> seen = new(StringComparer.Ordinal);
    private readonly Queue<string> recent = new();
    internal IReadOnlyList<Alert> Alerts => alerts;
    internal string? Session { get; private set; }
    internal long Epoch { get; private set; }
    internal int Area { get; private set; }
    internal bool Visible => alerts.Count != 0;
    internal long? NextDue => alerts.Count == 0 ? null : alerts.Min(item => item.Due);

    internal void Reset(string? session, long epoch, int area = 0)
    {
        alerts.Clear();
        seen.Clear();
        recent.Clear();
        Session = session;
        Epoch = epoch;
        Area = area;
    }

    private static bool IsNavigation(string category) => category is "dungeon-enter" or "dungeon-present";

    internal bool Add(string id, string category, string text, long due, long now)
    {
        if (Session is null || due <= now || text.Length is 0 or > 4096 || !seen.Add(id)) return false;
        recent.Enqueue(id);
        if (recent.Count > 256) seen.Remove(recent.Dequeue());
        Expire(now);
        bool navigation = IsNavigation(category);
        if (navigation && alerts.Any(alert => !IsNavigation(alert.Category))) return false;
        alerts.RemoveAll(alert => IsNavigation(alert.Category));
        if (alerts.Count == MaxVisible) alerts.RemoveAt(0);
        alerts.Add(new(id, category, text, due));
        return true;
    }

    internal bool Expire(long now) => alerts.RemoveAll(item => item.Due <= now) != 0;
}
