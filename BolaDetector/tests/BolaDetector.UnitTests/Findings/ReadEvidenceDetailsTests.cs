using BolaDetector.Application;
using BolaDetector.Infrastructure;
using NUnit.Framework;

namespace BolaDetector.UnitTests;

public class ReadEvidenceDetailsTests
{
    [TestCase("""{"b":[true,null],"a":{"x":"\u0079"}}""", """{ "a":{"x":"y"}, "b":[true,null]}""", true)]
    [TestCase("[1,2]", "[2,1]", false)]
    [TestCase("1", "1.0", true)]
    [TestCase("100", "1e2", true)]
    [TestCase("-0.0", "0", true)]
    [TestCase("10e999999999999999999999", "1e1000000000000000000000", true)]
    [TestCase("true", "false", false)]
    [TestCase("1", "\"1\"", false)]
    [TestCase("123456789012345678901", "123456789012345678902", false)]
    [TestCase("""{"x":null}""", "{}", false)]
    public void Verify_UsesStructuralJsonSemantics(string before, string after, bool equal)
    {
        var result = Verify("{\"id\":\"item\",\"second\":true,\"first\":" + before + "}",
            "{\"id\":\"item\",\"second\":true,\"first\":" + after + "}");

        Assert.That(result.BaselineVerified, Is.True);
        Assert.That(result.ProtectedDataMatched, Is.EqualTo(equal));
        Assert.That(result.Details!.Fields[0].Comparison, Is.EqualTo(equal ? ReadFieldComparison.Equal : ReadFieldComparison.Different));
    }

    [TestCase("""{"id":"item","first":null}""", true, ReadEvidenceCompleteness.Absent, ReadFieldPresence.Null, ReadFieldPresence.Missing)]
    [TestCase("""{"id":"item","first":true}""", true, ReadEvidenceCompleteness.Partial, ReadFieldPresence.Present, ReadFieldPresence.Missing)]
    [TestCase("""{"id":"other","first":true,"second":true}""", false, ReadEvidenceCompleteness.Complete,
        ReadFieldPresence.Present, ReadFieldPresence.Present)]
    [TestCase("""{"first":true,"second":true}""", null, ReadEvidenceCompleteness.Complete, ReadFieldPresence.Present, ReadFieldPresence.Present)]
    public void Verify_SeparatesIdentityFromFieldAvailability(string actual, bool? identity, ReadEvidenceCompleteness completeness,
        ReadFieldPresence first, ReadFieldPresence second)
    {
        var result = Verify("""{"id":"item","first":true,"second":true}""", actual);
        var details = result.Details!;

        Assert.That(result.ProtectedDataMatched, Is.False);
        Assert.That(details.Actual.ResourceIdentityVerified, Is.EqualTo(identity));
        Assert.That(details.Actual.ProtectedFields, Is.EqualTo(completeness));
        Assert.That(details.Fields.Select(field => field.Actual), Is.EqualTo(new[] { first, second }));
        var modified = details.Fields.SetItem(0, details.Fields[0] with { Name = "replacement" });
        Assert.That(modified[0].Name, Is.EqualTo("replacement"));
        Assert.That(details.Fields[0].Name, Is.EqualTo("first"));
    }

    [TestCase("{")]
    [TestCase("""{"id":"item","first":"\uD800","second":true}""")]
    [TestCase("""{"id":"item","first":{"x":null,"x":true},"second":true}""")]
    public void Verify_RejectsMalformedAndAmbiguousDocuments(string actual)
    {
        var result = Verify("""{"id":"item","first":true,"second":true}""", actual);

        Assert.That(result.ProtectedDataMatched, Is.False);
        Assert.That(result.Details!.Actual.Issue, Is.EqualTo(ReadEvidenceIssue.InvalidJson));
        Assert.That(result.Details.Actual.ResourceIdentityVerified, Is.Null);
        Assert.That(result.Details.Actual.ProtectedFields, Is.EqualTo(ReadEvidenceCompleteness.Unavailable));
    }

    private static ReadEvidence Verify(string baseline, string actual)
    {
        var input = DetectionTestFixture.Config();
        input.ProtectedProperties.Clear();
        input.ProtectedProperties.AddRange(["second", "first"]);
        return new JsonReadEvidenceVerifier().Verify("item", new("/fixture", new(200, baseline.Length, null), baseline),
            new("/fixture", new(200, actual.Length, null), actual), ValidatedDetectionConfiguration.Create(input));
    }
}
