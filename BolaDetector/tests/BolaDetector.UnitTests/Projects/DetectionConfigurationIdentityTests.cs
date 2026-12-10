using BolaDetector.Application;
using BolaDetector.Infrastructure;
using NUnit.Framework;

namespace BolaDetector.UnitTests.Projects;

[TestFixture]
public sealed class DetectionConfigurationIdentityTests
{
    [Test]
    public void DigestBindsExactPayloadSchemaAndBothVersionKeys()
    {
        var original = new ConfigurationInput(1, 2, 3, "{\"x\":1}");
        var digest = ManageDetectionConfigurations.ComputeDigest(original);
        Assert.That(digest, Has.Length.EqualTo(32));
        Assert.That(ManageDetectionConfigurations.ComputeDigest(original with { }), Is.EqualTo(digest));
        foreach (var different in new[]
        {
            original with { SchemaVersion = 2 },
            original with { AuthorizationModelVersion = 3 },
            original with { OpenApiSpecificationVersion = 2 },
            original with { OpenApiSpecificationVersion = null },
            original with { Json = "{ \"x\":1}" }
        })
            Assert.That(ManageDetectionConfigurations.ComputeDigest(different), Is.Not.EqualTo(digest));
    }

    [TestCase("{\"version\":1,\"resources\":[],\"relationships\":[],\"operations\":[],\"authorizationModel\":\"model.json\"}")]
    [TestCase("{\"version\":1,\"resources\":[],\"relationships\":[],\"operations\":[],\"OPERATIONS\":[]}")]
    [TestCase("{\"version\":\"1\",\"resources\":[],\"relationships\":[],\"operations\":[]}")]
    [TestCase("{\"version\":1,\"resources\":[],\"operations\":[]}")]
    public void InvalidOrFileOrientedMappingsAreRejected(string json)
    {
        var parser = new JsonManagedConfigurationParser();
        Assert.Throws<ConfigurationValidationException>(() => parser.ParseMapping(json, default));
    }

    [Test]
    public void StructuralComparisonToleratesObjectNormalizationAndPreservesArrayOrdering()
    {
        var parser = new JsonManagedConfigurationParser();
        Assert.That(parser.MatchesModel("{\"values\":[1,2],\"enabled\":true}", "{ \"enabled\": true, \"values\": [1, 2] }"), Is.True);
        Assert.That(parser.MatchesModel("{\"values\":[1,2]}", "{\"values\":[2,1]}"), Is.False);
    }
}
