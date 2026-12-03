using System.Text.Json;
using System.Text.Json.Serialization;
using BolaDetector.Application;
using BolaDetector.Domain;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BolaDetector.Demo;

internal static class OpenApiOwnerReadDemo
{
    internal static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        if (args.Length != 2)
            throw new ArgumentException("Provide the local owner Read specification and mapping paths.");

        var services = new ServiceCollection().AddBolaDetection().AddOpenApiWorkflowValidation();
        services.AddSingleton<ITestCredentialProvider>(new FixtureOwnerCredentialProvider());
        services.AddTransient<ObserveOpenApiOwnerRead>();
        using var provider = services.BuildServiceProvider();

        var result = await provider.GetRequiredService<ObserveOpenApiOwnerRead>().ExecuteAsync(args[0], args[1],
            "GET /documents/{documentId}", AuthorizationContext.Owner, cancellationToken);
        var options = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
        Console.WriteLine(JsonSerializer.Serialize(result, options));
        return result.Outcome switch
        {
            OpenApiOwnerReadOutcome.Verified => 0,
            OpenApiOwnerReadOutcome.Rejected => 1,
            _ => 2
        };
    }

    internal sealed class FixtureOwnerCredentialProvider : ITestCredentialProvider
    {
        private readonly EnvironmentTestCredentialProvider provider = new();

        public string Resolve(TestIdentity identity)
        {
            if (identity.CredentialReference != "env:ALICE_TEST_USER" || provider.Resolve(identity) != "alice")
                throw new InvalidOperationException("The seeded fixture owner credential is required.");
            return "alice";
        }
    }
}
