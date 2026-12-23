using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Claims.Infrastructure.Workers;

/// <summary>A unit of background work. Returns how many items it handled.</summary>
public interface IPeriodicJob
{
    Task<int> RunAsync(CancellationToken cancellationToken);
}

public sealed record WorkerSchedule<TJob>(TimeSpan Interval);

/// <summary>Runs a job in a fresh scope on a fixed interval. A failed run is logged and the next one still happens.</summary>
public sealed class PeriodicWorker<TJob>(IServiceScopeFactory scopes, WorkerSchedule<TJob> schedule, TimeProvider clock, ILogger<PeriodicWorker<TJob>> logger)
    : BackgroundService
    where TJob : IPeriodicJob
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(schedule.Interval, clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<TJob>().RunAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Background job {Job} failed and will run again in {Interval}", typeof(TJob).Name, schedule.Interval);
            }
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
