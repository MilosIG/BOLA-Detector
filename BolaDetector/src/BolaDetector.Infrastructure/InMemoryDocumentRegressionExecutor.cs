using System.Collections.Immutable;
using BolaDetector.Application;
using static BolaDetector.Application.DocumentRegressionOperation;

namespace BolaDetector.Infrastructure;

public sealed class InMemoryDocumentRegressionExecutor : IDocumentRegressionExecutor
{
    public RegressionSequenceExecution Execute(ImmutableArray<DocumentRegressionStep> steps)
    {
        var documents = new Dictionary<Guid, string>();
        var observations = ImmutableArray.CreateBuilder<RegressionAssertionObservation>();
        Guid? documentId = null;
        string? error = null;
        var cleanup = ResourceCleanupStatus.NotRequired;
        const string createdTitle = "Synthetic document";
        const string updatedTitle = "Updated synthetic document";

        try
        {
            foreach (var step in steps)
            {
                switch (step.Operation)
                {
                    case Create when documentId is null:
                        documentId = Guid.NewGuid();
                        documents.Add(documentId.Value, createdTitle);
                        break;
                    case Update when documentId is { } updateId && documents.ContainsKey(updateId):
                        documents[updateId] = updatedTitle;
                        break;
                    case Delete when documentId is { } deleteId && documents.Remove(deleteId):
                        break;
                    case VerifyCreated or VerifyUpdated or VerifyAbsent:
                        observations.Add(new(step.Id, ReadState()));
                        break;
                    case Observe when ReadState() is RegressionDocumentState.Created or RegressionDocumentState.Updated:
                        break;
                    default:
                        error = $"The {step.Operation} operation could not run in the current document state.";
                        break;
                }
                if (error is not null)
                    break;
            }
        }
        finally
        {
            if (documentId is { } id && documents.Remove(id))
                cleanup = ResourceCleanupStatus.Completed;
        }

        return new(documentId, observations.ToImmutable(), cleanup, error);

        RegressionDocumentState? ReadState()
        {
            if (documentId is not { } id)
                return null;
            if (!documents.TryGetValue(id, out var title))
                return RegressionDocumentState.Absent;
            return title switch
            {
                createdTitle => RegressionDocumentState.Created,
                updatedTitle => RegressionDocumentState.Updated,
                _ => null
            };
        }
    }
}
