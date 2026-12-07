using System.Text.Json;
using System.Text.Json.Serialization;
using BolaDetector.Application;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BolaDetector.Demo;

internal static class OpenApiFindingIntegrationDemo
{
    internal static async Task<int> RunAsync(string[] args, CancellationToken cancellationToken)
    {
        if (args.Length is not (3 or 4))
            throw new ArgumentException("Provide the local OpenAPI specification, mapping, lifecycle and optional evidence paths.");

        using var provider = new ServiceCollection().AddBolaDetection().AddOpenApiWorkflowValidation()
            .AddTransient<GenerateExecutableSequence>().AddSingleton<TraceFindingEvidence>()
            .AddTransient<VerifyControlledAuthorization>().AddTransient<AssessOpenApiFinding>().BuildServiceProvider();
        var assessor = provider.GetRequiredService<AssessOpenApiFinding>();
        var options = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
        if (args is ["--configured-report", var specification, var mapping, var path])
        {
            var workflow = await provider.GetRequiredService<ValidateOpenApiWorkflow>().ExecuteAsync(specification, mapping, cancellationToken);
            var report = await JsonDetectionReportReader.ReadAsync(path, cancellationToken);
            var assessments = report.Results.Select(result => assessor.FromConfigured(workflow, result, recorded: true)).ToArray();
            Console.WriteLine(JsonSerializer.Serialize(new { Workflow = workflow.Outcome, workflow.Diagnostics, Assessments = assessments }, options));
            return workflow.Succeeded ? 0 : 1;
        }

        var configuration = await new JsonMultiIdentityReadSequenceLoader().LoadGenerationAsync(args[2], cancellationToken);
        var generation = await provider.GetRequiredService<GenerateExecutableSequence>()
            .ExecuteAsync(args[0], args[1], configuration, cancellationToken);
        var step = generation.Steps.FirstOrDefault(item => item.OpenApiOperation is not null);
        if (generation.Sequence is null || step?.OpenApiOperation is not { } operation)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { generation.Outcome, generation.Diagnostics }, options));
            return 1;
        }

        var resource = generation.Sequence.Steps.Single(item => item.Id == step.StepId).Resource;
        var capture = CreateSyntheticCapture(operation, resource, step.Actor);
        var actual = capture.Observations[1];
        var matching = assessor.FromCapture(generation, capture);
        var mismatched = assessor.FromCapture(generation, capture with
        {
            Observations = capture.Observations.SetItem(1, actual with { OperationKey = "GET /unmapped/{id}" })
        });
        var incomplete = assessor.FromCapture(generation, capture with
        {
            Observations = capture.Observations.SetItem(1, actual with
            {
                Observation = actual.Observation with { Response = actual.Observation.Response with { Body = null } }
            })
        });
        var recorded = args.Length == 4
            ? assessor.FromRecorded(generation, (await new RedactedCaptureJson().LoadVerifiedAsync(args[3], cancellationToken)).Payload)
            : null;
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            Scope = "Offline correspondence of supplied local evidence and validated OpenAPI Read cases.",
            Matching = matching,
            Mismatched = mismatched,
            Incomplete = incomplete,
            Logical = assessor.FromExecution(generation, null).Where(item => item.Evidence.ExpectedAllowed == false),
            Recorded = recorded
        }, options));
        return matching.Correspondence == OpenApiFindingCorrespondence.Verified ? 0 : 2;
    }

    private static FixtureReadCapture CreateSyntheticCapture(LifecycleReadOperation operation, string resource, ReadSequenceActor actor)
    {
        var fixtureExecution = Guid.Parse("11111111-1111-1111-1111-111111111111");
        const string fixtureResource = "22222222222222222222222222222222";
        var path = operation.Operation.Path.Replace("{id}", fixtureResource, StringComparison.Ordinal);
        var body = JsonSerializer.Serialize(new { id = fixtureResource, title = "Synthetic fixture title" });
        CapturedFixtureRead Observation(int order) => new("GET", operation.Case.OperationKey, actor.Name, actor.OrganizationId,
            actor.OrganizationId, new(fixtureExecution, actor.Name, fixtureResource, new(path, new(200, body.Length, null), body)), order);
        return new(operation.Case.Id, resource, AuthorizationEvidenceSource.Synthetic, [Observation(1), Observation(2)]);
    }
}
