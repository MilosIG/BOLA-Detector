using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Identity;
using static BolaDetector.Api.Authentication.AuthenticationHttp;

namespace BolaDetector.Api.Authentication;

internal static class SessionServices
{
    internal static void AddPlatformSessions(this IServiceCollection services)
    {
        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        services.ConfigureApplicationCookie(options =>
        {
            options.Cookie.Name = "__Host-Bola.Session";
            options.Cookie.Path = "/";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.ExpireTimeSpan = TimeSpan.FromMinutes(30);
            options.SlidingExpiration = false;
            options.Events.OnRedirectToLogin = context =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return AuthenticationRequired().ExecuteAsync(context.HttpContext);
            };
            options.Events.OnRedirectToAccessDenied = context =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return Problem(403, "access_denied", "Access is denied.").ExecuteAsync(context.HttpContext);
            };
            options.Events.OnValidatePrincipal = context =>
            {
                if (!context.Request.IsHttps || context.Principal?.Identity?.IsAuthenticated != true)
                {
                    context.RejectPrincipal();
                    return Task.CompletedTask;
                }

                return SecurityStampValidator.ValidatePrincipalAsync(context);
            };
        });
        services.AddOptions<IdentityOptions>().Configure<IConfiguration, IWebHostEnvironment>((options, configuration, environment) =>
        {
            options.SignIn.RequireConfirmedEmail = !environment.IsDevelopment() ||
                !configuration.GetValue<bool>("Session:AllowUnconfirmedDevelopmentAccounts");
            options.Lockout.AllowedForNewUsers = true;
            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
        });
        services.Configure<SecurityStampValidatorOptions>(options =>
            options.ValidationInterval = TimeSpan.FromMinutes(5));

        services.AddAntiforgery(options =>
        {
            options.HeaderName = AntiforgeryHeader;
            options.Cookie.Name = "__Host-Bola.Antiforgery";
            options.Cookie.Path = "/";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
        });

        services.AddDataProtection().SetApplicationName("BolaDetector.Platform");
        services.AddOptions<KeyManagementOptions>().Configure<IConfiguration, ILoggerFactory>((options, configuration, logs) =>
        {
            if (configuration["Session:KeyRingPath"] is { Length: > 0 } path)
            {
                if (!Path.IsPathFullyQualified(path))
                {
                    throw new InvalidOperationException("Session:KeyRingPath must be an absolute path outside the repository.");
                }

                var directory = Directory.CreateDirectory(path);
                options.XmlRepository = new FileSystemXmlRepository(directory, logs);
            }
        });
        services.AddSingleton<LoginLimits>();
        services.AddScoped<CurrentPlatformUser>();
    }
}

internal sealed class LoginLimits() : AuthenticationLimits(30, 8);
