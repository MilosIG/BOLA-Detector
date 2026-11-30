using System.Net;
using System.Net.Http.Json;
using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Engine;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

public class RelatedResourceHttpTests
{
    [Test]
    public async Task Evaluation_UsesHttpLifecycleAndKeepsFallbackAndIndependentLabelsVisible()
    {
        await using var factory = DocumentCrudTests.CreateFactory(IPAddress.Loopback);
        using var client = factory.CreateClient();
        using var provider = new ServiceCollection().AddDetectionEvaluation().BuildServiceProvider();
        var executor = new RelatedResourceSequenceExecutor(new LocalHttpRelatedResourceSessions(client));
        var lifecycle = await executor.ExecuteAsync(Sequence, CancellationToken.None);
        Assert.That(lifecycle.Succeeded, Is.True);
        var owner = new ConfiguredIdentity("alice", new TestIdentity(Guid.NewGuid(), Guid.NewGuid(), "member", ""));
        var update = lifecycle.History.Single(item => item.Resource == "child" && item.Operation == "Update");
        var cleanup = lifecycle.History.Single(item => item.Resource == "child" && item.Operation == "CleanupDelete");
        var source = AssessmentSource.AuthorizedHttpLifecycle;
        var dataset = new EvaluationDataset("integration", 1,
        [
            new("update", "Existing HTTP update", AssessmentOperation.Write, source, "lifecycle",
                new(FindingVerdict.NoViolationObserved, true, false, true, "The owner update should change the protected value."),
                new LifecycleWriteAssessmentInput("update", lifecycle, "child", update.Order, owner, "org-a",
                    new("attachment", "write", true, true), 20, LifecycleObservationOrigin.Http, true)),
            new("cleanup", "Fallback cleanup", AssessmentOperation.Delete, source, "cleanup",
                new(FindingVerdict.LimitedVerification, true, false, false, "Fallback cleanup is not an authored Delete."),
                new LifecycleDeleteAssessmentInput("cleanup", lifecycle, "child", cleanup.Order, owner, "org-a",
                    new("attachment", "delete", true, true), LifecycleObservationOrigin.Http, true)),
            new("mapping", "Synthetic Read with a deliberately different label", AssessmentOperation.Read, AssessmentSource.Synthetic,
                "mapping", new(FindingVerdict.NoViolationObserved, false, null, false, "Intentional mismatch for integration verification."),
                Read: new(false, 200, true, false))
        ]);
        var runner = provider.GetRequiredService<RunDetectionEvaluation>();

        var first = runner.Execute("first", dataset);
        var second = runner.Execute("second", dataset);

        Assert.That(first.Mismatches, Is.EqualTo(new[] { "mapping" }));
        Assert.That(first.Metrics.Totals.Correct, Is.EqualTo(2));
        Assert.That(first.Metrics.Totals, Is.EqualTo(second.Metrics.Totals));
        Assert.That(first.Cases[0].Actual!.Scope!.ExecutionId, Is.EqualTo(lifecycle.ExecutionId));
        Assert.That(first.Cases[0].Actual!.Scope!.ParentId, Is.EqualTo(lifecycle.Resources[0].Identity!.Id.ToString("N")));
        Assert.That(first.Cases[0].Actual!.Write!.StateEvidence, Is.EqualTo(RecordedWriteEvidence.IntendedChange));
        Assert.That(first.Cases[1].Actual!.Delete!.ResultingState, Is.EqualTo(DeleteResultingState.Unavailable));
        Assert.That(first.AssessmentCounts.Select(item => item.Source).Distinct(),
            Is.EqualTo(new[] { AssessmentSource.Synthetic, AssessmentSource.AuthorizedHttpLifecycle }));
    }

