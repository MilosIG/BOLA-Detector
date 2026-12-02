using System.Text.Json;
using System.Text.Json.Nodes;
using BolaDetector.Application;
using BolaDetector.Domain;

namespace BolaDetector.Infrastructure;

public sealed class JsonRecordedWriteEvidencePreparer : IRecordedWriteEvidencePreparer
{
    public RecordedWriteEvidence Prepare(string resourceId, ResourceSnapshot before, ResourceSnapshot after,
        string protectedField, string intendedValue)
    {
        try
        {
            var initial = ReadState(before, resourceId);
            var final = ReadState(after, resourceId);
            if (initial is null || final is null ||
                !initial.TryGetPropertyValue(protectedField, out var initialValue) ||
                !final.TryGetPropertyValue(protectedField, out var finalValue))
                return RecordedWriteEvidence.Unavailable;

            var intended = EvidenceJson.Parse(intendedValue);
            if (!JsonNode.DeepEquals(initialValue, intended) && JsonNode.DeepEquals(finalValue, intended))
                return RecordedWriteEvidence.IntendedChange;

            return JsonNode.DeepEquals(initial, final) ? RecordedWriteEvidence.Unchanged : RecordedWriteEvidence.OtherChange;
        }
        catch (JsonException)
        {
            return RecordedWriteEvidence.Unavailable;
        }
        catch (ArgumentException)
        {
            return RecordedWriteEvidence.Unavailable;
        }
    }

    private static JsonObject? ReadState(ResourceSnapshot snapshot, string resourceId) =>
        snapshot.IsReadable && snapshot.Content is not null && snapshot.ResourceId == resourceId
            ? EvidenceJson.Parse(snapshot.Content) as JsonObject
            : null;
}
