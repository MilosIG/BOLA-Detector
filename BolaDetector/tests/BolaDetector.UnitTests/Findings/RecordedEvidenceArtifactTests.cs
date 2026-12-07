using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Engine;
using NUnit.Framework;

namespace BolaDetector.UnitTests;

public class RecordedEvidenceArtifactTests
{
    private static readonly TestIdentity Owner = new(new("00000000-0000-0000-0000-000000000001"),
        new("00000000-0000-0000-0000-000000000002"), "member", "credential-fixture");
    private static readonly Guid Execution = new("00000000-0000-0000-0000-000000000003");
    private static readonly AccessRule DeleteRule = new("document", "delete", true, true);
    private static readonly WriteObservationScope Scope = new(Execution, "document", new("concrete-resource", Owner.Id, Owner.OrganizationId, "document"), null);

    [Test]
    public void Build_ProjectsAllCategoriesAndPreservesOriginalClassificationAndDecisions()
    {
        var other = Owner with { Id = new("00000000-0000-0000-0000-000000000004") };
        var read = new ReadAssessmentInput("read", new("scenario", "identity", "concrete-resource", "GET", "/concrete-path",
            false, new(200, 17, null), FindingVerdict.ConfirmedViolation, "Explanation",
            "Resource ID and protected fields matched; SHA-256=" + new string('A', 64) + ". Response content omitted."), AssessmentSource.Synthetic);
        var before = new ScopedWriteObservation(Scope, 1, new(Scope.Resource.Id, "before", true));
        var write = new WriteAssessmentInput("write", new(Scope, other, DeleteRule with { Action = "write" }, 2, 403, true),
            before, before with { Order = 3, Snapshot = before.Snapshot with { Content = "after" } }, "value", "intended");
        var present = new ScopedDeleteObservation(Scope, 1, ResourceAvailability.Present, DeleteObservationAuthority.IndependentAuthorizedObserver);
        var delete = new DeleteAssessmentInput("delete", new(Scope, Owner, DeleteRule, 2, 204, true), present,
            present with { Order = 3, Availability = ResourceAvailability.Absent });
        var original = Analyze(read, write, delete, delete with { Id = "incomplete", Before = null });
        var validator = new ValidateRecordedEvidenceArtifact();
        var builder = new BuildRecordedEvidenceArtifact(validator);
        var results = original.Assessments.Select(item => builder.Execute(item)).ToArray();

        Assert.That(results.Select(item => item.Succeeded), Is.All.True);
        var artifacts = results.Select(result => result.Artifact!).ToArray();
        Assert.That(artifacts.Select(item => item.OriginalVerdict), Is.EqualTo(original.Assessments.Select(item => item.Finding.Verdict)));
        Assert.That(artifacts.Select(item => item.ExpectedAllowed), Is.EqualTo(original.Assessments.Select(item => item.ExpectedAllowed)));
        Assert.That(artifacts.Select(item => item.Source), Is.EqualTo(new[]
        {
            AssessmentSource.Synthetic, AssessmentSource.Recorded, AssessmentSource.Recorded, AssessmentSource.Recorded
        }));
        Assert.That(artifacts.Select(item => item.Sequence), Is.All.Null);
        Assert.That(((ArtifactReadEvidence)artifacts[0].Evidence).ProtectedDataFingerprint, Is.EqualTo(new string('a', 64)));
        Assert.That(artifacts[1].Evidence, Is.EqualTo(new ArtifactWriteEvidence(403, WriteEvidenceIssue.None, 2, true, true,
            RecordedWriteEvidence.IntendedChange, 1, 3, true, null)));
        Assert.That(artifacts[2].Rule, Is.EqualTo(DeleteRule));
        Assert.That(((ArtifactDeleteEvidence)artifacts[2].Evidence).ResultingState, Is.EqualTo(DeleteResultingState.VerifiedAbsent));
        Assert.That(artifacts[3].Limitations, Does.Contain(ArtifactLimitation.ObservationWindowIncomplete));
        Assert.That(((ArtifactDeleteEvidence)artifacts[3].Evidence).BeforeOrder, Is.Null);
        Assert.That(builder.Execute(original.Assessments[0]).Artifact!.Id, Is.EqualTo(artifacts[0].Id));
        Assert.That(builder.Execute(Analyze(read with { Result = read.Result with { ExpectedAllowed = true } }).Assessments[0]).Artifact!.Id,
            Is.Not.EqualTo(artifacts[0].Id));
        Assert.That(validator.Execute(artifacts[0] with { Id = "tampered" }).Diagnostics.Single().Code, Is.EqualTo("RA_ID"));
        Assert.That(validator.Execute(artifacts[0] with { Version = 999 }).Diagnostics.Single().Code, Is.EqualTo("RA_VERSION"));
        Assert.That(validator.Execute(artifacts[0] with { Operation = AssessmentOperation.Delete }).Diagnostics.Select(item => item.Code),
            Does.Contain("RA_EVIDENCE_CATEGORY"));
    }

