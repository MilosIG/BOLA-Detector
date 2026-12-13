using System.Collections.Concurrent;
using BolaDetector.Application;
using BolaDetector.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

public sealed class SubmittedRunWorkerTests
{
    [TestCase(0, 2, 1)]
    [TestCase(3601, 2, 1)]
    [TestCase(1, 0, 1)]
    [TestCase(1, 101, 1)]
    [TestCase(1, 1, 0)]
    [TestCase(1, 1, 17)]
    public void InvalidSettingsRejectStartup(int seconds, int size, int concurrency)
    {
        var settings = new WorkerSettings { PollSeconds = seconds, BatchSize = size, MaxConcurrency = concurrency };
        Assert.Throws<InvalidOperationException>(settings.Validate);
    }

    [Test]
    public async Task ShutdownCancelsAndAwaitsIndependentScopesWithoutStartingQueuedWork()
    {
        var probe = new Probe();
        await using var provider = Services(probe);
        using var worker = WorkerFor(provider, probe);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await worker.StartAsync(default);
        await probe.TwoActive.Task.WaitAsync(timeout.Token);
        Assert.That(probe.Delay.Task.IsCompleted, Is.False, "The inter-poll delay must follow active work.");
        var shutdown = worker.StopAsync(timeout.Token);
        try
        {
            await probe.Cancelled.Task.WaitAsync(timeout.Token);
            Assert.That(shutdown.IsCompleted, Is.False);
            Assert.That(probe.Instances.Distinct().Count(), Is.EqualTo(2));
        }
        finally
        {
            probe.Release.TrySetResult();
            await shutdown;
        }
        Assert.That(probe.Instances.Count, Is.EqualTo(2));
        Assert.That(probe.Disposed, Is.EqualTo(2));
        Assert.That(probe.Polls, Is.EqualTo(1));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task FailureIsSanitizedAndNextPollWaitsForClock(bool discoveryFails)
    {
        var probe = new Probe { DiscoveryFails = discoveryFails, ProcessingFails = true };
        await using var provider = Services(probe);
        using var worker = WorkerFor(provider, probe);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await worker.StartAsync(default);
        var tick = await probe.Delay.Task.WaitAsync(timeout.Token);
        Assert.That(probe.Polls, Is.EqualTo(1));
        Assert.That(probe.Messages, Is.Not.Empty);
        Assert.That(string.Join(" ", probe.Messages), Does.Not.Contain("sensitive"));
        Assert.That(probe.Interval, Is.EqualTo(TimeSpan.FromSeconds(15)));
        tick();
        await probe.SecondPoll.Task.WaitAsync(timeout.Token);
        await worker.StopAsync(timeout.Token);
        Assert.That(probe.Polls, Is.EqualTo(2));
    }

    private static SubmittedRunWorker WorkerFor(ServiceProvider provider, Probe probe) =>
        new(provider.GetRequiredService<IServiceScopeFactory>(), new WorkerSettings { BatchSize = 4 }, probe, probe);

    private static ServiceProvider Services(Probe probe) => new ServiceCollection()
        .AddSingleton(probe)
        .AddSingleton<ISubmittedRunDiscovery>(probe)
        .AddScoped<IManagedRunCoordinator, Item>()
        .BuildServiceProvider(validateScopes: true);

    private sealed class Item(Probe probe) : IManagedRunCoordinator, IAsyncDisposable
    {
        public async Task ProcessAsync(SubmittedRunCandidate candidate, CancellationToken token)
        {
            if (probe.ProcessingFails)
                throw new InvalidOperationException("sensitive");
            probe.Instances.Add(this);
            using var registration = token.Register(() => probe.Cancelled.TrySetResult());
            if (probe.Instances.Count == 2)
                probe.TwoActive.TrySetResult();
            await probe.Release.Task;
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref probe.Disposed);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Probe : TimeProvider, ISubmittedRunDiscovery, ILogger<SubmittedRunWorker>
    {
        internal bool DiscoveryFails, ProcessingFails;
        internal int Polls, Disposed;
        internal TimeSpan Interval;
        internal readonly ConcurrentBag<Item> Instances = [];
        internal readonly ConcurrentBag<string> Messages = [];
        internal readonly TaskCompletionSource TwoActive = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource SecondPoll = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<Action> Delay = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<IReadOnlyList<SubmittedRunCandidate>> DiscoverAsync(int take, CancellationToken token)
        {
            if (Interlocked.Increment(ref Polls) == 2)
                SecondPoll.TrySetResult();
            if (DiscoveryFails)
                throw new InvalidOperationException("sensitive");
            return Task.FromResult<IReadOnlyList<SubmittedRunCandidate>>(Enumerable.Range(0, take)
                .Select(_ => new SubmittedRunCandidate("owner", Guid.NewGuid(), Guid.NewGuid())).ToArray());
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Interval = dueTime;
            Delay.TrySetResult(() => callback(state));
            return new Timer(callback, state, Timeout.Infinite, Timeout.Infinite);
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception) + exception);
    }
}
