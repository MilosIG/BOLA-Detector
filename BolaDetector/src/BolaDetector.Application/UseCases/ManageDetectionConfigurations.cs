using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace BolaDetector.Application;

public sealed class ManageDetectionConfigurations(IDetectionConfigurationStore store, IAuthorizationModelStore models,
    IOpenApiSpecificationStore specifications, IAuthorizationModelParser modelParser, IManagedConfigurationParser parser,
    IOpenApiUploadInspector inspector, DiscoverOpenApi discover, MapOpenApiAuthorization mapper,
    AnalyzeOpenApiCoverage analyzer, PlanOpenApiVerification planner, ValidateOpenApiStageConsistency consistency)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private const int MaximumStoredJsonBytes = 2 * ManageOpenApiSpecifications.MaximumBytes;

    public async Task<ConfigurationWriteResult> SubmitAsync(string owner, Guid project, ConfigurationInput input, bool persist,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (input.SchemaVersion != 1)
            return Invalid("DC_SCHEMA_VERSION", "schemaVersion");
        if (input.AuthorizationModelVersion == 0 || input.OpenApiSpecificationVersion == 0)
            return Invalid("DC_REFERENCE", "configuration");
        if (Encoding.UTF8.GetByteCount(input.Json) > MaximumStoredJsonBytes)
            return Invalid("DC_LIMIT", "configuration");

        ValidatedDetectionConfiguration model;
        try
        {
            var stored = await models.ReadAsync(owner, project, input.AuthorizationModelVersion, token);
            if (stored is null)
                return new(ConfigurationWriteStatus.DependencyMissing);
            if (stored.Version.SchemaVersion != 1 || Encoding.UTF8.GetByteCount(stored.Json) > MaximumStoredJsonBytes)
                return Invalid("DC_MODEL_SCHEMA", "authorizationModelVersion");
            model = modelParser.Parse(stored.Json, token);

            if (input.OpenApiSpecificationVersion is { } specificationVersion)
            {
                var mapping = parser.ParseMapping(input.Json, token);
                var specification = await specifications.ReadContentAsync(owner, project, specificationVersion, token);
                if (specification is null)
                    return new(ConfigurationWriteStatus.DependencyMissing);
                if (!ValidateMapping(specification, mapping, model, token))
                    return Invalid("DC_MAPPING_INCOMPATIBLE", "configuration");
            }
            else
            {
                modelParser.Parse(input.Json, token);
                if (!parser.MatchesModel(input.Json, stored.Json))
                    return Invalid("DC_MODEL_MISMATCH", "configuration");
            }
        }
        catch (ConfigurationValidationException error)
        {
            return new(ConfigurationWriteStatus.Invalid, Errors: error.Errors.Take(8)
                .Select(item => new ConfigurationValidationError(item.Code, "configuration", "The configuration was rejected.")).ToArray());
        }
        catch (DecoderFallbackException)
        {
            return Invalid("DC_SPEC_ENCODING", "openApiSpecificationVersion");
        }

        token.ThrowIfCancellationRequested();
        return persist
            ? await store.AppendAsync(owner, project, new(input, model, ImmutableArray.Create(ComputeDigest(input))), token)
            : new(ConfigurationWriteStatus.Valid);
    }

    public async Task<ConfigurationVersionPage> ListAsync(string owner, Guid project, uint? before, int limit, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(limit, ProjectPageQuery.MaximumLimit);
        var rows = await store.ReadVersionsAsync(owner, project, before, limit + 1, token);
        var items = rows.Take(limit).ToArray();
        return new(items, rows.Count > limit ? items[^1].Version : null);
    }

    public static byte[] ComputeDigest(ConfigurationInput input)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        digest.AppendData("BolaDetector/detection-configuration/1\0"u8);
        Span<byte> keys = stackalloc byte[10];
        BinaryPrimitives.WriteUInt16BigEndian(keys, input.SchemaVersion);
        BinaryPrimitives.WriteUInt32BigEndian(keys[2..], input.AuthorizationModelVersion);
        BinaryPrimitives.WriteUInt32BigEndian(keys[6..], input.OpenApiSpecificationVersion ?? 0);
        digest.AppendData(keys);
        digest.AppendData(Encoding.UTF8.GetBytes(input.Json));
        return digest.GetHashAndReset();
    }

    private bool ValidateMapping(SpecificationContent specification, OpenApiMappingConfiguration mapping,
        ValidatedDetectionConfiguration model, CancellationToken token)
    {
        if (specification.Bytes.Length is 0 or > ManageOpenApiSpecifications.MaximumBytes ||
            specification.Format is not ("json" or "yaml"))
            return false;
        var bytes = specification.Bytes.AsSpan();
        if (bytes.StartsWith("\uFEFF"u8))
            bytes = bytes[3..];
        var format = specification.Format == "json" ? OpenApiDocumentFormat.Json : OpenApiDocumentFormat.Yaml;
        var inspection = inspector.InspectUpload(Utf8.GetString(bytes), format, token);
        if (!inspection.Succeeded)
            return false;
        var discovery = discover.Execute(inspection, token);
        var mapped = mapper.Execute(discovery, mapping, model, token);
        if (!mapped.Succeeded)
            return false;
        var resourcesByType = model.Resources.GroupBy(resource => resource.ResourceType, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        var pairs = mapped.Operations.Where(operation => !operation.Excluded)
            .Sum(operation => (long)resourcesByType.GetValueOrDefault(operation.Rule!.ResourceType) * model.Identities.Count);
        if (pairs > 1_000_000)
            return false;
        var coverage = analyzer.EvaluateValidatedMapping(mapped, model, token);
        var plan = planner.Execute(coverage, token);
        return plan.Succeeded && consistency.Execute(inspection.Specification!, discovery, mapped, coverage, plan, token).Succeeded;
    }

    private static ConfigurationWriteResult Invalid(string code, string path) =>
        new(ConfigurationWriteStatus.Invalid, Errors: [new(code, path, "The configuration was rejected.")]);
}