    [Test]
    public async Task UnifiedAnalysis_ResolvesThroughDiAndSeparatesObservedHttpWriteFromFallbackCleanup()
    {
        await using var factory = DocumentCrudTests.CreateFactory(IPAddress.Loopback);
        using var client = factory.CreateClient();
        using var provider = new ServiceCollection().AddUnifiedDetectionAnalysis().BuildServiceProvider();
        var workflow = provider.GetRequiredService<RunUnifiedDetectionAnalysis>();
        var executor = new RelatedResourceSequenceExecutor(new LocalHttpRelatedResourceSessions(client));
        var lifecycle = await executor.ExecuteAsync(Sequence, CancellationToken.None);
        var owner = new ConfiguredIdentity("alice", new TestIdentity(Guid.NewGuid(), Guid.NewGuid(), "member", ""));
        var update = lifecycle.History.Single(item => item.Resource == "child" && item.Operation == "Update");
        var cleanup = lifecycle.History.Single(item => item.Resource == "child" && item.Operation == "CleanupDelete");
        var report = workflow.Execute("http",
        [
            new LifecycleWriteAssessmentInput("write", lifecycle, "child", update.Order, owner, "org-a",
                new("attachment", "write", true, true), 20, LifecycleObservationOrigin.Http, true),
            new LifecycleDeleteAssessmentInput("delete", lifecycle, "child", cleanup.Order, owner, "org-a",
                new("attachment", "delete", true, true), LifecycleObservationOrigin.Http, true)
        ]);

        Assert.That(report.Assessments.Select(item => item.Source), Is.All.EqualTo(AssessmentSource.AuthorizedHttpLifecycle));
        Assert.That(report.Assessments.Select(item => item.ExecutionId), Is.All.EqualTo(lifecycle.ExecutionId));
        Assert.That(report.Assessments.Select(item => item.HasUnresolvedCleanup), Is.All.EqualTo(false));
        Assert.That(report.Assessments[0].Write!.StateEvidence, Is.EqualTo(RecordedWriteEvidence.IntendedChange));
        Assert.That(report.Assessments[0].Finding.Verdict, Is.EqualTo(FindingVerdict.NoViolationObserved));
        Assert.That(report.Assessments[1].Finding.Verdict, Is.EqualTo(FindingVerdict.LimitedVerification));
        Assert.That(report.Assessments[1].Delete!.ResultingState, Is.EqualTo(DeleteResultingState.Unavailable));
        Assert.That(report.Assessments[0].Scope, Is.EqualTo(report.Assessments[1].Scope));
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task RecordedDelete_DistinguishesExplicitAbsenceFromFallbackCleanup(bool explicitDelete)
    {
        await using var factory = DocumentCrudTests.CreateFactory(IPAddress.Loopback);
        using var client = factory.CreateClient();
        using var observer = DocumentCrudTests.CreateClient(factory, "alice");
        var executor = new RelatedResourceSequenceExecutor(new LocalHttpRelatedResourceSessions(client));
        var sequence = explicitDelete ? Sequence with
        {
            Steps = [.. Sequence.Steps, new("child", RelatedResourceOperation.Delete), new("child", RelatedResourceOperation.VerifyAbsent)]
        } : Sequence;
        var evaluator = new EvaluateRecordedDelete(new AuthorizationOracle());
        var owner = new ConfiguredIdentity("alice", new TestIdentity(Guid.NewGuid(), Guid.NewGuid(), "member", ""));
        var rule = new AccessRule("attachment", "delete", true, true);
        var results = await Task.WhenAll(executor.ExecuteAsync(sequence, CancellationToken.None),
            executor.ExecuteAsync(sequence, CancellationToken.None));

        foreach (var lifecycle in results)
        {
            var deletion = lifecycle.History.Single(item => item.Resource == "child" && item.Operation ==
                (explicitDelete ? "Delete" : "CleanupDelete"));
            var result = evaluator.FromLifecycle(lifecycle, "child", deletion.Order, owner, "org-a", rule,
                DeleteEvidenceSource.AuthorizedHttpLifecycle, isolated: true);
            Assert.That(result.Scope.ExecutionId, Is.EqualTo(lifecycle.ExecutionId));
            Assert.That(result.Scope.Resource.Id, Is.EqualTo(lifecycle.Resources[1].Identity!.Id.ToString("N")));
            Assert.That(result.ExpectedAllowed, Is.True);
            Assert.That(result.BaselineVerified, Is.EqualTo(explicitDelete));
            Assert.That(result.ResultingState, Is.EqualTo(explicitDelete ? DeleteResultingState.VerifiedAbsent : DeleteResultingState.Unavailable));
            Assert.That(result.Finding.Verdict, Is.EqualTo(explicitDelete ? FindingVerdict.NoViolationObserved : FindingVerdict.LimitedVerification));
            Assert.That(lifecycle.Succeeded, Is.True);
            await AssertStatusAsync(observer, DocumentPath(lifecycle.Resources[0].Identity!.Id), HttpStatusCode.NotFound);
            await AssertStatusAsync(observer, AttachmentPath(lifecycle.Resources[1].Identity!.Id), HttpStatusCode.NotFound);

            if (explicitDelete)
            {
                var child = lifecycle.Resources[1];
                var incomplete = lifecycle with { Resources = lifecycle.Resources.SetItem(1, child with { Observations = child.Observations.RemoveAt(child.Observations.Length - 1) }) };
                var limited = evaluator.FromLifecycle(incomplete, "child", deletion.Order, owner, "org-a", rule,
                    DeleteEvidenceSource.AuthorizedHttpLifecycle, isolated: true);
                Assert.That(limited.Issue, Is.EqualTo(WriteEvidenceIssue.MissingObservation));
                Assert.That(limited.Finding.Verdict, Is.EqualTo(FindingVerdict.LimitedVerification));
            }
        }

        Assert.That(results[0].ExecutionId, Is.Not.EqualTo(results[1].ExecutionId));
        Assert.That(results[0].Resources[1].Identity, Is.Not.EqualTo(results[1].Resources[1].Identity));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task RecordedWrite_UsesIndependentLifecycleReadsInsteadOfAcknowledgement(bool acknowledgeOnly)
    {
        await using var factory = DocumentCrudTests.CreateFactory(IPAddress.Loopback);
        using var client = new HttpClient(new AcknowledgeAttachmentUpdate(acknowledgeOnly)
        {
            InnerHandler = factory.Server.CreateHandler()
        });
        using var observer = DocumentCrudTests.CreateClient(factory, "alice");
        var executor = new RelatedResourceSequenceExecutor(new LocalHttpRelatedResourceSessions(client));
        var assessor = new EvaluateRecordedWrite(new AuthorizationOracle(), new JsonRecordedWriteEvidencePreparer());
        var owner = new ConfiguredIdentity("alice", new TestIdentity(Guid.NewGuid(), Guid.NewGuid(), "member", ""));
        var rule = new AccessRule("attachment", "write", true, true);
        var results = await Task.WhenAll(executor.ExecuteAsync(Sequence, CancellationToken.None),
            executor.ExecuteAsync(Sequence, CancellationToken.None));

        foreach (var lifecycle in results)
        {
            var update = lifecycle.History.Single(entry => entry.Operation == "Update");
            var result = assessor.FromLifecycle(lifecycle, "child", update.Order, owner, "org-a", rule, 20, isolated: true);
            Assert.That(result.Source, Is.EqualTo(WriteEvidenceSource.AuthorizedLifecycle));
            Assert.That(result.Scope.ExecutionId, Is.EqualTo(lifecycle.ExecutionId));
            Assert.That(result.Scope.ParentId, Is.EqualTo(lifecycle.Resources[0].Identity!.Id.ToString("N")));
            Assert.That(result.Scope.Resource.Id, Is.EqualTo(lifecycle.Resources[1].Identity!.Id.ToString("N")));
            Assert.That(result.ExpectedAllowed, Is.True);
            Assert.That(result.LifecycleOutcome, Is.EqualTo("Acknowledged"));
            Assert.That(result.StatusCode, Is.Null);
            Assert.That(result.StateEvidence, Is.EqualTo(acknowledgeOnly ? RecordedWriteEvidence.Unchanged : RecordedWriteEvidence.IntendedChange));
            Assert.That(result.Finding.Verdict, Is.EqualTo(acknowledgeOnly ? FindingVerdict.LimitedVerification : FindingVerdict.NoViolationObserved));
            Assert.That(lifecycle.HasUnresolvedCleanup, Is.False);
            await AssertStatusAsync(observer, DocumentPath(lifecycle.Resources[0].Identity!.Id), HttpStatusCode.NotFound);
            await AssertStatusAsync(observer, AttachmentPath(lifecycle.Resources[1].Identity!.Id), HttpStatusCode.NotFound);

            var foreignOwner = assessor.FromLifecycle(lifecycle, "child", update.Order, owner with { Name = "other" },
                "org-a", rule, 20, isolated: true);
            Assert.That(foreignOwner.Issue, Is.EqualTo(WriteEvidenceIssue.ContextMismatch));
            Assert.That(foreignOwner.Finding.Verdict, Is.EqualTo(FindingVerdict.LimitedVerification));
            var child = lifecycle.Resources[1];
            var missing = lifecycle with { Resources = lifecycle.Resources.SetItem(1, child with { Observations = [] }) };
            var incomplete = assessor.FromLifecycle(missing, "child", update.Order, owner, "org-a", rule, 20, isolated: true);
            Assert.That(incomplete.Issue, Is.EqualTo(WriteEvidenceIssue.MissingObservation));
            Assert.That(incomplete.Finding.Verdict, Is.EqualTo(FindingVerdict.LimitedVerification));
        }
        Assert.That(results[0].ExecutionId, Is.Not.EqualTo(results[1].ExecutionId));
    }

    private static readonly RelatedResourceSequence Sequence = new(
        [new("parent", RelatedResourceType.Document), new("child", RelatedResourceType.Attachment)],
        [new("child", "parent", ResourceRelationshipKind.ParentChild)],
        [
            new("parent", RelatedResourceOperation.Create, 1),
            new("parent", RelatedResourceOperation.Observe),
            new("child", RelatedResourceOperation.Create, 10),
            new("child", RelatedResourceOperation.Observe),
            new("child", RelatedResourceOperation.Update, 20),
            new("child", RelatedResourceOperation.Observe)
        ]);

    [Test]
    public async Task Execute_ObservesModificationAndCleansConcurrentExecutionsIndependently()
    {
        await using var factory = DocumentCrudTests.CreateFactory(IPAddress.Loopback);
        using var client = factory.CreateClient();
        using var observer = DocumentCrudTests.CreateClient(factory, "alice");
        var executor = new RelatedResourceSequenceExecutor(new LocalHttpRelatedResourceSessions(client));
        var token = CancellationToken.None;

        var results = await Task.WhenAll(executor.ExecuteAsync(Sequence, token), executor.ExecuteAsync(Sequence, token));

        Assert.That(results.Select(result => result.ExecutionId).Distinct().Count(), Is.EqualTo(2));
        Assert.That(results.SelectMany(result => result.Resources).Select(resource => resource.Identity!.Id).Distinct().Count(), Is.EqualTo(4));
        Assert.That(results.SelectMany(result => result.Resources).Select(resource => resource.CreationKey).Distinct().Count(), Is.EqualTo(4));
        foreach (var result in results)
        {
            Assert.That(result.Succeeded, Is.True, result.Failure);
            Assert.That(result.Resources[1].Observations[0].Observation.State!.Value, Is.EqualTo(10));
            Assert.That(result.Resources[1].Observations[1].Observation.State!.Value, Is.EqualTo(20));
            Assert.That(result.Resources[1].Observations[1].Comparison, Is.EqualTo(ResourceComparison.Modified));
            Assert.That(result.Resources[1].Observations[1].ExpectedParent, Is.EqualTo(result.Resources[0].Identity));
            Assert.That(result.Resources[1].Observations[1].ParentVerified, Is.True);
            Assert.That(result.History.Where(entry => entry.Operation == "CleanupDelete").Select(entry => entry.Resource),
                Is.EqualTo(new[] { "child", "parent" }));
            await AssertStatusAsync(observer, DocumentPath(result.Resources[0].Identity!.Id), HttpStatusCode.NotFound);
            await AssertStatusAsync(observer, AttachmentPath(result.Resources[1].Identity!.Id), HttpStatusCode.NotFound);
        }
    }

    [Test]
    public async Task AttachmentCreation_RequiresParentAndKeepsCorrelationAfterDeletion()
    {
        await using var factory = DocumentCrudTests.CreateFactory(IPAddress.Loopback);
        using var client = factory.CreateClient();
        using var observer = DocumentCrudTests.CreateClient(factory, "alice");
        var session = new LocalHttpRelatedResourceSessions(client).Open();
        var token = CancellationToken.None;
        var parent = (await session.CreateAsync(new(Guid.NewGuid(), RelatedResourceType.Document, null, 1), token)).State!.Identity;
        var intent = new ResourceCreationIntent(Guid.NewGuid(), RelatedResourceType.Attachment, parent, 10);

        var missingParent = intent with { Parent = parent with { Id = Guid.NewGuid() } };
        Assert.That((await session.CreateAsync(missingParent, token)).Outcome, Is.EqualTo(RelatedCreationOutcome.Rejected));
        var equivalent = await Task.WhenAll(session.CreateAsync(intent, token), session.CreateAsync(intent, token));
        Assert.That(equivalent[0].Outcome, Is.EqualTo(RelatedCreationOutcome.Confirmed));
        Assert.That(equivalent[1], Is.EqualTo(equivalent[0]));
        var child = equivalent[0].State!.Identity;
        Assert.That((await session.ObserveAsync(child, token)).State!.Parent, Is.EqualTo(parent));
        Assert.That((await session.CreateAsync(intent with { Value = 11 }, token)).Outcome, Is.EqualTo(RelatedCreationOutcome.Rejected));
        Assert.That((await session.CreateAsync(missingParent, token)).Outcome, Is.EqualTo(RelatedCreationOutcome.Rejected));
        using var blocked = await observer.DeleteAsync(DocumentPath(parent.Id));
        Assert.That(blocked.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));

        Assert.That(await session.DeleteAsync(child, token), Is.True);
        Assert.That(await session.DeleteAsync(parent, token), Is.True);
        Assert.That((await session.CreateAsync(intent, token)).Outcome, Is.EqualTo(RelatedCreationOutcome.Rejected));
        Assert.That(await session.RecoverAsync(intent, token), Is.EqualTo(equivalent[0]));
        await AssertStatusAsync(observer, AttachmentPath(child.Id), HttpStatusCode.NotFound);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Execute_WhenCommittedAttachmentResponseIsLost_RequiresRecoveryBeforeRemovingEitherResource(bool recover)
    {
        await using var factory = DocumentCrudTests.CreateFactory(IPAddress.Loopback);
        using var observer = DocumentCrudTests.CreateClient(factory, "alice");
        using var independent = await observer.PostAsJsonAsync("/documents", new { title = "Independent" });
        Assert.That(independent.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var handler = new DropAttachmentResponse(recover) { InnerHandler = factory.Server.CreateHandler() };
        using var client = new HttpClient(handler);
        var executor = new RelatedResourceSequenceExecutor(new LocalHttpRelatedResourceSessions(client));

        var result = await executor.ExecuteAsync(Sequence, CancellationToken.None);

        Assert.That(handler.Attachment, Is.Not.Null);
        Assert.That(result.Failure, Is.EqualTo("CreateUnconfirmed"));
        Assert.That(result.Resources[1].Recovered, Is.EqualTo(recover));
        Assert.That(result.HasUnresolvedCleanup, Is.EqualTo(!recover));
        Assert.That(result.History.Any(entry => entry.Outcome == "BlockedByDependent"), Is.EqualTo(!recover));
        var parent = DocumentPath(result.Resources[0].Identity!.Id);
        var attachment = handler.Attachment!.OriginalString;
        var expected = recover ? HttpStatusCode.NotFound : HttpStatusCode.OK;
        await AssertStatusAsync(observer, parent, expected);
        await AssertStatusAsync(observer, attachment, expected);
        if (recover)
            Assert.That(attachment, Is.EqualTo(AttachmentPath(result.Resources[1].Identity!.Id)));
        else
        {
            using var childDeletion = await observer.DeleteAsync(attachment);
            using var parentDeletion = await observer.DeleteAsync(parent);
            Assert.That(childDeletion.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
            Assert.That(parentDeletion.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        }

        await AssertStatusAsync(observer, independent.Headers.Location!.OriginalString, HttpStatusCode.OK);
        using var independentDeletion = await observer.DeleteAsync(independent.Headers.Location);
        Assert.That(independentDeletion.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
    }

    private static string DocumentPath(Guid id) => $"/documents/{id:N}";
    private static string AttachmentPath(Guid id) => $"/documents/attachments/{id:N}";

    private static async Task AssertStatusAsync(HttpClient observer, string path, HttpStatusCode status)
    {
        using var response = await observer.GetAsync(path);
        Assert.That(response.StatusCode, Is.EqualTo(status));
    }

    private sealed class AcknowledgeAttachmentUpdate(bool acknowledgeOnly) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            acknowledgeOnly && request.Method == HttpMethod.Put
                ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent))
                : base.SendAsync(request, cancellationToken);
    }

    private sealed class DropAttachmentResponse(bool recover) : DelegatingHandler
    {
        public Uri? Attachment { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (!recover && path.StartsWith("/documents/attachments/creations/", StringComparison.Ordinal))
                throw new HttpRequestException("Simulated response loss during recovery.");

            var response = await base.SendAsync(request, cancellationToken);
            if (request.Method != HttpMethod.Post || !path.EndsWith("/attachments", StringComparison.Ordinal) ||
                response.StatusCode != HttpStatusCode.Created)
                return response;

            Attachment = response.Headers.Location;
            response.Dispose();
            throw new HttpRequestException("Simulated response loss after commit.");
        }
    }
}
