using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace BolaDetector.Application;

public sealed class ManageAuthorizationModels(IAuthorizationModelParser parser, IAuthorizationModelStore store)
{
    public const ushort SupportedSchema = 1;
    public const int MaximumBytes = 1024 * 1024;

    public IReadOnlyList<ConfigurationValidationError> Validate(ushort schemaVersion, string json, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (schemaVersion != SupportedSchema)
        {
            return [new("AM_SCHEMA_VERSION", "schemaVersion", "Only authorization model schema version 1 is supported.")];
        }

        if (json.Length > MaximumBytes || Encoding.UTF8.GetByteCount(json) > MaximumBytes)
        {
            return [new("AM_LIMIT", "model", "The model exceeds the content limit.")];
        }

        try
        {
            // The existing snapshot validates and freezes the exact decoded model before persistence.
            _ = parser.Parse(json, token);
            return [];
        }
        catch (ConfigurationValidationException failure)
        {
            return failure.Errors.Take(8).ToArray();
        }
    }

    public Task<ModelWriteResult> CreateAsync(string ownerId, Guid projectId, ushort schemaVersion, string json, CancellationToken token)
    {
        ProjectScope.Validate(ownerId, projectId, token);
        var errors = Validate(schemaVersion, json, token);
        if (errors.Count != 0)
        {
            return Task.FromResult(new ModelWriteResult(ModelWriteStatus.Invalid, Errors: errors));
        }

        token.ThrowIfCancellationRequested();
        var digest = ImmutableArray.Create(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        return store.AppendAsync(ownerId, projectId, new(schemaVersion, json, digest), token);
    }

    public async Task<ModelVersionPage> ListAsync(string ownerId, Guid projectId, uint? beforeVersion, int limit, CancellationToken token)
    {
        ProjectScope.ValidateVersionPage(ownerId, projectId, beforeVersion, limit, token);

        var rows = await store.ReadVersionsAsync(ownerId, projectId, beforeVersion, limit + 1, token);
        var items = rows.Take(limit).ToArray();
        return new(items, rows.Count > limit ? items[^1].Version : null);
    }
}
