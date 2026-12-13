using BolaDetector.Application;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BolaDetector.Worker;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            var builder = Host.CreateApplicationBuilder(args);
            builder.Logging.ClearProviders().AddConsole();
            // Keep provider diagnostics and connection details out of operational logs.
            builder.Services.PostConfigure<LoggerFilterOptions>(options =>
            {
                options.Rules.Clear();
                options.AddFilter((category, _) => category == typeof(SubmittedRunWorker).FullName);
            });
            Configure(builder.Services, builder.Configuration);
            await builder.Build().RunAsync();
            return 0;
        }
        catch (Exception)
        {
            Console.Error.WriteLine("The managed run host could not start or continue. Check worker settings and database availability.");
            return 1;
        }
    }

    internal static void Configure(IServiceCollection services, IConfiguration configuration)
    {
        var connection = configuration.GetConnectionString("Default");
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("The worker requires a database connection.");

        var settings = configuration.GetSection("Worker").Get<WorkerSettings>() ?? new();
        settings.Validate();
        services.AddSingleton(settings);
        services.AddSingleton(TimeProvider.System);
        services.AddManagedRunPersistence(connection);
        services.AddManagedRunPlanning();
        services.AddScoped<IManagedRunCoordinator, CoordinateManagedRun>();
        services.AddScoped<ReconcileInterruptedRun>();
        // No durable managed outcome adapter exists. Leave IManagedRunDispatcher unregistered.
        services.AddHostedService<SubmittedRunWorker>();
    }
}
