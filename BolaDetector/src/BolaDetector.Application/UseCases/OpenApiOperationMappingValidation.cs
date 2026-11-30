using BolaDetector.Domain;

namespace BolaDetector.Application;

internal sealed class OpenApiOperationMappingValidation(IAuthorizationOracle oracle, ValidatedDetectionConfiguration model,
    Dictionary<string, OpenApiResourceMapping> resources, Dictionary<string, OpenApiRelationshipMapping> relationships,
    List<OpenApiInspectionDiagnostic> diagnostics)
{
    internal ConfirmedOpenApiOperation Validate(OpenApiOperationMapping mapping, OpenApiDiscoveredOperation source, string path)
    {
        var excluded = mapping.ExclusionReason is not null;
        if (!Enum.IsDefined(mapping.Meaning) || mapping.Meaning == OpenApiOperationMeaning.Unspecified)
            Error("OM_MEANING", path + ".meaning", "An explicit operation meaning is required.");
        if (excluded && string.IsNullOrWhiteSpace(mapping.ExclusionReason))
            Error("OM_EXCLUSION", path + ".exclusionReason", "Record a nonblank reason for exclusion.");

        var target = mapping.TargetResourceKey;
        var authorization = mapping.AuthorizationResourceKey;
        if (target is not null && (!resources.ContainsKey(target) || target != source.TargetResourceKey))
            Error("OM_TARGET", path + ".targetResourceKey", "The target must be the discovered, explicitly mapped target resource.");
        if (!excluded && target is null)
            Error("OM_TARGET", path + ".targetResourceKey", "A target resource is required for an included operation.");
        if (!excluded && authorization is null)
            Error("OM_AUTH_CONTEXT", path + ".authorizationResourceKey", "An authorization resource is required for an included operation.");

        if (mapping.Identifiers.IsDefault)
            Error("OM_IDENTIFIER", path + ".identifiers", "An explicit identifier bindings array is required.");
        var bindings = mapping.Identifiers.IsDefault ? [] : mapping.Identifiers;
        var names = new HashSet<(string Location, string Name)>();
        for (var index = 0; index < bindings.Length; index++)
        {
            var binding = bindings[index];
            if (binding is null || binding.Location != "path" || !names.Add((binding.Location, binding.ParameterName)) ||
                string.IsNullOrWhiteSpace(binding.ResourceKey) || !resources.ContainsKey(binding.ResourceKey) ||
                !source.IdentifierCandidates.Any(candidate => candidate.Parameter.Name == binding.ParameterName &&
                    candidate.Parameter.Location == binding.Location && candidate.Parameter.Required &&
                    candidate.ResourceKey == binding.ResourceKey && candidate.Role == binding.Role) ||
                binding.Role is not (OpenApiIdentifierRole.Target or OpenApiIdentifierRole.Parent) ||
                (binding.Role == OpenApiIdentifierRole.Target ? target != binding.ResourceKey : !IsAncestor(target, binding.ResourceKey)))
                Error("OM_IDENTIFIER", $"{path}.identifiers[{index}]", "The binding must uniquely identify a declared path candidate with a consistent resource and role.");
        }

        if (authorization is not null && (!resources.ContainsKey(authorization) ||
            (authorization != target && (!IsAncestor(target, authorization) ||
                !bindings.Any(item => item is { Role: OpenApiIdentifierRole.Parent } && item.ResourceKey == authorization)))))
            Error("OM_AUTH_CONTEXT", path + ".authorizationResourceKey", "Use the mapped target or a confirmed ancestor with a parent identifier.");

        if (!excluded)
            CheckRead(mapping, source, path);

        var rule = ResolveRule(mapping, excluded, path);
        return new(source, mapping, rule);
    }

    private void CheckRead(OpenApiOperationMapping mapping, OpenApiDiscoveredOperation source, string path)
    {
        if (mapping.Meaning != OpenApiOperationMeaning.Read || source.Metadata.Method != "GET" ||
            source.Classification != OpenApiOperationCandidate.Read)
            Error("OM_UNSUPPORTED", path + ".meaning", "Only an explicitly confirmed individual GET Read is supported; exclude other operations.");
        if (source.Metadata.RequestBody?.Required == true ||
            source.Metadata.Parameters.Any(item => item.Required && item.Location != "path"))
            Error("OM_UNSUPPORTED_INPUT", path, "The Read model cannot supply a required body or non-path parameter.");
        if (mapping.AuthorizationResourceKey != mapping.TargetResourceKey)
            Error("OM_AUTH_CONTEXT", path + ".authorizationResourceKey", "The current Read model supports target-scoped authorization only.");
        if (mapping.Identifiers.IsDefaultOrEmpty || mapping.Identifiers.Length != 1 ||
            mapping.Identifiers[0]?.Role != OpenApiIdentifierRole.Target ||
            source.Metadata.Parameters.Count(item => item.Location == "path") != 1)
            Error("OM_IDENTIFIER", path + ".identifiers", "An included Read requires exactly one target path identifier.");
    }

    private AccessRule? ResolveRule(OpenApiOperationMapping mapping, bool excluded, string path)
    {
        if (mapping.Rule is not { } reference)
        {
            if (!excluded)
                Error("OM_RULE_REQUIRED", path + ".rule", "An included operation requires an explicit rule reference.");
            return null;
        }

        if (mapping.AuthorizationResourceKey is not { } key || !resources.TryGetValue(key, out var scope) ||
            scope.ResourceType != reference.ResourceType ||
            !string.Equals(reference.Action, mapping.Meaning.ToString().ToLowerInvariant(), StringComparison.Ordinal))
        {
            Error("OM_RULE_SCOPE", path + ".rule", "The rule must match the operation meaning and authorization resource type.");
            return null;
        }

        var matches = model.Rules.Where(rule => rule.ResourceType == reference.ResourceType && rule.Action == reference.Action).Take(2).ToArray();
        if (matches.Length != 1)
        {
            Error(matches.Length == 0 ? "OM_UNKNOWN_RULE" : "OM_AMBIGUOUS_RULE", path + ".rule",
                "The rule reference must resolve to exactly one rule in the validated model.");
            return null;
        }
        var chosen = matches[0];
        if (!excluded && model.Resources.Where(resource => resource.ResourceType == scope.ResourceType).Any(resource =>
            !oracle.IsAllowed(model.Identities.Single(item => item.Identity.Id == resource.OwnerId).Identity, resource, chosen)))
            Error("OM_OWNER_BASELINE", path + ".rule", "The resolved rule must allow the configured owner baseline.");

        return chosen;
    }

    private bool IsAncestor(string? target, string resource)
    {
        while (target is not null && relationships.TryGetValue(target, out var relationship))
        {
            if (relationship.ParentResourceKey == resource)
                return true;
            target = relationship.ParentResourceKey;
        }
        return false;
    }

    private void Error(string code, string path, string message) => MapOpenApiAuthorization.Error(diagnostics, code, path, message);
}
