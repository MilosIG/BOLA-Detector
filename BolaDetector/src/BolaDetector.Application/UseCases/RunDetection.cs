namespace BolaDetector.Application;

public sealed class RunDetection(IScenarioGenerator generator, IDetectionEngine engine, TimeProvider timeProvider)
{
    public async Task<DetectionReport> ExecuteAsync(DetectionConfiguration configuration, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var snapshot = ValidatedDetectionConfiguration.Create(configuration);
        var results = new List<ScenarioResult>();
        foreach (var scenario in generator.Generate(snapshot))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var execution = await engine.ExecuteAsync(scenario, snapshot, cancellationToken);
            var result = execution.Result ?? throw new InvalidOperationException("An execution must provide a scenario result.");
            var operation = scenario.Steps.Count == 1 ? scenario.Steps[0] : null;
            var configured = snapshot.Operations.SingleOrDefault(item => item.Operation == operation &&
                item.ResourceType == scenario.Resource?.ResourceType);
            var rule = configured is null ? null : snapshot.Rules.SingleOrDefault(item =>
                item.ResourceType == configured.ResourceType && item.Action == configured.Action);
            var actor = snapshot.Identities.SingleOrDefault(item => item.Identity == scenario.Identity);
            var owner = snapshot.Identities.SingleOrDefault(item => item.Identity == scenario.OwnerIdentity);
            results.Add(result with
            {
                ExecutionTrace = new(execution.Id, execution.ScenarioId, execution.Status, execution.Finding,
                    operation, scenario.Resource, Describe(actor), Describe(owner), rule, result.PreparedEvidence)
            });
        }
        return new DetectionReport(timeProvider.GetUtcNow(), results);
    }

    private static ReadSequenceActor? Describe(ConfiguredIdentity? identity) => identity is null
        ? null : new(identity.Name, identity.Identity.Id, identity.Identity.OrganizationId);
}