    [TestCase(LifecycleObservationOrigin.InMemory, AssessmentSource.AuthorizedInMemoryLifecycle)]
    [TestCase(LifecycleObservationOrigin.Http, AssessmentSource.AuthorizedHttpLifecycle)]
    public void Build_ProjectsOnlyMatchingRecordedSequenceAndValidatesItsGraph(LifecycleObservationOrigin origin, AssessmentSource source)
    {
        var document = new ResourceIdentity(new("00000000-0000-0000-0000-000000000005"), RelatedResourceType.Document);
        var attachment = new ResourceIdentity(new("00000000-0000-0000-0000-000000000006"), RelatedResourceType.Attachment);
        var state = new ResourceState(document, "owner", "org", null, 10);
        var before = new RelatedResourceSnapshot(1, document, null, 10, new(ResourceAvailability.Present, state), ResourceComparison.Initial);
        var after = new RelatedResourceSnapshot(3, document, null, 10, new(ResourceAvailability.Absent), ResourceComparison.Absent);
        var lifecycle = new RelatedResourceResult(Execution, "owner", "org", [new("attachment", "document", ResourceRelationshipKind.ParentChild)],
            [
                new(new("document", RelatedResourceType.Document), Guid.Empty, document, false, ResourceCleanupStatus.Completed, after, [before, after]),
                new(new("attachment", RelatedResourceType.Attachment), Guid.Empty, attachment, false, ResourceCleanupStatus.Completed, null, [])
            ],
            [new(1, "document", "Observe", "Succeeded"), new(2, "document", "Delete", "Acknowledged"), new(3, "document", "VerifyAbsent", "Succeeded")],
            null, false);
        var assessment = Analyze(new LifecycleDeleteAssessmentInput("lifecycle", lifecycle, "document", 2, new("owner", Owner),
            "org", DeleteRule, origin, true)).Assessments.Single();
        var validator = new ValidateRecordedEvidenceArtifact();
        var builder = new BuildRecordedEvidenceArtifact(validator);
        var result = builder.Execute(assessment, lifecycle);
        Assert.That(result.Succeeded, Is.True, string.Join(", ", result.Diagnostics.Select(item => item.Code)));
        var artifact = result.Artifact!;
        var sequence = artifact.Sequence!;
        var steps = sequence.Steps;
        Assert.That(sequence.Source, Is.EqualTo(source));
        Assert.That(sequence.Relationships, Is.EqualTo(lifecycle.Relationships));
        Assert.That(steps.Select(item => item.Availability), Is.EqualTo(new ResourceAvailability?[] { ResourceAvailability.Present, null, ResourceAvailability.Absent }));
        Assert.That(steps.Select(item => item.Category), Is.EqualTo(new[]
        {
            ArtifactStepCategory.Observe, ArtifactStepCategory.Delete, ArtifactStepCategory.VerifyAbsent
        }));
        Assert.That(steps.RemoveAt(0), Has.Length.EqualTo(2));
        Assert.That(artifact.Sequence!.Steps, Has.Length.EqualTo(3));
        Assert.That(builder.Execute(assessment, lifecycle with { ExecutionId = Guid.Empty }).Diagnostics.Single().Code, Is.EqualTo("RA_SCOPE"));
        var replay = new CompareReplayResults().Compare(new ReanalyzeRecordedEvidence(validator).Execute(artifact));
        var linked = new UnifiedReportSections { Replay = [replay] };
        var report = RunUnifiedDetectionAnalysis.Compose("lifecycle-replay", [assessment], linked);
        Assert.That(report.Coverage.SubmittedAssessments, Is.EqualTo(1));
        Assert.That(report.Coverage.ExecutedAssessments, Is.EqualTo(1));
        Assert.That(report.Coverage.UniqueFindings, Is.Zero);

        var changedOutcome = sequence with { Steps = steps.SetItem(1, steps[1] with { Outcome = ArtifactStepOutcome.DeleteUnconfirmed }) };
        var contradictory = replay with { Artifact = replay.Artifact! with { Sequence = changedOutcome } };
        Assert.Throws<ArgumentException>(() => RunUnifiedDetectionAnalysis.Compose("lifecycle-replay", [assessment],
            linked with { Replay = [contradictory] }));

        var cleanupAsOperationEvidence = lifecycle with
        {
            History = lifecycle.History.SetItem(2, lifecycle.History[2] with { Operation = "CleanupVerifyAbsent" })
        };
        Assert.That(builder.Execute(assessment, cleanupAsOperationEvidence).Diagnostics.Select(item => item.Code), Does.Contain("RA_WINDOW"));
        Assert.That(validator.Execute(artifact with { Sequence = sequence with { Steps = [steps[1], steps[0], steps[2]] } })
            .Diagnostics.Select(item => item.Code), Does.Contain("RA_STEP_ORDER"));
        var invalidStep = steps[0] with { Dependencies = ["step-1", "step-2", "missing"] };
        Assert.That(validator.Execute(artifact with { Sequence = sequence with { Steps = steps.SetItem(0, invalidStep) } })
            .Diagnostics.Select(item => item.Code), Does.Contain("RA_STEP_DEPENDENCY"));
        var cyclic = sequence with { Relationships = [.. sequence.Relationships, new("document", "attachment", ResourceRelationshipKind.Dependency)] };
        Assert.That(validator.Execute(artifact with { Sequence = cyclic })
            .Diagnostics.Select(item => item.Code), Does.Contain("RA_RELATIONSHIP"));
    }

