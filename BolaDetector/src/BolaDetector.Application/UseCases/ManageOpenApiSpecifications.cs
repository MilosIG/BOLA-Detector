using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace BolaDetector.Application;

public sealed class ManageOpenApiSpecifications(IOpenApiUploadInspector inspector, IOpenApiSpecificationStore store)
{
    public const int MaximumBytes = 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public Task<SpecificationUploadResult> UploadAsync(string trustedOwnerId, Guid projectId, OpenApiDocumentFormat format,
        ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
    {
        ProjectScope.Validate(trustedOwnerId, projectId, cancellationToken);
        if (bytes.IsEmpty || bytes.Length > MaximumBytes)
        {
            return Task.FromResult(Invalid(bytes.IsEmpty ? "OA_EMPTY" : "OA_LIMIT",
                "The specification must contain between 1 byte and 1 MiB."));
        }

        var content = ImmutableArray.Create(bytes.Span);
        string document;
        try
        {
            var span = content.AsSpan();
            if (span.StartsWith("\uFEFF"u8))
            {
                span = span[3..];
            }

            document = Utf8.GetString(span);
        }
        catch (DecoderFallbackException)
        {
            return Task.FromResult(Invalid("OA_ENCODING", "The specification must use valid UTF-8 text."));
        }

        var inspection = inspector.InspectUpload(document, format, cancellationToken);
        if (!inspection.Succeeded)
        {
            return Task.FromResult(new SpecificationUploadResult(SpecificationUploadStatus.Invalid,
                Diagnostics: inspection.Diagnostics.Where(diagnostic => diagnostic.Severity == OpenApiDiagnosticSeverity.Error).Take(8).ToArray()));
        }

        cancellationToken.ThrowIfCancellationRequested();
        var digest = ImmutableArray.Create(SHA256.HashData(content.AsSpan()));
        return store.AppendAsync(trustedOwnerId, projectId, new(format, content, digest), cancellationToken);
    }

    public async Task<SpecificationPage> ListAsync(string trustedOwnerId, Guid projectId, uint? beforeVersion, int limit,
        CancellationToken cancellationToken)
    {
        ProjectScope.ValidateVersionPage(trustedOwnerId, projectId, beforeVersion, limit, cancellationToken);

        var rows = await store.ReadVersionsAsync(trustedOwnerId, projectId, beforeVersion, limit + 1, cancellationToken);
        var items = rows.Take(limit).ToArray();
        return new(items, rows.Count > limit ? items[^1].Version : null);
    }

    private static SpecificationUploadResult Invalid(string code, string message) =>
        new(SpecificationUploadStatus.Invalid, Diagnostics: [new(code, OpenApiDiagnosticSeverity.Error, "/", message)]);
}
