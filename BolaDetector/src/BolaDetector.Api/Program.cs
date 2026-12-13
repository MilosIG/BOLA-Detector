using BolaDetector.Api.Authentication;
using BolaDetector.Api.Authorization;
using BolaDetector.Api.Endpoints;
using BolaDetector.Api.Registration;
using BolaDetector.Application;
using BolaDetector.Engine;
using BolaDetector.Infrastructure;
using Microsoft.AspNetCore.Authorization;

var builder = WebApplication.CreateBuilder(args);
var connection = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException("ConnectionStrings:Default is required.");
builder.Services.AddBolaPersistence(connection);
builder.Services.AddAuthorization();
builder.Services.AddScoped<IAuthorizationHandler, ProjectOwnerHandler>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<CreateProject>();
builder.Services.AddScoped<ChangeProject>();
builder.Services.AddScoped<ReadManagedProjects>();
builder.Services.AddScoped<ManageOpenApiSpecifications>();
builder.Services.AddScoped<ManageAuthorizationModels>();
builder.Services.AddScoped<ManageDetectionConfigurations>();
builder.Services.AddScoped<SubmitDetectionRun>();
builder.Services.AddScoped<ReadDetectionRuns>();
builder.Services.AddSingleton<IScenarioGenerator, BolaScenarioGenerator>();
builder.Services.AddScoped<PrepareManagedDetectionRun>();
builder.Services.AddSingleton<IManagedConfigurationParser, JsonManagedConfigurationParser>();
builder.Services.AddSingleton<DiscoverOpenApi>();
builder.Services.AddSingleton<MapOpenApiAuthorization>();
builder.Services.AddSingleton<AnalyzeOpenApiCoverage>();
builder.Services.AddSingleton<PlanOpenApiVerification>();
builder.Services.AddSingleton<ValidateOpenApiStageConsistency>();
builder.Services.AddSingleton<IAuthorizationModelParser, JsonAuthorizationModelParser>();
builder.Services.AddPlatformSessions();
builder.Services.AddPlatformRegistration();
builder.Services.AddSingleton<IAuthorizationOracle, AuthorizationOracle>();
builder.Services.AddSingleton<OpenApiImporter>();
builder.Services.AddSingleton<IOpenApiImporter>(services => services.GetRequiredService<OpenApiImporter>());
builder.Services.AddSingleton<IOpenApiUploadInspector>(services => services.GetRequiredService<OpenApiImporter>());
var app = builder.Build();
app.UseMiddleware<PlatformErrorMiddleware>();
app.UseAuthentication();
app.UseAuthorization();
app.MapPlatformEndpoints();
app.MapSessionEndpoints();
if (app.Configuration.GetValue<bool>("Registration:Enabled"))
{
    app.MapRegistrationEndpoints();
}

app.MapProjectEndpoints();
app.Run();
public partial class Program { }