    [Test]
    public void ReanalysisUsesTypedReadEvidenceIndependentlyOfHistoricalVerdict()
    {
        var result = new ScenarioResult("Prepared", "actor", "fixture", "GET", "/documents/fixture", false,
            new(200, 17, null), FindingVerdict.ConfirmedViolation, "Historical", "Prepared")
            .WithReadEvidence(new(true, true, new string('a', 64)));
        var input = new ReadAssessmentInput("read", result, AssessmentSource.Synthetic);
        var report = Analyze(input);
        var changedHistory = Analyze(input with { Result = result with { Verdict = FindingVerdict.LimitedVerification } });
        var validator = new ValidateRecordedEvidenceArtifact();
        var builder = new BuildRecordedEvidenceArtifact(validator);
        var artifact = builder.Execute(report.Assessments.Single()).Artifact!;
        var other = builder.Execute(changedHistory.Assessments.Single()).Artifact!;
        var replay = new ReanalyzeRecordedEvidence(validator);

        var first = replay.Execute(artifact);
        var second = replay.Execute(other);
        Assert.That(first.Outcome, Is.EqualTo(ReanalysisOutcome.Calculated));
        Assert.That(second.CalculatedVerdict, Is.EqualTo(first.CalculatedVerdict).And.EqualTo(FindingVerdict.ConfirmedViolation));
        Assert.That(first.Artifact!.OriginalVerdict, Is.EqualTo(FindingVerdict.ConfirmedViolation));
        Assert.That(second.Artifact!.OriginalVerdict, Is.EqualTo(FindingVerdict.LimitedVerification));
        Assert.That(second.Artifact.Source, Is.EqualTo(AssessmentSource.Synthetic));
        Assert.That(second.Artifact.Id, Is.EqualTo(other.Id).And.Not.EqualTo(first.Artifact.Id));
        Assert.That(validator.Execute(other).Succeeded, Is.True);
        Assert.That(other.OriginalVerdict, Is.EqualTo(FindingVerdict.LimitedVerification));
        var independent = new ReanalyzeRecordedEvidence(validator).Execute(other);
        Assert.That(independent.CalculatedVerdict, Is.EqualTo(second.CalculatedVerdict));
        Assert.That(independent.Artifact, Is.EqualTo(second.Artifact));
        Assert.That(independent.Limitations, Is.EqualTo(second.Limitations));
    }

