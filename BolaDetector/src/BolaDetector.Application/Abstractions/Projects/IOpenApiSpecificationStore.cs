using System.Collections.Immutable;

namespace BolaDetector.Application;

public interface IOpenApiUploadInspector
{
    OpenApiInspectionResult InspectUpload(string document, OpenApiDocumentFormat format, CancellationToken cancellationToken);
}

public interface IOpenApiSpecificationStore
{
    Task<SpecificationUploadResult> AppendAsync(string trustedOwnerId, Guid projectId, PreparedOpenApiSpecification specification,
        CancellationToken cancellationToken);
    Task<IReadOnlyList<SpecificationVersion>> ReadVersionsAsync(string trustedOwnerId, Guid projectId, uint? beforeVersion,
        int take, CancellationToken cancellationToken);
    Task<SpecificationVersion?> ReadVersionAsync(string trustedOwnerId, Guid projectId, uint version, CancellationToken cancellationToken);
    Task<SpecificationContent?> ReadContentAsync(string trustedOwnerId, Guid projectId, uint version, CancellationToken cancellationToken);
}

public sealed record PreparedOpenApiSpecification(OpenApiDocumentFormat Format, ImmutableArray<byte> Content, ImmutableArray<byte> Digest);
public sealed record SpecificationVersion(Guid ProjectId, uint Version, DateTime CreatedAt, string ContentSha256, string Format, int ContentLength);
public sealed record SpecificationContent(byte[] Bytes, string Format);
public sealed record SpecificationPage(IReadOnlyList<SpecificationVersion> Items, uint? NextBeforeVersion);

public enum SpecificationUploadStatus { Missing, Archived, Invalid, Existing, Created, Conflict, Exhausted }

public sealed record SpecificationUploadResult(SpecificationUploadStatus Status, SpecificationVersion? Version = null,
    IReadOnlyList<OpenApiInspectionDiagnostic>? Diagnostics = null);
