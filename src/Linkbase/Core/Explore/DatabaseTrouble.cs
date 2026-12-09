using System.Data.Common;

namespace Linkbase.Core.Explore;

// A database that is down, slow or out of connections. Under load a query passes its timeout, or a new connection can't be
// made, and the exception reaches the page. An exception nobody catches in a Blazor Server page ends the person's circuit,
// so they lose the page and what they were doing. Explore catches these instead, says so, and leaves the page as it was.
public static class DatabaseTrouble
{
    public const string Message = "The database is busy or didn't answer, so that didn't happen. Nothing was lost. Try again in a moment.";

    // Entity Framework wraps a transient failure in an InvalidOperationException after its retries, with the real cause
    // inside, so the whole chain is looked at. A cancelled lookup is somebody typing on, not trouble.
    public static bool Is(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is OperationCanceledException)
            {
                return false;
            }

            if (e is DbException or TimeoutException)
            {
                return true;
            }
        }

        return false;
    }
}
