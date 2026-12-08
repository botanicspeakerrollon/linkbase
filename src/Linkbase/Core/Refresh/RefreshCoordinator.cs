using Linkbase.Core.Hooks;
using Linkbase.Core.Models;

namespace Linkbase.Core.Refresh;

// The one runner of this instance, shared by the background service and a person's own requests (Refresh now, the refresh
// command), so both pace calls to a source together. Refresh now runs here, apart from the page that asked, until it has asked
// about every record or the app stops; what it hasn't reached then is asked on its own schedule.
public sealed class RefreshCoordinator(
    ModelCatalog catalog, RefreshSources sources, IEnumerable<IRefreshSourceKind> kinds, TimeProvider time, ILogger<RefreshCoordinator> logger)
    : IDisposable
{
    private readonly HashSet<(string Model, string Field)> _running = [];
    private readonly CancellationTokenSource _stopping = new();

    public IReadOnlyList<IRefreshSourceKind> Kinds { get; } = kinds.ToList();

    public PropertyRefreshRunner Runner { get; } = new(
        () => catalog.Models.Select(m => m.Key).ToList(), ModelContexts.Open(catalog), sources, kinds.ToList(), time, logger);

    // False when that field of that model is already being asked for.
    public bool Start(string model, string field)
    {
        lock (_running)
        {
            if (!_running.Add((model, field)))
            {
                return false;
            }
        }

        var stopping = _stopping.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                var asked = await Runner.RunModelAsync(model, field, true, int.MaxValue, stopping);
                logger.LogInformation("Refresh now asked {Count} records for {Field} on {Model}.", asked, field, model);
            }
            catch (OperationCanceledException)
            {
                // The app is stopping.
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "Refresh now of {Field} on {Model} failed.", field, model);
            }
            finally
            {
                lock (_running)
                {
                    _running.Remove((model, field));
                }
            }
        }, CancellationToken.None);
        return true;
    }

    public bool IsRunning(string model, string field)
    {
        lock (_running)
        {
            return _running.Contains((model, field));
        }
    }

    public void Dispose()
    {
        _stopping.Cancel();
        _stopping.Dispose();
    }
}
