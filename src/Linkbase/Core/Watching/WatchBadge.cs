namespace Linkbase.Core.Watching;

// The unread count the rail shows, kept for the circuit so a page that marks notifications read can tell the rail.
public sealed class WatchBadge(WatchRepository watches)
{
    public int Unread { get; private set; }

    public event Action? Changed;

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        int count;
        try
        {
            count = await watches.UnreadCountAsync(cancellationToken);
        }
        catch (Exception e) when (e is Npgsql.NpgsqlException or InvalidOperationException)
        {
            // A database that is unreachable or not migrated yet has no notifications. The home page says what's wrong.
            count = 0;
        }

        if (count != Unread)
        {
            Unread = count;
            Changed?.Invoke();
        }
    }
}
