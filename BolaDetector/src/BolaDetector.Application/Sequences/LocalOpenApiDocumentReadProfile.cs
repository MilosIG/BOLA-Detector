using BolaDetector.Domain;

namespace BolaDetector.Application;

internal static class LocalOpenApiDocumentReadProfile
{
    private const string Document = "/documents";
    private const string RuntimeRoute = "/documents/{id}";

    public static LifecycleReadOperation? Select(OpenApiWorkflowResult report, OpenApiDiscoveryResult? discovery,
        ValidatedDetectionConfiguration? model, string operationKey)
    {
        var policy = report.Plan?.Cases.SingleOrDefault(item => item.OperationKey == operationKey &&
            item.Context == AuthorizationContext.Owner && item.ExpectedAllowed &&
            item.Objective == ReadVerificationObjective.VerifyLegitimateRead);
        var operation = discovery?.Operations.SingleOrDefault(item => item.Key == operationKey);
        var mapping = report.Mapping?.Operations.SingleOrDefault(item => item.OperationKey == operationKey);
        var contract = report.Consistency?.ParameterContracts.SingleOrDefault(item => item.OperationKey == operationKey);
        if (!report.Succeeded || policy?.ResourceType != "document" || model is null ||
            operation?.Metadata is not { Method: "GET", OperationId: { Length: > 0 } operationId } metadata ||
            mapping is not { TargetResourceKey: Document, AuthorizationResourceKey: Document } ||
            contract is not { Consistent: true, RequiresBody: false } ||
            !metadata.Responses.Any(response => response.Status == "200" &&
                response.Content.Any(media => media is { ContentType: "application/json", Schema.Type: "object" })))
            return null;

        var required = contract.Parameters.Where(parameter => parameter.Required).ToArray();
        if (required is not [
            {
                Support: OpenApiParameterSupport.ConfirmedIdentifier, Schema.Type: "string",
                Identifier: { Role: OpenApiIdentifierRole.Target, Location: "path", ResourceKey: Document } identifier
            }])
            return null;

        var servers = !metadata.Servers.IsEmpty ? metadata.Servers :
            !operation.PathServers.IsEmpty ? operation.PathServers : discovery!.Specification!.Servers;
        if (servers.Any(server => server is not ("/" or DetectionInputPolicy.LocalOrigin or DetectionInputPolicy.LocalOrigin + "/")) ||
            report.Diagnostics.Any(item => item.Code == "OA_URL_REDACTED") ||
            metadata.Security is not [{ Schemes: [{ Scheme: var scheme, Scopes.IsEmpty: true }] }] ||
            !discovery!.Specification!.SecuritySchemes.Any(item =>
                item.Name == scheme && item is { Type: "ApiKey", ParameterLocation: "header", ParameterName: "X-Test-User" }) ||
            operation.Path != "/documents/{" + identifier.ParameterName + "}")
            return null;

        var runtime = new ApiOperation(operationId, "GET", RuntimeRoute);
        return model.Operations.Contains(new ConfiguredOperation(runtime, policy.ResourceType, policy.Action))
            ? new(runtime, operation.Path, policy, identifier) : null;
    }
}
