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
            LogFailure(context.TraceIdentifier, failure.GetType().Name);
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

    private void LogFailure(string traceId, string errorType)
    {
        try
        {
            logger.LogError("Platform request {TraceId} failed with {ErrorType}.", traceId, errorType);
        }
        catch (AggregateException)
        {
            // Microsoft.Extensions.Logging aggregates provider failures. Preserve the original HTTP result.
            System.Diagnostics.Trace.TraceError("Platform request {0} failed with {1}. Logging provider unavailable.", traceId, errorType);
        }
    }
}
