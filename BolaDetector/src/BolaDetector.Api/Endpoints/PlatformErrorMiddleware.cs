using BolaDetector.Api.Authentication;
using BolaDetector.Infrastructure;

namespace BolaDetector.Api.Endpoints;

internal sealed class PlatformErrorMiddleware(RequestDelegate next, ILogger<PlatformErrorMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (Exception failure) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
        {
            logger.LogError("Platform request {TraceId} failed with {ErrorType}.", context.TraceIdentifier, failure.GetType().Name);
            context.Response.Clear();
            context.Response.Headers.CacheControl = "no-store";
            var response = failure switch
            {
                BadHttpRequestException { StatusCode: >= 400 and < 500 } rejected =>
                    AuthenticationHttp.Problem(rejected.StatusCode, "invalid_request", "The request was rejected."),
                _ when IdentityWriteFailure.IsPersistenceFailure(failure) =>
                    AuthenticationHttp.Problem(503, "platform_unavailable", "The platform is temporarily unavailable."),
                _ => AuthenticationHttp.Problem(500, "internal_error", "The request could not be completed.")
            };
            await response.ExecuteAsync(context);
        }
    }
}
