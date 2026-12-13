using BolaDetector.Application;
using NUnit.Framework;

namespace BolaDetector.UnitTests.Projects;

public sealed class ManagedCoordinatorTests
{
    [TestCase(true)]
    [TestCase(false)]
    public async Task MissingOrUnavailableDispatcherStopsBeforePreparation(bool missing)
    {
        var coordinator = new CoordinateManagedRun(null!, missing ? null : new Unavailable());
        await coordinator.ProcessAsync(new("owner", Guid.NewGuid(), Guid.NewGuid()), default);
    }

    [Test]
    public void ShutdownPrecedesReadinessCheck()
    {
        var coordinator = new CoordinateManagedRun(null!);
        Assert.CatchAsync<OperationCanceledException>(() =>
            coordinator.ProcessAsync(new("owner", Guid.NewGuid(), Guid.NewGuid()), new CancellationToken(true)));
    }

    private sealed class Unavailable : IManagedRunDispatcher
    {
        public bool IsReady => false;
        public Task DispatchAsync(SubmittedRunCandidate candidate, OfflineRunPlan plan, CancellationToken token) =>
            throw new AssertionException("Dispatch is disabled.");
    }
}
