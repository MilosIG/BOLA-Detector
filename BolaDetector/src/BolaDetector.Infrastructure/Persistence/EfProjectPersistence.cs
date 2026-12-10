using System.Security.Cryptography;
using System.Text;
using BolaDetector.Application;
using BolaDetector.Domain;
using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using static BolaDetector.Infrastructure.Persistence.PreparedPersistenceInput;

namespace BolaDetector.Infrastructure.Persistence;

internal sealed class EfProjectPersistence(IDbContextFactory<BolaDbContext> contexts) : IProjectPersistence
{
    public async Task CreateAsync(string trustedOwnerId, Guid projectId, string name, DateTime createdAt, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(trustedOwnerId);
        if (name.Length > ProjectName.MaximumLength)
        {
            throw new ArgumentException("Project name exceeds 160 characters.", nameof(name));
        }

        var row = new ProjectEntity { ProjectId = Key(projectId), OwnerUserId = trustedOwnerId, Name = name, CreatedAt = Utc(createdAt) };
        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        if (!await context.Users.AnyAsync(user => user.Id == trustedOwnerId, cancellationToken))
        {
            throw new UnauthorizedAccessException("The caller is unavailable.");
        }

        context.Add(row);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException failure) when (failure.InnerException is MySqlException { Number: 1452 } missingOwner &&
            missingOwner.Message.Contains("CONSTRAINT `fk_projects_owner` FOREIGN KEY", StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("The caller is unavailable.", failure);
        }
    }

    public async Task AppendVersionsAsync(string trustedOwnerId, Guid projectId, PreparedProjectVersions versions, CancellationToken cancellationToken)
    {
        var key = Key(projectId);
        var createdAt = Utc(versions.CreatedAt);
        if (versions.Version == 0 || versions.ModelSchemaVersion == 0 || versions.ConfigurationSchemaVersion == 0 ||
            (versions.SpecificationFormat is null && !versions.Specification.IsDefaultOrEmpty) ||
            (versions.SpecificationFormat is not null && (versions.Specification.IsDefaultOrEmpty || versions.Specification.Length > 1048576)))
        {
            throw new ArgumentException("Invalid project version bundle.", nameof(versions));
        }

        var model = new AuthorizationModelVersionEntity
        {
            ProjectId = key,
            VersionNo = versions.Version,
            SchemaVersion = versions.ModelSchemaVersion,
            Model = ObjectJson(versions.ModelJson),
            ContentSha256 = SHA256.HashData(Encoding.UTF8.GetBytes(versions.ModelJson)),
            CreatedAt = createdAt
        };
        var configuration = new DetectionConfigurationVersionEntity
        {
            ProjectId = key,
            VersionNo = versions.Version,
            SchemaVersion = versions.ConfigurationSchemaVersion,
            AuthorizationModelVersion = model,
            AuthorizationVersionNo = versions.Version,
            Configuration = ObjectJson(versions.ConfigurationJson),
            ContentSha256 = SHA256.HashData(Encoding.UTF8.GetBytes(versions.ConfigurationJson)),
            CreatedAt = createdAt
        };
        if (versions.SpecificationFormat is { } format)
        {
            var bytes = versions.Specification.ToArray();
            configuration.OpenapiVersionNo = versions.Version;
            configuration.OpenapiSpecificationVersion = new OpenapiSpecificationVersionEntity
            {
                ProjectId = key,
                VersionNo = versions.Version,
                CreatedAt = createdAt,
                MediaType = Token(format, "json", "yaml"),
                Content = bytes,
                ContentSha256 = SHA256.HashData(bytes)
            };
        }

        await using var context = await contexts.CreateDbContextAsync(cancellationToken);
        await using var transaction = await ProjectRowLock.BeginAsync(context, cancellationToken);
        await ProjectRowLock.RequireActiveOwnerAsync(context, key, trustedOwnerId, cancellationToken);
        if (await AuthorizationModelRows.FindAsync(context, key, model.SchemaVersion, model.ContentSha256, cancellationToken) is { } storedModel)
        {
            if (!AuthorizationModelRows.Matches(storedModel.Model, model.Model))
            {
                throw new InvalidOperationException("The stored authorization model has conflicting content.");
            }

            configuration.AuthorizationModelVersion = null!;
            configuration.AuthorizationVersionNo = storedModel.VersionNo;
        }

        if (configuration.OpenapiSpecificationVersion is { } candidate &&
            await OpenApiVersionRows.FindByDigestAsync(context, key, candidate.ContentSha256, cancellationToken) is { } existing)
        {
            if (!OpenApiVersionRows.Matches(existing, candidate.MediaType, candidate.Content))
            {
                throw new InvalidOperationException("The stored OpenAPI version has conflicting format or content.");
            }

            configuration.OpenapiSpecificationVersion = null;
            configuration.OpenapiVersionNo = existing.VersionNo;
        }

        if (configuration.AuthorizationModelVersion is null && configuration.OpenapiSpecificationVersion is null)
        {
            var input = new ConfigurationInput(configuration.SchemaVersion, configuration.AuthorizationVersionNo,
                configuration.OpenapiVersionNo, versions.ConfigurationJson);
            var digest = ManageDetectionConfigurations.ComputeDigest(input);
            var managed = await context.Set<DetectionConfigurationVersionEntity>().AsNoTracking().SingleOrDefaultAsync(row =>
                row.ProjectId == key && row.SchemaVersion == input.SchemaVersion && row.ContentSha256 == digest, cancellationToken);
            if (managed is not null)
            {
                if (managed.VersionNo != versions.Version || !EfDetectionConfigurationStore.Matches(managed, input))
                    throw new InvalidOperationException("The existing configuration is incompatible with the bundle version or content.");

                return;
            }
        }

        context.Add(configuration);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }
}
