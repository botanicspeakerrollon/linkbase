namespace Linkbase.Core.Refresh;

// Runs the refresh pass in the background on every instance, like ChangeDispatcherService. Which rows an instance takes is settled
// in the database (see PropertyRefreshRunner), so running several is safe. Refresh:Enabled false turns it off, for a copy of a
// production database that shouldn't call the real sources.
public sealed class PropertyRefreshService(RefreshCoordinator coordinator, ILogger<PropertyRefreshService> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await coordinator.Runner.RunOnceAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning(e, "A property refresh pass failed; the next one starts in {Seconds} seconds.", Interval.TotalSeconds);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