    [Test]
    public void ReanalysisDistinguishesMissingReadInputsFromACalculatedLimitedVerdictAndInvalidInput()
    {
        var response = new ScenarioResult("Prepared", "actor", "fixture", "GET", "/documents/fixture", true,
            new(null, 0, "internal error"), FindingVerdict.LimitedVerification, "Historical", "Prepared");
        var input = new ReadAssessmentInput("legacy", response, AssessmentSource.Recorded);
        var typed = input with { Id = "typed", Result = response.WithReadEvidence(new(false, false, null)) };
        var validator = new ValidateRecordedEvidenceArtifact();
        var builder = new BuildRecordedEvidenceArtifact(validator);
        var artifacts = Analyze(input, typed).Assessments.Select(item => builder.Execute(item).Artifact!).ToArray();
        var replay = new ReanalyzeRecordedEvidence(validator);

        var unavailable = replay.Execute(artifacts[0]);
        var calculated = replay.Execute(artifacts[1]);
        Assert.That(unavailable.Outcome, Is.EqualTo(ReanalysisOutcome.Unavailable));
        Assert.That(unavailable.CalculatedVerdict, Is.Null);
        Assert.That(unavailable.Artifact!.Limitations, Does.Contain(ArtifactLimitation.ReadComparisonNotRecorded));
        Assert.That(unavailable.Diagnostics.Single().Code, Is.EqualTo("RE_INPUT_MISSING"));
        Assert.That(calculated.EvidenceSufficient, Is.True);
        Assert.That(calculated.CalculatedVerdict, Is.EqualTo(FindingVerdict.LimitedVerification));
        var invalid = replay.Execute(new RecordedEvidenceArtifactResult(artifacts[1] with { Id = "bad" }, []));
        Assert.That(invalid.Outcome, Is.EqualTo(ReanalysisOutcome.InvalidInput));
        Assert.That(invalid.CalculatedVerdict, Is.Null);
        Assert.That(invalid.Diagnostics.Single().Code, Is.EqualTo("RA_ID"));
        Assert.That(replay.Execute(artifacts[1] with { Version = 999 }).Diagnostics.Single().Code, Is.EqualTo("RA_VERSION"));
        Assert.Throws<OperationCanceledException>(() => replay.Execute(artifacts[1], new CancellationToken(true)));
    }

