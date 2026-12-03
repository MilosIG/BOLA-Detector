using BolaDetector.Application;
using BolaDetector.Engine;
using NUnit.Framework;

namespace BolaDetector.UnitTests;

public class RelatedResourceSequenceTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void Execute_WhenOwnerAssignmentIsInvalid_DoesNotMutateResources(bool wrongSession)
    {
        var existing = new Harness();
        var scopes = new OwnerSessions(existing);
        var organization = Guid.NewGuid();
        var alice = new ConfiguredIdentity("alice", new(Guid.NewGuid(), organization, "member", "env:ALICE_TEST_USER"));
        var bob = new ConfiguredIdentity("bob", new(Guid.NewGuid(), organization, "member", "env:BOB_TEST_USER"));
        var model = ValidatedDetectionConfiguration.Create(new DetectionConfiguration
        {
            Identities = [alice, bob],
            Resources = [new("planning-document", alice.Identity.Id, organization, "document")],
            Operations = [new(new("read", "GET", "/documents/{id}"), "document", "read")],
            Rules = [new("document", "read", true, true)],
            ProtectedProperties = ["title"]
        });
        var owners = System.Collections.Immutable.ImmutableDictionary<string, ConfiguredIdentity>.Empty
            .Add("parent", alice).Add("child", wrongSession ? alice : bob);
        var executor = new RelatedResourceSequenceExecutor(existing, scopes);
        var sequence = Sequence with { Steps = [.. Sequence.Steps.Take(3)] };

        if (wrongSession)
            Assert.ThrowsAsync<InvalidOperationException>(() => executor.ExecuteAsync(sequence, owners, model,
                (_, _) => Task.CompletedTask, CancellationToken.None));
        else
            Assert.ThrowsAsync<ArgumentException>(() => executor.ExecuteAsync(sequence, owners, model,
                (_, _) => Task.CompletedTask, CancellationToken.None));

        Assert.That(scopes.Models, Is.EqualTo(wrongSession ? new[] { model } : Array.Empty<ValidatedDetectionConfiguration>()));
        Assert.That(existing.Operations, Is.Empty);
    }

    [TestCase("execution")]
    [TestCase("parent")]
    [TestCase("resource")]
    [TestCase("correlation")]
    public async Task ExecuteRuntime_WhenMutationBindingDoesNotMatchRegistry_OnlyCleanupDeletes(string mismatch)
    {
        var session = new Harness();
        var organization = Guid.NewGuid();
        var owner = new ConfiguredIdentity(session.Owner, new(Guid.NewGuid(), organization, "member", "env:TEST_OWNER"));
        var model = ValidatedDetectionConfiguration.Create(new DetectionConfiguration
        {
            Identities = [owner],
            Resources = [new("planning-document", owner.Identity.Id, organization, "document")],
            Operations = [new(new("read", "GET", "/documents/{id}"), "document", "read")],
            Rules = [new("document", "read", true, true)],
            ProtectedProperties = ["title"]
        });
        var owners = System.Collections.Immutable.ImmutableDictionary<string, ConfiguredIdentity>.Empty
            .Add("parent", owner).Add("child", owner);
        var executor = new RelatedResourceSequenceExecutor(session, new OwnerSessions(session));
        var sequence = Sequence with { Steps = [.. Sequence.Steps.Take(3)] };

        var result = await executor.ExecuteRuntimeAsync(sequence, owners, model, async (live, mutate, _) =>
        {
            var child = live.Resources[1];
            var binding = new LifecycleResourceBinding(live.ExecutionId, child.Definition.Id, child.Identity!,
                session.Owner, session.Organization, live.Resources[0].Identity, child.CreationKey, child.LastConfirmedState!.Order);
            binding = mismatch switch
            {
                "execution" => binding with { ExecutionId = Guid.NewGuid() },
                "parent" => binding with { Parent = null },
                "resource" => binding with { Identity = new(Guid.NewGuid(), RelatedResourceType.Attachment) },
                _ => binding with { CreationKey = Guid.NewGuid() }
            };

            var rejected = await mutate(new(binding, RelatedResourceOperation.Delete, null));

            Assert.That(rejected.OperationOrder, Is.Null);
            Assert.That(rejected.Diagnostic, Is.EqualTo("InvalidLiveMutationBinding"));
            Assert.That(session.Operations, Does.Not.Contain("delete:Attachment"));
        }, CancellationToken.None);

        Assert.That(result.Succeeded, Is.True);
        Assert.That(result.History.Where(item => item.Operation == "CleanupDelete").Select(item => item.Resource),
            Is.EqualTo(new[] { "child", "parent" }));
    }

    private sealed class OwnerSessions(Harness session) : IOwnerRelatedResourceSessionFactory
    {
        public List<ValidatedDetectionConfiguration> Models { get; } = [];

        public IRelatedResourceSession Open(ConfiguredIdentity owner, ValidatedDetectionConfiguration configuration)
        {
            Models.Add(configuration);
            return session;
        }
    }

    private static readonly RelatedResourceSequence Sequence = new(
        [new("parent", RelatedResourceType.Document), new("child", RelatedResourceType.Attachment)],
        [new("child", "parent", ResourceRelationshipKind.ParentChild)],
        [
            new("parent", RelatedResourceOperation.Create, 1),
            new("child", RelatedResourceOperation.Create, 1),
            new("child", RelatedResourceOperation.Observe),
            new("child", RelatedResourceOperation.Update, 2),
            new("child", RelatedResourceOperation.Observe)
        ]);

    [Test]
    public async Task Execute_WhenLiveObservationIsCancelled_CleansUpWithIndependentDeadline()
    {
        var session = new Harness();
        using var cancellation = new CancellationTokenSource();
        RelatedResourceResult? live = null;
        var executor = new RelatedResourceSequenceExecutor(session);

        var result = await executor.ExecuteAsync(Sequence, (snapshot, token) =>
        {
            live = snapshot;
            Assert.That(session.Operations.Any(operation => operation.StartsWith("delete", StringComparison.Ordinal)), Is.False);
            cancellation.Cancel();
            return Task.FromCanceled(token);
        }, cancellation.Token);

        Assert.That(live, Is.Not.Null);
        Assert.That(live!.ExecutionId, Is.EqualTo(result.ExecutionId));
        Assert.That(live.Resources.Select(resource => resource.Cleanup), Is.All.EqualTo(ResourceCleanupStatus.Required));
        Assert.That(result.Cancelled, Is.True);
        Assert.That(result.Resources.Select(resource => resource.Cleanup), Is.All.EqualTo(ResourceCleanupStatus.Completed));
        Assert.That(session.Operations.Where(operation => operation.StartsWith("delete", StringComparison.Ordinal)),
            Is.EqualTo(new[] { "delete:Attachment", "delete:Document" }));
    }

    [TestCase("source")]
    [TestCase("target")]
    [TestCase("self")]
    [TestCase("duplicate")]
    [TestCase("cycle")]
    [TestCase("creation-order")]
    [TestCase("deletion-order")]
    [TestCase("parent-missing")]
    [TestCase("unsupported")]
    public void Execute_WhenDefinitionIsInvalid_DoesNotOpenSession(string example)
    {
        var session = new Harness();
        var edge = Sequence.Relationships[0];
        var sequence = example switch
        {
            "source" => Sequence with { Relationships = [edge with { Source = "unknown" }] },
            "target" => Sequence with { Relationships = [edge with { Target = "unknown" }] },
            "self" => Sequence with { Relationships = [edge with { Target = "child" }] },
            "duplicate" => Sequence with { Relationships = [edge, edge] },
            "cycle" => Sequence with { Relationships = [edge, new("parent", "child", ResourceRelationshipKind.Dependency)] },
            "creation-order" => Sequence with { Steps = [Sequence.Steps[1], Sequence.Steps[0]] },
            "deletion-order" => Sequence with { Steps = [.. Sequence.Steps, new("parent", RelatedResourceOperation.Delete)] },
            "parent-missing" => Sequence with { Relationships = [] },
            _ => Sequence with { Relationships = [edge with { Kind = (ResourceRelationshipKind)100 }] }
        };

        var failure = Assert.ThrowsAsync<ConfigurationValidationException>(() => Execute(sequence, session));

        Assert.That(failure!.Errors.Single().Code, Is.EqualTo("SEQ_DEPENDENCY"));
        Assert.That(session.Opened, Is.False);
    }

    [TestCase("modified", ResourceComparison.Modified)]
    [TestCase("acknowledged-only", ResourceComparison.Unexpected)]
    [TestCase("unavailable", ResourceComparison.Unavailable)]
    [TestCase("identity", ResourceComparison.IdentityMismatch)]
    [TestCase("ownership", ResourceComparison.IdentityMismatch)]
    [TestCase("relationship", ResourceComparison.RelationshipMismatch)]
    public async Task Execute_UsesIndependentSnapshotsToClassifyUpdate(string mode, ResourceComparison expected)
    {
        var session = new Harness { Mode = mode };
        var result = await Execute(Sequence, session);

        var snapshots = result.Resources[1].Observations;
        Assert.That(snapshots.Select(item => item.Comparison), Is.EqualTo(new[] { ResourceComparison.Initial, expected,
            ResourceComparison.Absent }));
        Assert.That(snapshots[0].Observation.State!.Value, Is.EqualTo(1));
        Assert.That(snapshots[0].ParentVerified, Is.True);
        Assert.That(snapshots[0].ExpectedParent, Is.EqualTo(result.Resources[0].Identity));
        Assert.That(result.History.Single(entry => entry.Operation == "Update").Outcome, Is.EqualTo("Acknowledged"));
        Assert.That(result.Succeeded, Is.EqualTo(mode == "modified"));
        Assert.That(result.HasUnresolvedCleanup, Is.False);
        Assert.That(session.Operations.Where(operation => operation.StartsWith("delete", StringComparison.Ordinal)),
            Is.EqualTo(new[] { "delete:Attachment", "delete:Document" }));
    }

    [TestCase("lost", true)]
    [TestCase("wrong-parent-recovery", false)]
    [TestCase("duplicate-id", false)]
    public async Task Execute_WhenCreateIsAmbiguous_PreservesFailureAndRequiresVerifiedRecovery(string mode, bool recovered)
    {
        var session = new Harness { Mode = mode };
        var result = await Execute(Sequence, session);

        Assert.That(result.Failure, Is.EqualTo("CreateUnconfirmed"));
        Assert.That(result.Resources[1].Recovered, Is.EqualTo(recovered));
        Assert.That(result.Resources[1].Identity is not null, Is.EqualTo(recovered));
        Assert.That(result.HasUnresolvedCleanup, Is.EqualTo(!recovered));
        Assert.That(result.History.Any(entry => entry.Outcome == "BlockedByDependent"), Is.EqualTo(!recovered));
        Assert.That(session.Operations.Contains("delete:Document"), Is.EqualTo(recovered));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Execute_WhenParentCreationFails_DoesNotCreateDependent(bool ambiguous)
    {
        var session = new Harness { Mode = ambiguous ? "lost-parent" : "rejected-parent" };
        var result = await Execute(Sequence, session);

        Assert.That(result.Failure, Is.EqualTo(ambiguous ? "CreateUnconfirmed" : "CreateRejected"));
        Assert.That(result.Resources[0].Recovered, Is.EqualTo(ambiguous));
        Assert.That(result.Resources[1].Identity, Is.Null);
        Assert.That(session.Operations, Does.Not.Contain("create:Attachment"));
        Assert.That(result.HasUnresolvedCleanup, Is.False);
    }

    [Test]
    public async Task Execute_WhenDeletionAndObservationFail_PreservesLastConfirmedStateAndCleansIndependentResource()
    {
        var session = new Harness { Mode = "cleanup-failure" };
        var sequence = Sequence with
        {
            Resources = [.. Sequence.Resources, new("independent", RelatedResourceType.Document)],
            Steps = [new("independent", RelatedResourceOperation.Create, 1), .. Sequence.Steps]
        };
        var result = await Execute(sequence, session);

        Assert.That(result.HasUnresolvedCleanup, Is.True);
        Assert.That(result.Resources[1].LastConfirmedState!.Observation.State!.Value, Is.EqualTo(2));
        Assert.That(result.Resources[1].Observations[^1].Comparison, Is.EqualTo(ResourceComparison.Unavailable));
        Assert.That(result.Resources[2].Cleanup, Is.EqualTo(ResourceCleanupStatus.Completed));
        Assert.That(result.History.Single(entry => entry.Outcome == "BlockedByDependent").Resource, Is.EqualTo("parent"));
    }

    [Test]
    public async Task Execute_WhenSeveralResourcesRemain_CleansInDeterministicReverseDependencyOrder()
    {
        var sequence = Sequence with
        {
            Resources = [.. Sequence.Resources, new("independent", RelatedResourceType.Document), new("second", RelatedResourceType.Attachment)],
            Relationships = [.. Sequence.Relationships, new("second", "parent", ResourceRelationshipKind.ParentChild)],
            Steps = [.. Sequence.Steps, new("independent", RelatedResourceOperation.Create, 1), new("second", RelatedResourceOperation.Create, 1)]
        };

        var result = await Execute(sequence, new Harness());

        Assert.That(result.Succeeded, Is.True);
        Assert.That(result.History.Where(entry => entry.Operation == "CleanupDelete").Select(entry => entry.Resource),
            Is.EqualTo(new[] { "second", "child", "independent", "parent" }));
    }

    [Test]
    public async Task Execute_WhenCallerCancelsAfterCreate_RecoversAndCleansUsingIndependentToken()
    {
        using var cancellation = new CancellationTokenSource();
        var session = new Harness { CancelChildCreation = cancellation };

        var result = await new RelatedResourceSequenceExecutor(session).ExecuteAsync(Sequence, cancellation.Token);

        Assert.That(result.Cancelled, Is.True);
        Assert.That(result.Failure, Is.EqualTo("Cancelled"));
        Assert.That(result.Resources[1].Recovered, Is.True);
        Assert.That(result.HasUnresolvedCleanup, Is.False);
        Assert.That(session.Operations.TakeLast(4),
            Is.EqualTo(new[] { "delete:Attachment", "observe:Attachment", "delete:Document", "observe:Document" }));
    }

    private static Task<RelatedResourceResult> Execute(RelatedResourceSequence sequence, Harness session) =>
        new RelatedResourceSequenceExecutor(session).ExecuteAsync(sequence, CancellationToken.None);

    private sealed class Harness : IRelatedResourceSessionFactory, IRelatedResourceSession
    {
        private readonly Dictionary<ResourceIdentity, ResourceState> states = [];
        private readonly Dictionary<Guid, RelatedCreation> creations = [];
        private bool updated;
        private bool deleting;

        public string Mode { get; init; } = "modified";
        public CancellationTokenSource? CancelChildCreation { get; init; }
        public bool Opened { get; private set; }
        public List<string> Operations { get; } = [];
        public string Owner => "owner";
        public string Organization => "organization";

        public IRelatedResourceSession Open()
        {
            Opened = true;
            return this;
        }

        public Task<RelatedCreation> CreateAsync(ResourceCreationIntent intent, CancellationToken cancellationToken)
        {
            Operations.Add($"create:{intent.Type}");
            if (Mode == "rejected-parent" && intent.Type == RelatedResourceType.Document)
                return Task.FromResult(new RelatedCreation(RelatedCreationOutcome.Rejected));
            var id = Mode == "duplicate-id" && intent.Parent is { } parent ? parent.Id : Guid.NewGuid();
            var identity = new ResourceIdentity(id, intent.Type);
            var state = new ResourceState(identity, Owner, Organization, intent.Parent, intent.Value);
            states.Add(identity, state);
            var result = new RelatedCreation(RelatedCreationOutcome.Confirmed, intent, state);
            creations.Add(intent.Key, result);
            if (Mode == "lost-parent" && intent.Type == RelatedResourceType.Document)
                throw new IOException();
            if (intent.Type == RelatedResourceType.Attachment)
            {
                CancelChildCreation?.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
                if (Mode is "lost" or "wrong-parent-recovery")
                    throw new IOException();
            }
            return Task.FromResult(result);
        }

        public Task<RelatedCreation> RecoverAsync(ResourceCreationIntent intent, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = creations[intent.Key];
            return Task.FromResult(Mode == "wrong-parent-recovery" ? result with { State = result.State! with { Parent = null } } : result);
        }

        public Task<ResourceObservation> ObserveAsync(ResourceIdentity identity, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Operations.Add($"observe:{identity.Type}");
            if (!states.TryGetValue(identity, out var state))
                return Task.FromResult(new ResourceObservation(ResourceAvailability.Absent));

            if (identity.Type == RelatedResourceType.Attachment && updated)
            {
                if (Mode == "unavailable" || deleting && Mode == "cleanup-failure")
                    return Task.FromResult(new ResourceObservation(ResourceAvailability.Unavailable));
                if (Mode == "identity")
                    state = state with { Identity = state.Identity with { Id = Guid.NewGuid() } };
                if (Mode == "ownership")
                    state = state with { Owner = "different-owner" };
                if (Mode == "relationship")
                    state = state with { Parent = null };
            }
            return Task.FromResult(new ResourceObservation(ResourceAvailability.Present, state));
        }

        public Task<bool> UpdateAsync(ResourceIdentity identity, int value, CancellationToken cancellationToken)
        {
            updated = true;
            if (Mode != "acknowledged-only")
                states[identity] = states[identity] with { Value = value };
            return Task.FromResult(true);
        }

        public Task<bool> DeleteAsync(ResourceIdentity identity, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Operations.Add($"delete:{identity.Type}");
            deleting = true;
            return Task.FromResult((Mode != "cleanup-failure" || identity.Type != RelatedResourceType.Attachment) &&
                states.Remove(identity));
        }
    }
}
