using BolaDetector.Application;
using BolaDetector.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MySqlConnector;
namespace BolaDetector.Infrastructure;

public static class PersistenceServiceCollectionExtensions
{
    public static IServiceCollection AddBolaPersistence(this IServiceCollection services, string connectionString)
    {
        services.AddManagedRunPersistence(connectionString);
        services.AddIdentityCore<IdentityUser>().AddSignInManager().AddEntityFrameworkStores<BolaDbContext>();
        services.AddScoped<IUserValidator<IdentityUser>, IdentityEmailCollisionValidator>();
        services.AddScoped<EfApiProjectReader>();
        services.AddScoped<IApiProjectReader>(provider => provider.GetRequiredService<EfApiProjectReader>());
        services.AddScoped<IProjectAccessReader>(provider => provider.GetRequiredService<EfApiProjectReader>());
        services.AddScoped<IManagedProjectReader>(provider => provider.GetRequiredService<EfApiProjectReader>());
        services.AddScoped<IProjectPersistence, EfProjectPersistence>();
        services.AddScoped<IProjectLifecyclePersistence, EfProjectLifecyclePersistence>();
        services.AddScoped<IDetectionRunSubmissionStore, EfDetectionRunSubmissionStore>();
        services.AddScoped<IOwnedRunCancellationStore, EfDetectionRunLifecycleStore>();
        services.AddScoped<IPreparedReportPersistence, EfPreparedReportPersistence>();
        services.TryAddSingleton<ValidateRecordedEvidenceArtifact>();
        return services;
    }

    public static IServiceCollection AddManagedRunPersistence(this IServiceCollection services, string connectionString)
    {
        services.AddDbContextFactory<BolaDbContext>(options =>
        {
            var settings = new MySqlConnectionStringBuilder(connectionString) { GuidFormat = MySqlGuidFormat.None };
            options.UseMySql(settings.ConnectionString, new MySqlServerVersion(new Version(8, 4, 0)));
        }, ServiceLifetime.Scoped);
        services.AddScoped<IOpenApiSpecificationStore, EfOpenApiSpecificationStore>();
        services.AddScoped<IAuthorizationModelStore, EfAuthorizationModelStore>();
        services.AddScoped<IDetectionConfigurationStore, EfDetectionConfigurationStore>();
        services.AddScoped<IDetectionRunReader, EfDetectionRunReader>();
        services.AddScoped<IDetectionRunLifecycleStore, EfDetectionRunLifecycleStore>();
        services.AddScoped<IInterruptedRunStore, EfDetectionRunLifecycleStore>();
        services.AddScoped<ManageDetectionRunLifecycle>();
        services.AddScoped<ISubmittedRunDiscovery, EfSubmittedRunDiscovery>();
        return services;
    }
}