    [TestCase(true, FindingVerdict.ConfirmedViolation)]
    [TestCase(false, FindingVerdict.LimitedVerification)]
    public void ReanalysisUsesTheOriginalWriteAndDeleteAttributionGate(bool isolated, FindingVerdict verdict)
    {
        var other = Owner with { Id = new("00000000-0000-0000-0000-000000000004") };
        var before = new ScopedWriteObservation(Scope, 1, new(Scope.Resource.Id, "before", true));
        var write = new WriteAssessmentInput("write", new(Scope, other, DeleteRule with { Action = "write" }, 2, 204, isolated),
            before, before with { Order = 3, Snapshot = before.Snapshot with { Content = "after" } }, "value", "intended");
        var present = new ScopedDeleteObservation(Scope, 1, ResourceAvailability.Present, DeleteObservationAuthority.IndependentAuthorizedObserver);
        var delete = new DeleteAssessmentInput("delete", new(Scope, other, DeleteRule, 2, 204, isolated),
            present, present with { Order = 3, Availability = ResourceAvailability.Absent });
        var validator = new ValidateRecordedEvidenceArtifact();
        var builder = new BuildRecordedEvidenceArtifact(validator);
        var replay = new ReanalyzeRecordedEvidence(validator);
        var artifacts = Analyze(write, delete).Assessments.Select(item => builder.Execute(item).Artifact!).ToArray();
        Assert.That(((ArtifactWriteEvidence)artifacts[0].Evidence).Comparison, Is.EqualTo(RecordedWriteEvidence.IntendedChange));
        Assert.That(((ArtifactDeleteEvidence)artifacts[1].Evidence).Comparison, Is.EqualTo(RecordedDeleteEvidence.VerifiedAbsence));
        foreach (var artifact in artifacts)
        {
            var calculated = replay.Execute(artifact);
            Assert.That(calculated.Outcome, Is.EqualTo(ReanalysisOutcome.Calculated));
            Assert.That(calculated.CalculatedVerdict, Is.EqualTo(verdict).And.EqualTo(artifact.OriginalVerdict));
            Assert.That(calculated.Limitations.Contains(ReanalysisLimitation.RestrictedObservationWindow), Is.EqualTo(!isolated));
        }
    }

    [Test]
    public void ReanalysisHandlesUnknownAuthorizationAccordingToEachClassifiersInputContract()
    {
        var unknownActor = Owner with { OrganizationId = Guid.Empty };
        var write = new WriteAssessmentInput("write", new(Scope, unknownActor, DeleteRule with { Action = "write" }, 2, 204, true),
            null, null, "value", "intended");
        var delete = new DeleteAssessmentInput("delete", new(Scope, unknownActor, DeleteRule, 2, 204, true), null, null);
        var validator = new ValidateRecordedEvidenceArtifact();
        var builder = new BuildRecordedEvidenceArtifact(validator);
        var replay = new ReanalyzeRecordedEvidence(validator);
        var results = Analyze(write, delete).Assessments.Select(item => replay.Execute(builder.Execute(item))).ToArray();

        Assert.That(results[0].Outcome, Is.EqualTo(ReanalysisOutcome.Unavailable));
        Assert.That(results[0].Diagnostics.Single().Location, Is.EqualTo("expectedAllowed"));
        Assert.That(results[0].CalculatedVerdict, Is.Null);
        Assert.That(results[1].Outcome, Is.EqualTo(ReanalysisOutcome.Calculated));
        Assert.That(results[1].Artifact!.ExpectedAllowed, Is.Null);
        Assert.That(results[1].CalculatedVerdict, Is.EqualTo(FindingVerdict.LimitedVerification));
    }

    private static UnifiedDetectionReport Analyze(params DetectionAssessmentInput[] inputs)
    {
        var oracle = new AuthorizationOracle();
        return new RunUnifiedDetectionAnalysis(new(oracle, new PreparedChange()), new(oracle)).Execute("fixture", inputs);
    }

    private sealed class PreparedChange : IRecordedWriteEvidencePreparer
    {
        public RecordedWriteEvidence Prepare(string resourceId, ResourceSnapshot before, ResourceSnapshot after,
            string protectedField, string intendedValue) => RecordedWriteEvidence.IntendedChange;
    }
}
