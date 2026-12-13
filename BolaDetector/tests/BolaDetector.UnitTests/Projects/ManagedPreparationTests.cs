using BolaDetector.Application;
using NUnit.Framework;

namespace BolaDetector.UnitTests.Projects;

public sealed class ManagedPreparationTests
{
    [TestCase("project", PreparationStatus.Missing)]
    [TestCase("run", PreparationStatus.Missing)]
    [TestCase("historical", PreparationStatus.Missing)]
    [TestCase("running", PreparationStatus.NotSubmitted)]
    [TestCase("completed", PreparationStatus.NotSubmitted)]
    [TestCase("failure", PreparationStatus.Unavailable)]
    public async Task RejectsBeforeConfigurationOrClaim(string mode, PreparationStatus status)
    {
        var service = Service(new Reader(mode));
        var result = await service.PrepareAndClaimAsync("owner", Guid.NewGuid(), Guid.NewGuid(), default);
        Assert.That(result, Is.EqualTo(new ManagedPreparation(status)));
        Assert.That(result.ToString(), Does.Not.Contain("sensitive"));
    }

    [Test]
    public void PropagatesCancellationDuringLookup()
    {
        using var source = new CancellationTokenSource();
        var service = Service(new Reader("cancel", source));
        Assert.CatchAsync<OperationCanceledException>(() =>
            service.PrepareAndClaimAsync("owner", Guid.NewGuid(), Guid.NewGuid(), source.Token));
    }

    private static PrepareManagedDetectionRun Service(Reader reader) =>
        new(new(reader), null!, null!, null!, null!);

    private sealed class Reader(string mode, CancellationTokenSource? source = null) : IDetectionRunReader
    {
        public Task<SubmittedDetectionRun?> FindAsync(string owner, Guid project, Guid run, CancellationToken token)
        {
            source?.Cancel();
            token.ThrowIfCancellationRequested();
            if (mode == "failure")
                throw new InvalidOperationException("sensitive");
            return Task.FromResult<SubmittedDetectionRun?>(new(mode == "project" ? Guid.Empty : project,
                mode == "run" ? Guid.Empty : run, mode == "historical" ? mode : "managed",
                mode is "running" or "completed" ? mode : "submitted", 1, 1, null, DateTime.UtcNow, null, null));
        }

        public Task<IReadOnlyList<SubmittedDetectionRun>> ListAsync(string owner, Guid project,
            DetectionRunQuery query, CancellationToken token) => throw new NotSupportedException();
    }
}
