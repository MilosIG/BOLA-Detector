using BolaDetector.Application;
using BolaDetector.Engine;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
namespace BolaDetector.Infrastructure;

public static class DetectionServiceCollectionExtensions
{
    public static IServiceCollection AddManagedRunPlanning(this IServiceCollection services)
    {
        services.AddScoped<ManageDetectionConfigurations>();
        services.AddScoped<ReadDetectionRuns>();
        services.AddSingleton<IScenarioGenerator, BolaScenarioGenerator>();
        services.AddScoped<PrepareManagedDetectionRun>();
        services.AddSingleton<IManagedConfigurationParser, JsonManagedConfigurationParser>();
        services.AddSingleton<DiscoverOpenApi>();
        services.AddSingleton<MapOpenApiAuthorization>();
        services.AddSingleton<AnalyzeOpenApiCoverage>();
        services.AddSingleton<PlanOpenApiVerification>();
        services.AddSingleton<ValidateOpenApiStageConsistency>();
        services.AddSingleton<IAuthorizationModelParser, JsonAuthorizationModelParser>();
        services.AddSingleton<IAuthorizationOracle, AuthorizationOracle>();
        services.AddSingleton<OpenApiImporter>();
        services.AddSingleton<IOpenApiImporter>(services => services.GetRequiredService<OpenApiImporter>());
        services.AddSingleton<IOpenApiUploadInspector>(services => services.GetRequiredService<OpenApiImporter>());
        return services;
    }

    public static IServiceCollection AddRecordedEvidenceArtifactPersistence(this IServiceCollection services)
    {
        services.AddRecordedEvidenceArtifacts();
        services.TryAddSingleton<IRecordedEvidenceArtifactStore, LocalRecordedEvidenceArtifactStore>();
        services.TryAddSingleton<PersistRecordedEvidenceArtifact>();
        services.TryAddSingleton<ValidateReplayWorkflowConsistency>();
        services.TryAddSingleton<RunReplayWorkflow>();
        return services;
    }

    public static IServiceCollection AddRecordedEvidenceArtifacts(this IServiceCollection services)
    {
        services.TryAddSingleton<ValidateRecordedEvidenceArtifact>();
        services.TryAddSingleton<BuildRecordedEvidenceArtifact>();
        services.TryAddSingleton<ReanalyzeRecordedEvidence>();
        services.TryAddSingleton<CompareReplayResults>();
        return services;
    }

    public static IServiceCollection AddOpenApiWorkflowValidation(this IServiceCollection services)
    {
        services.AddOpenApiVerificationPlanning();
        services.TryAddSingleton<ValidateOpenApiStageConsistency>();
        services.TryAddSingleton<ValidateOpenApiWorkflow>();
        return services;
    }

    public static IServiceCollection AddOpenApiVerificationPlanning(this IServiceCollection services)
    {
        services.AddOpenApiCoverageAnalysis();
        services.TryAddSingleton<PlanOpenApiVerification>();
        return services;
    }

    public static IServiceCollection AddOpenApiCoverageAnalysis(this IServiceCollection services)
    {
        services.AddOpenApiAuthorizationMapping();
        services.TryAddSingleton<AnalyzeOpenApiCoverage>();
        return services;
    }

    public static IServiceCollection AddOpenApiAuthorizationMapping(this IServiceCollection services)
    {
        services.AddOpenApiDiscovery();
        services.TryAddSingleton<IAuthorizationOracle, AuthorizationOracle>();
        services.TryAddSingleton<IOpenApiMappingLoader, JsonOpenApiMappingLoader>();
        services.TryAddSingleton<MapOpenApiAuthorization>();
        return services;
    }

    public static IServiceCollection AddOpenApiDiscovery(this IServiceCollection services)
    {
        services.AddOpenApiInspection();
        services.TryAddSingleton<DiscoverOpenApi>();
        return services;
    }

    public static IServiceCollection AddOpenApiInspection(this IServiceCollection services)
    {
        services.TryAddSingleton<OpenApiImporter>();
        services.TryAddSingleton<IOpenApiImporter>(provider => provider.GetRequiredService<OpenApiImporter>());
        services.TryAddSingleton<IOpenApiInspector>(provider => provider.GetRequiredService<OpenApiImporter>());
        return services;
    }

