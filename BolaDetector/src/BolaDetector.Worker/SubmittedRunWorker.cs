using BolaDetector.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BolaDetector.Worker;

internal sealed class WorkerSettings
{
    public int PollSeconds { get; init; } = 15;
    public int BatchSize { get; init; } = 20;
    public int MaxConcurrency { get; init; } = 2;

    public void Validate()
    {
        if (PollSeconds is < 1 or > 3600 || BatchSize is < 1 or > ISubmittedRunDiscovery.MaximumBatchSize ||
            MaxConcurrency is < 1 or > 16)
            throw new InvalidOperationException("Worker settings are outside the supported limits.");
    }
}

internal sealed class SubmittedRunWorker(IServiceScopeFactory scopes, WorkerSettings settings, TimeProvider clock,
    ILogger<SubmittedRunWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PollAsync(stoppingToken);
            }
            catch (Exception)
            {
                if (stoppingToken.IsCancellationRequested)
                    return;
                logger.LogWarning("Managed run polling failed.");
            }

            await Task.Delay(TimeSpan.FromSeconds(settings.PollSeconds), clock, stoppingToken);
        }
    }

    internal async Task PollAsync(CancellationToken token)
    {
        IReadOnlyList<SubmittedRunCandidate> batch;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var discovery = scope.ServiceProvider.GetRequiredService<ISubmittedRunDiscovery>();
            batch = await discovery.DiscoverAsync(settings.BatchSize, token);
        }

        var options = new ParallelOptions { MaxDegreeOfParallelism = settings.MaxConcurrency, CancellationToken = token };
        await Parallel.ForEachAsync(batch, options, async (candidate, itemToken) =>
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var coordinator = scope.ServiceProvider.GetRequiredService<IManagedRunCoordinator>();
                await coordinator.ProcessAsync(candidate, itemToken);
            }
            catch (OperationCanceledException) when (itemToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                logger.LogWarning("Managed run processing failed.");
                itemToken.ThrowIfCancellationRequested();
            }
        });
    }
}
