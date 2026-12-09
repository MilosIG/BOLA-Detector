using BolaDetector.Api.Authentication;
using Microsoft.AspNetCore.Identity;

namespace BolaDetector.Api.Registration;

internal static class RegistrationServices
{
    internal static void AddPlatformRegistration(this IServiceCollection services)
    {
        services.Configure<IdentityOptions>(options =>
        {
            // The registration boundary counts Unicode code points and enforces the upper limit.
            options.Password.RequiredLength = 15;
            options.Password.RequiredUniqueChars = 1;
            options.Password.RequireDigit = false;
            options.Password.RequireLowercase = false;
            options.Password.RequireUppercase = false;
            options.Password.RequireNonAlphanumeric = false;
        });
        services.AddSingleton<RegistrationLimits>();
    }
}

internal sealed class RegistrationLimits() : AuthenticationLimits(20, 5);
