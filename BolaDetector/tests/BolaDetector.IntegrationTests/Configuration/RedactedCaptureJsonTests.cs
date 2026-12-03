using BolaDetector.Application;
using BolaDetector.Infrastructure;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

public class RedactedCaptureJsonTests
{
    [TestCase("version")]
    [TestCase("producer")]
    [TestCase("execution")]
    [TestCase("duplicate")]
    [TestCase("ordering")]
    [TestCase("secret")]
    public void Write_RejectsInvalidMetadataWithoutCreatingArtifact(string fault)
    {
        var payload = CreatePayload();
        var actual = payload.Observations[1];
        payload = fault switch
        {
            "version" => payload with { FormatVersion = 2 },
            "producer" => payload with { Producer = new("", "fixture", "1") },
            "execution" => payload with { Observations = payload.Observations.SetItem(1, actual with { ExecutionId = Guid.NewGuid() }) },
            "duplicate" => payload with { Observations = [payload.Observations[0], payload.Observations[0]] },
            "ordering" => payload with { Observations = payload.Observations.SetItem(1, actual with { Timestamp = payload.CreatedAt.AddMinutes(-1) }) },
            _ => payload
        };
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");

        Assert.ThrowsAsync<InvalidDataException>(() => new RedactedCaptureJson().WriteAsync(path, payload,
            fault == "secret" ? ["local-fixture"] : [], CancellationToken.None));
        Assert.That(File.Exists(path), Is.False);
    }

    private static RedactedCapturePayload CreatePayload()
    {
        var execution = Guid.NewGuid();
        var organization = Guid.NewGuid();
        var id = Guid.NewGuid().ToString("N");
        var time = DateTimeOffset.UnixEpoch.AddDays(1);
        var baseline = new RedactedReadObservation(execution, "GET", "/documents/" + id, "GET /documents/{documentId}",
            "alice", id, "alice", organization, organization, 200, 90, false, 1, time);
        return new(1, 1, new("local-fixture", "test", "1"), execution, time, "read-v1-case", "alice-document",
            AuthorizationEvidenceSource.Synthetic, [baseline,
                baseline with
                {
                    Actor = "bob",
                    StatusCode = 403,
                    BodyBytes = 0,
                    Order = 2,
                    Timestamp = time.AddSeconds(1)
                }], new(true, false, false, true));
    }
}
