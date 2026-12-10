using System.Security.Cryptography;
using System.Text;
using BolaDetector.Application;
using BolaDetector.Domain;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using static BolaDetector.Infrastructure.Persistence.PreparedPersistenceInput;

namespace BolaDetector.Infrastructure.Persistence;

internal sealed class EfPreparedReportPersistence(
    IDbContextFactory<BolaDbContext> contexts, ValidateRecordedEvidenceArtifact artifactValidator) : IPreparedReportPersistence
{
    public async Task<ReportReceipt> AppendAsync(string trustedOwnerId, Guid projectId, PreparedHistoricalReport report, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var projectKey = Key(projectId);
        var rows = PrepareRows(projectKey, report, cancellationToken);
        try
        {
            await using var context = await contexts.CreateDbContextAsync(cancellationToken);
            await using var transaction = await ProjectRowLock.BeginAsync(context, cancellationToken);
            await ProjectRowLock.RequireActiveOwnerAsync(context, projectKey, trustedOwnerId, cancellationToken);
            var previous = await FindReceiptAsync(context, projectKey, report, cancellationToken);
            if (previous is not null)
            {
                return previous;
            }

            if (report.ConfigurationVersion is { } version &&
                !await context.Set<DetectionConfigurationVersionEntity>().AnyAsync(
                    configuration => configuration.ProjectId == projectKey && configuration.VersionNo == version, cancellationToken))
            {
                throw new ArgumentException("The configuration is unavailable in the project scope.", nameof(report));
            }

            context.AddRange(rows);
            await context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new(ReportReceiptStatus.Created, report.RunId, report.ReportId);
        }
        catch (DbUpdateException exception) when (exception.InnerException is MySqlException { Number: 1062 })
        {
            // The failed transaction and its change tracker are disposed before reading the winner.
            await using var context = await contexts.CreateDbContextAsync(cancellationToken);
            await using var transaction = await ProjectRowLock.BeginAsync(context, cancellationToken);
            await ProjectRowLock.RequireActiveOwnerAsync(context, projectKey, trustedOwnerId, cancellationToken);
            var previous = await FindReceiptAsync(context, projectKey, report, cancellationToken);
            if (previous is not null)
            {
                return previous;
            }

            throw;
        }
    }

    private static async Task<ReportReceipt?> FindReceiptAsync(BolaDbContext context, byte[] projectKey,
        PreparedHistoricalReport report, CancellationToken token)
    {
        var row = await context.Set<DetectionReportEntity>().AsNoTracking()
            .Where(row => row.ProjectId == projectKey && row.IngestionKey == report.IngestionKey)
            .Select(row => new { row.RunId, row.ReportId, row.RequestSha256 }).SingleOrDefaultAsync(token);
        if (row is null)
        {
            return null;
        }

        return report.RequestDigest.AsSpan().SequenceEqual(row.RequestSha256)
            ? new(ReportReceiptStatus.Existing, new Guid(row.RunId, bigEndian: true), new Guid(row.ReportId, bigEndian: true))
            : new(ReportReceiptStatus.Conflict, null, null);
    }

    private List<object> PrepareRows(byte[] projectKey, PreparedHistoricalReport report, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(report.IngestionKey) || report.IngestionKey.Length > 128 ||
            report.IngestionKey.EndsWith(' ') || report.IngestionKey.Any(character => character is < ' ' or > '~') ||
            report.RequestDigest.IsDefault || report.RequestDigest.Length != 32)
        {
            throw new ArgumentException("Invalid ingestion key or canonical request digest.", nameof(report));
        }

        var runKey = Key(report.RunId);
        var reportKey = Key(report.ReportId);
        var created = Utc(report.CreatedAt);
        var started = Utc(report.StartedAt);
        var finished = Utc(report.FinishedAt);
        if (started < created || finished < created || finished < started)
        {
            throw new ArgumentException("Invalid run chronology.", nameof(report));
        }

        var executions = Initialized(report.Executions).ToDictionary(execution => execution.Id);
        var findings = Initialized(report.Findings).ToDictionary(finding => finding.Id);
        var lifecycles = Initialized(report.Lifecycles).ToDictionary(lifecycle => lifecycle.Id);
        var assessments = Initialized(report.Assessments).ToDictionary(assessment => (assessment.Kind, assessment.Number));
        var artifacts = Initialized(report.Artifacts).ToDictionary(artifact => artifact.Id, StringComparer.Ordinal);
        var results = Initialized(report.ReplayResults).ToDictionary(result => result.Number);
        var rows = new List<object>
        {
            new DetectionRunEntity
            {
                ProjectId = projectKey, RunId = runKey, ConfigurationVersionNo = report.ConfigurationVersion,
                RunKind = Token(report.RunKind, "historical", "analysis"),
                Status = Token(report.RunStatus, "submitted", "running", "completed", "incomplete", "failed", "cancelled", "unknown"),
                CreatedAt = created, StartedAt = started, FinishedAt = finished
            },
            new DetectionReportEntity
            {
                ProjectId = projectKey, RunId = runKey, ReportId = reportKey, SchemaVersion = 1, CreatedAt = created,
                IngestionKey = report.IngestionKey, RequestSha256 = report.RequestDigest.ToArray(),
                Report = ObjectJson(report.ReportJson), SourceReportId = report.SourceReportId
            }
        };

        foreach (var execution in executions.Values)
        {
            rows.Add(new ScenarioExecutionEntity
            {
                ProjectId = projectKey,
                RunId = runKey,
                ExecutionId = Key(execution.Id),
                ScenarioId = OptionalKey(execution.ScenarioId),
                StartedAt = Utc(execution.StartedAt),
                ExecutionSource = Token(execution.Source, "ReadExecution", "OwnerRuntime", "AuthorizedHttpLifecycle", "AuthorizedInMemoryLifecycle"),
                ExecutionStatus = execution.Status is { } status ? Token(status, "Pending", "Running", "Completed", "Failed") : null,
                Operation = Operation(execution.Operation),
                ResourceType = execution.ResourceType,
                ResourceId = execution.ResourceId
            });
        }

        foreach (var finding in findings.Values)
        {
            if (!executions.ContainsKey(finding.ExecutionId) ||
                finding.Verdict is not (FindingVerdict.ConfirmedViolation or FindingVerdict.PotentialViolation))
            {
                throw new ArgumentException("Finding requires a qualifying verdict and an execution in the submitted run.", nameof(report));
            }

            rows.Add(new FindingEntity
            {
                ProjectId = projectKey,
                RunId = runKey,
                ExecutionId = Key(finding.ExecutionId),
                FindingId = Key(finding.Id),
                OriginalVerdict = finding.Verdict.ToString(),
                RecordedAt = Utc(finding.RecordedAt)
            });
        }

        foreach (var lifecycle in lifecycles.Values)
        {
            ArgumentOutOfRangeException.ThrowIfZero(lifecycle.SchemaVersion);
            rows.Add(new RunLifecycleEntity
            {
                ProjectId = projectKey,
                RunId = runKey,
                LifecycleId = Key(lifecycle.Id),
                SchemaVersion = lifecycle.SchemaVersion,
                UnresolvedCleanup = Flag(lifecycle.UnresolvedCleanup),
                History = ObjectJson(lifecycle.HistoryJson),
                ContentSha256 = SHA256.HashData(Encoding.UTF8.GetBytes(lifecycle.HistoryJson)),
                CreatedAt = created
            });
        }

        foreach (var assessment in assessments.Values)
        {
            ArgumentOutOfRangeException.ThrowIfZero(assessment.Number);
            if ((assessment.ExecutionId is { } execution && !executions.ContainsKey(execution)) ||
                (assessment.FindingId is { } finding && (!findings.TryGetValue(finding, out var original) ||
                    original.ExecutionId != assessment.ExecutionId || original.Verdict != assessment.Verdict)) ||
                (assessment.LifecycleId is { } lifecycle && !lifecycles.ContainsKey(lifecycle)) ||
                (assessment.EvidenceStatus == "policy_only" && (assessment.Verdict != null ||
                    assessment.ExecutionId != null || assessment.FindingId != null || assessment.LifecycleId != null)))
            {
                throw new ArgumentException("Assessment associations are inconsistent with the submitted run.", nameof(report));
            }

            rows.Add(new ReportAssessmentEntity
            {
                ProjectId = projectKey,
                RunId = runKey,
                ReportId = reportKey,
                EntryKind = Token(assessment.Kind, "assessment", "verification"),
                EntryNo = assessment.Number,
                ExecutionId = OptionalKey(assessment.ExecutionId),
                FindingId = OptionalKey(assessment.FindingId),
                LifecycleId = OptionalKey(assessment.LifecycleId),
                Verdict = Verdict(assessment.Verdict),
                ExpectedAllowed = Flag(assessment.ExpectedAllowed),
                EvidenceStatus = Token(assessment.EvidenceStatus,
                    "sufficient", "insufficient", "unknown", "policy_only"),
                SourceAssessmentId = assessment.SourceAssessmentId,
                Source = assessment.Source,
                Operation = Operation(assessment.Operation),
                Evidence = assessment.EvidenceJson is { } evidence ? ObjectJson(evidence) : null
            });
        }

        foreach (var artifact in artifacts.Values)
        {
            token.ThrowIfCancellationRequested();
            if (!artifactValidator.Execute(artifact).Succeeded)
            {
                throw new ArgumentException("The recorded evidence artifact failed admission.", nameof(report));
            }

            using var stream = new MemoryStream();
            RecordedEvidenceArtifactJson.Write(stream, artifact);
            if (stream.Length > 1048576)
            {
                throw new ArgumentException("The canonical artifact exceeds 1 MiB.", nameof(report));
            }

            var bytes = stream.ToArray();
            rows.Add(new ReplayArtifactEntity
            {
                ProjectId = projectKey,
                ArtifactId = artifact.Id,
                ArtifactVersion = (ushort)artifact.Version,
                CanonicalBytes = bytes,
                PayloadSha256 = SHA256.HashData(bytes),
                CreatedAt = created
            });
        }

        foreach (var result in results.Values)
        {
            ArgumentOutOfRangeException.ThrowIfZero(result.Number);
            var artifact = result.ArtifactId is { } artifactId ? artifacts.GetValueOrDefault(artifactId) : null;
            var original = result.OriginalVerdict;
            var calculated = result.CalculatedVerdict;
            var valid = result.Outcome switch
            {
                ReplayComparisonOutcome.Match => artifact != null && original != null && calculated == original,
                ReplayComparisonOutcome.Mismatch => artifact != null && original != null && calculated != null && calculated != original,
                ReplayComparisonOutcome.Unavailable => artifact != null && original != null && calculated == null,
                ReplayComparisonOutcome.InvalidInput => result.ArtifactId == null && original == null && calculated == null,
                _ => false
            };
            if (!valid || (artifact != null && artifact.OriginalVerdict != original) ||
                (result.OriginalEntryKind == null) != (result.OriginalEntryNumber == null) ||
                (result.OriginalEntryKind is { } kind && (artifact == null ||
                    !assessments.TryGetValue((kind, result.OriginalEntryNumber!.Value), out var assessment) ||
                    assessment.SourceAssessmentId != artifact.AssessmentId || assessment.ExecutionId != artifact.ExecutionId ||
                    assessment.Verdict != original)))
            {
                throw new ArgumentException("Replay associations or verdicts contradict the submitted results.", nameof(report));
            }

            rows.Add(new ReportReplayResultEntity
            {
                ProjectId = projectKey,
                RunId = runKey,
                ReportId = reportKey,
                ResultNo = result.Number,
                ArtifactId = result.ArtifactId,
                OriginalEntryKind = result.OriginalEntryKind,
                OriginalEntryNo = result.OriginalEntryNumber,
                Outcome = result.Outcome.ToString(),
                OriginalVerdict = Verdict(original),
                CalculatedVerdict = Verdict(calculated),
                Details = ObjectJson(result.DetailsJson)
            });
        }

        return rows;
    }

    private static byte[]? OptionalKey(Guid? id) => id is { } value ? Key(value) : null;
    private static byte? Flag(bool? value) => value is { } flag ? flag ? (byte)1 : (byte)0 : null;
    private static string? Operation(string? value) => value is null ? null : Token(value, "Read", "Write", "Delete");
    private static string? Verdict(FindingVerdict? value) => value is null ? null :
        Enum.IsDefined(value.Value) ? value.Value.ToString() : throw new ArgumentException("Unsupported verdict.");
}
