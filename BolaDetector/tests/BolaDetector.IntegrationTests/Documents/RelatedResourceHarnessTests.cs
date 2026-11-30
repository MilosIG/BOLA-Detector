using BolaDetector.Application;
using BolaDetector.Engine;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

public class RelatedResourceHarnessTests
{
    private static readonly RelatedResourceSequence Sequence = new(
        [new("parent", RelatedResourceType.Document), new("child", RelatedResourceType.Attachment)],
        [new("child", "parent", ResourceRelationshipKind.ParentChild)],
        [
            new("parent", RelatedResourceOperation.Create, 1),
            new("child", RelatedResourceOperation.Create, 10),
            new("child", RelatedResourceOperation.Observe),
            new("child", RelatedResourceOperation.Update, 20),
            new("child", RelatedResourceOperation.Observe)
        ]);

    [Test]
    public async Task Session_RequiresAnExistingParentAndKeepsCorrelationTombstones()
    {
        var factory = new InMemoryRelatedResourceSessions();
        var session = factory.Open();
        var other = factory.Open();
        var token = CancellationToken.None;
        var parent = (await session.CreateAsync(new(Guid.NewGuid(), RelatedResourceType.Document, null, 1), token)).State!;
        var intent = new ResourceCreationIntent(Guid.NewGuid(), RelatedResourceType.Attachment, parent.Identity, 10);

        Assert.That((await other.CreateAsync(intent, token)).Outcome, Is.EqualTo(RelatedCreationOutcome.Rejected));
        var created = await session.CreateAsync(intent, token);
        var child = created.State!;
        var recovered = await session.RecoverAsync(intent, token);
        Assert.That(recovered, Is.EqualTo(created));
        Assert.That(await session.CreateAsync(intent, token), Is.EqualTo(created));
        Assert.That((await session.CreateAsync(intent with { Value = 11 }, token)).Outcome, Is.EqualTo(RelatedCreationOutcome.Rejected));
        Assert.That((await other.RecoverAsync(intent, token)).Outcome, Is.EqualTo(RelatedCreationOutcome.Unconfirmed));
        Assert.That((await session.ObserveAsync(child.Identity, token)).State!.Parent, Is.EqualTo(parent.Identity));
        Assert.That(await other.DeleteAsync(child.Identity, token), Is.False);
        Assert.That(await session.DeleteAsync(parent.Identity, token), Is.False);

        Assert.That(await session.UpdateAsync(child.Identity, 20, token), Is.True);
        Assert.That((await session.ObserveAsync(child.Identity, token)).State!.Value, Is.EqualTo(20));
        Assert.That(child.Value, Is.EqualTo(10));

        Assert.That(await session.DeleteAsync(child.Identity, token), Is.True);
        Assert.That(await session.DeleteAsync(parent.Identity, token), Is.True);
        Assert.That((await session.CreateAsync(intent, token)).Outcome, Is.EqualTo(RelatedCreationOutcome.Rejected));
        Assert.That((await session.ObserveAsync(child.Identity, token)).Availability, Is.EqualTo(ResourceAvailability.Absent));
        Assert.That((await session.ObserveAsync(parent.Identity, token)).Availability, Is.EqualTo(ResourceAvailability.Absent));
    }

    [Test]
    public async Task Composition_ResolvesIndependentSessionsForRepeatedExecutions()
    {
        using var provider = new ServiceCollection().AddRelatedResourceSequences().BuildServiceProvider();
        var executor = provider.GetRequiredService<IRelatedResourceSequenceExecutor>();
        var runs = await Task.WhenAll(
            Task.Run(() => executor.ExecuteAsync(Sequence, CancellationToken.None)),
            Task.Run(() => executor.ExecuteAsync(Sequence, CancellationToken.None)));
        var first = runs[0];
        var second = runs[1];

        Assert.That(first.ExecutionId, Is.Not.EqualTo(second.ExecutionId));
        Assert.That(first.Resources.Select(resource => resource.Identity).Intersect(second.Resources.Select(resource => resource.Identity)), Is.Empty);
        Assert.That(first.Resources.Select(resource => resource.CreationKey).Intersect(second.Resources.Select(resource => resource.CreationKey)), Is.Empty);
        foreach (var result in runs)
        {
            Assert.That(result.Succeeded, Is.True);
            Assert.That(result.Resources[1].Observations[1].ParentVerified, Is.True);
            Assert.That(result.Resources[1].Observations[1].Comparison, Is.EqualTo(ResourceComparison.Modified));
            Assert.That(result.Resources.Select(resource => resource.Cleanup), Is.All.EqualTo(ResourceCleanupStatus.Completed));
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Execute_WhenChildCreateReplyIsLost_CleansOnlyAfterVerifiedRecovery(bool canRecover)
    {
        var session = new LostChildResponse(new InMemoryRelatedResourceSessions().Open(), canRecover);
        var executor = new RelatedResourceSequenceExecutor(session);
        var token = CancellationToken.None;

        var result = await executor.ExecuteAsync(Sequence, token);

        Assert.That(result.Failure, Is.EqualTo("CreateUnconfirmed"));
        Assert.That(result.Resources[1].Recovered, Is.EqualTo(canRecover));
        Assert.That(result.HasUnresolvedCleanup, Is.EqualTo(!canRecover));
        var expected = canRecover ? ResourceAvailability.Absent : ResourceAvailability.Present;
        Assert.That((await session.ObserveAsync(result.Resources[0].Identity!, token)).Availability, Is.EqualTo(expected));
        Assert.That((await session.ObserveAsync(session.Child!, token)).Availability, Is.EqualTo(expected));
    }

    private sealed class LostChildResponse(IRelatedResourceSession inner, bool canRecover)
        : IRelatedResourceSessionFactory, IRelatedResourceSession
    {
        public string Owner => inner.Owner;
        public string Organization => inner.Organization;
        public ResourceIdentity? Child { get; private set; }
        public IRelatedResourceSession Open() => this;

        public async Task<RelatedCreation> CreateAsync(ResourceCreationIntent intent, CancellationToken cancellationToken)
        {
            var result = await inner.CreateAsync(intent, cancellationToken);
            if (intent.Type != RelatedResourceType.Attachment)
                return result;

            Child = result.State!.Identity;
            throw new IOException();
        }

        public Task<RelatedCreation> RecoverAsync(ResourceCreationIntent intent, CancellationToken cancellationToken) =>
            canRecover ? inner.RecoverAsync(intent, cancellationToken) : Task.FromResult(new RelatedCreation(RelatedCreationOutcome.Unconfirmed));

        public Task<ResourceObservation> ObserveAsync(ResourceIdentity identity, CancellationToken cancellationToken) =>
            inner.ObserveAsync(identity, cancellationToken);

        public Task<bool> UpdateAsync(ResourceIdentity identity, int value, CancellationToken cancellationToken) =>
            inner.UpdateAsync(identity, value, cancellationToken);

        public Task<bool> DeleteAsync(ResourceIdentity identity, CancellationToken cancellationToken) =>
            inner.DeleteAsync(identity, cancellationToken);
    }
}