    public static IServiceCollection AddDetectionEvaluation(this IServiceCollection services)
    {
        services.AddUnifiedDetectionAnalysis();
        services.AddTransient<RunDetectionEvaluation>();
        return services;
    }

    public static IServiceCollection AddUnifiedDetectionAnalysis(this IServiceCollection services)
    {
        services.AddRecordedWriteAnalysis();
        services.AddRecordedDeleteAnalysis();
        services.AddTransient<RunUnifiedDetectionAnalysis>();
        return services;
    }

    public static IServiceCollection AddRecordedDeleteAnalysis(this IServiceCollection services)
    {
        services.TryAddSingleton<IAuthorizationOracle, AuthorizationOracle>();
        services.AddTransient<EvaluateRecordedDelete>();
        return services;
    }

    public static IServiceCollection AddRecordedWriteAnalysis(this IServiceCollection services)
    {
        services.TryAddSingleton<IAuthorizationOracle, AuthorizationOracle>();
        services.TryAddSingleton<IRecordedWriteEvidencePreparer, JsonRecordedWriteEvidencePreparer>();
        services.AddTransient<EvaluateRecordedWrite>();
        return services;
    }

    public static IServiceCollection AddRelatedResourceSequences(this IServiceCollection services)
    {
        services.AddSingleton<IRelatedResourceSessionFactory, InMemoryRelatedResourceSessions>();
        services.AddTransient<IRelatedResourceSequenceExecutor, RelatedResourceSequenceExecutor>();
        return services;
    }

    public static IServiceCollection AddLocalDocumentSequences(this IServiceCollection services)
    {
        services.TryAddSingleton<LocalTargetAddressPolicy>();
        services.TryAddSingleton<ITestCredentialProvider, EnvironmentTestCredentialProvider>();
        services.AddTransient<IDocumentSequenceExecutor, DocumentSequenceExecutor>();
        services.AddHttpClient<IOwnedDocumentClient, LocalOwnedDocumentClient>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false });
        return services;
    }

    public static IServiceCollection AddLocalHttpRelatedResourceSequences(this IServiceCollection services)
    {
        services.TryAddSingleton<ITestCredentialProvider, EnvironmentTestCredentialProvider>();
        services.AddHttpClient(nameof(LocalHttpRelatedResourceSessions), client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
            .AddTypedClient((client, provider) => new LocalHttpRelatedResourceSessions(client, provider.GetRequiredService<ITestCredentialProvider>()));
        services.AddTransient<IRelatedResourceSessionFactory>(provider => provider.GetRequiredService<LocalHttpRelatedResourceSessions>());
        services.AddTransient<ILiveRelatedResourceSequenceExecutor, RelatedResourceSequenceExecutor>();
        services.AddTransient<IRelatedResourceSequenceExecutor>(provider => provider.GetRequiredService<ILiveRelatedResourceSequenceExecutor>());
        services.AddTransient<IOwnerRelatedResourceSequenceExecutor>(provider =>
        {
            var sessions = provider.GetRequiredService<LocalHttpRelatedResourceSessions>();
            return new RelatedResourceSequenceExecutor(sessions, sessions);
        });
        return services;
    }

    public static IServiceCollection AddBolaDetection(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IAuthorizationOracle, AuthorizationOracle>();
        services.AddSingleton<IScenarioGenerator, BolaScenarioGenerator>();
        services.AddTransient<IDetectionEngine, DetectionEngine>();
        services.AddTransient<RunDetection>();
        services.AddSingleton<LocalTargetAddressPolicy>();
        services.AddSingleton<ITestCredentialProvider, EnvironmentTestCredentialProvider>();
        services.AddSingleton<IReadEvidenceVerifier, JsonReadEvidenceVerifier>();
        services.AddOpenApiInspection();
        services.AddSingleton<IDetectionConfigurationLoader, JsonDetectionConfigurationLoader>();
        services.AddSingleton<IDetectionReportWriter, JsonDetectionReportWriter>();
        services.AddHttpClient<IScenarioRequestExecutor, HttpScenarioRequestExecutor>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false });
        return services;
    }
}
