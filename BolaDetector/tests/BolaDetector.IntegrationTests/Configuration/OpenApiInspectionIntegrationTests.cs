using BolaDetector.Application;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace BolaDetector.IntegrationTests;

public class OpenApiInspectionIntegrationTests
{
    [Test]
    public async Task InspectionRegistration_ResolvesBothContractsAndLoadsLocalFixtures()
    {
        using var provider = new ServiceCollection().AddOpenApiInspection().AddBolaDetection().BuildServiceProvider();
        var inspector = provider.GetRequiredService<IOpenApiInspector>();
        Assert.That(provider.GetServices<IOpenApiInspector>().Count(), Is.EqualTo(1));
        Assert.That(provider.GetRequiredService<IOpenApiImporter>(), Is.SameAs(inspector));
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "BolaDetector.sln")))
            directory = directory.Parent;
        var root = Path.Combine(directory!.FullName, "configs");

        var result = await inspector.InspectFileAsync(Path.Combine(root, "openapi-example.yaml"));
        var missing = await inspector.InspectFileAsync(Path.Combine(root, "unavailable-inspection-fixture.yaml"));
        var format = await inspector.InspectFileAsync(Path.Combine(root, "specification.txt"));
        var remote = await inspector.InspectFileAsync("https://api.example.invalid/specification.yaml");

        Assert.That(result.Succeeded, Is.True);
        Assert.That(missing.Diagnostics.Single().Code, Is.EqualTo("OA_NOT_FOUND"));
        Assert.That(format.Diagnostics.Single().Code, Is.EqualTo("OA_FORMAT"));
        Assert.That(remote.Diagnostics.Single().Code, Is.EqualTo("OA_PATH"));
    }
}
