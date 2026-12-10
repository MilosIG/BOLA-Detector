using System.Collections.Immutable;
using System.Text;
using BolaDetector.Application;
using Microsoft.OpenApi.Readers;
using Microsoft.OpenApi.Validations;

namespace BolaDetector.Infrastructure;

public sealed partial class OpenApiImporter
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public OpenApiInspectionResult Inspect(string document, OpenApiDocumentFormat format, CancellationToken cancellationToken = default) =>
        InspectCore(document, format, checkUploadContent: false, cancellationToken);

    public OpenApiInspectionResult InspectUpload(string document, OpenApiDocumentFormat format, CancellationToken cancellationToken) =>
        InspectCore(document, format, checkUploadContent: true, cancellationToken);

    private static OpenApiInspectionResult InspectCore(string document, OpenApiDocumentFormat format, bool checkUploadContent,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(format))
            return Failure("OA_FORMAT", "The input format must be JSON or YAML.");
        if (string.IsNullOrWhiteSpace(document))
            return Failure("OA_EMPTY", "The specification is empty.");
        try
        {
            if (document.Length > OpenApiInputDocument.MaximumBytes || Utf8.GetByteCount(document) > OpenApiInputDocument.MaximumBytes)
                return Failure("OA_LIMIT", "The specification exceeds the 1 MiB limit.");
        }
        catch (EncoderFallbackException)
        {
            return Failure("OA_ENCODING", "The specification must use valid UTF-8 text.");
        }

        var diagnostics = new List<OpenApiInspectionDiagnostic>();
        var root = OpenApiInputDocument.Load(document, format, diagnostics, cancellationToken);
        if (root is null)
            return Result(null, diagnostics);
        if (checkUploadContent && OpenApiUploadAdmission.ContainsSensitiveContent(root, cancellationToken))
            return Failure("OA_SENSITIVE_CONTENT", "Remove credential values and private content before uploading.");
        OpenApiInputDocument.Validate(root, diagnostics, cancellationToken);
        if (diagnostics.Count != 0)
            return Result(null, diagnostics);

        try
        {
            var reader = new OpenApiStringReader(new OpenApiReaderSettings
            {
                ReferenceResolution = ReferenceResolutionSetting.DoNotResolveReferences,
                LoadExternalRefs = false,
                MaxDepth = OpenApiInputDocument.MaximumDepth,
                MaxNodeCount = OpenApiInputDocument.MaximumNodes,
                RuleSet = ValidationRuleSet.GetDefaultRuleSet()
            });
            var model = reader.Read(document, out var parsed);
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var error in parsed.Errors)
            {
                if (error is OpenApiValidatorError { RuleName: "RequiredMustBeTrueWhenInIsPath" })
                    OpenApiInputDocument.Add(diagnostics, "OA_PATH_PARAMETER", "/paths", "Path parameters must be required.");
                else
                    OpenApiInputDocument.Add(diagnostics, "OA_STRUCTURE", "/", "OpenAPI validation rejected the document structure.");
            }
            if (model is null && diagnostics.Count == 0)
                return Failure("OA_STRUCTURE", "OpenAPI validation rejected the document structure.");
            if (model is null || parsed.Errors.Count != 0)
                return Result(null, diagnostics);
            if (parsed.Warnings.Count != 0)
                OpenApiInputDocument.Add(diagnostics, "OA_READER_WARNING", "/", "The OpenAPI reader reported validation warnings.",
                    OpenApiDiagnosticSeverity.Warning);

            var specification = new OpenApiSpecificationProjection(model, root, diagnostics, cancellationToken).Project();
            return Result(specification, diagnostics);
        }
        catch (Exception error) when (error is Microsoft.OpenApi.Exceptions.OpenApiException or
            SharpYaml.YamlException or ArgumentException or InvalidOperationException or FormatException or OverflowException)
        {
            return Failure("OA_STRUCTURE", "The document contains invalid or unsupported OpenAPI structure.");
        }
    }

    public async Task<OpenApiInspectionResult> InspectFileAsync(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (string.IsNullOrWhiteSpace(path) || path.StartsWith("//", StringComparison.Ordinal) ||
                path.StartsWith(@"\\", StringComparison.Ordinal) || path.AsSpan(OperatingSystem.IsWindows() && path.Length >= 2 &&
                    path[1] == ':' ? 2 : 0).Contains(':'))
                return Failure("OA_PATH", "A local filesystem path is required.");

            var fullPath = Path.GetFullPath(path);
            if (fullPath.StartsWith(@"\\", StringComparison.Ordinal) ||
                (OperatingSystem.IsWindows() && new DriveInfo(Path.GetPathRoot(fullPath)!).DriveType == DriveType.Network))
                return Failure("OA_PATH", "Network and device paths are disabled.");

            var format = Path.GetExtension(fullPath).ToLowerInvariant() switch
            {
                ".json" => OpenApiDocumentFormat.Json,
                ".yaml" or ".yml" => OpenApiDocumentFormat.Yaml,
                _ => (OpenApiDocumentFormat?)null
            };
            if (format is null)
                return Failure("OA_FORMAT", "Use a .json, .yaml, or .yml specification file.");

            for (var entry = fullPath; entry is not null; entry = Path.GetDirectoryName(entry))
                if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                    return Failure("OA_PATH", "Symbolic links and filesystem reparse points are disabled.");

            await using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 8192,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length > OpenApiInputDocument.MaximumBytes)
                return Failure("OA_LIMIT", "The specification exceeds the 1 MiB limit.");

            var bytes = new byte[OpenApiInputDocument.MaximumBytes + 1];
            var length = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken);
            if (length > OpenApiInputDocument.MaximumBytes)
                return Failure("OA_LIMIT", "The specification exceeds the 1 MiB limit.");
            var offset = bytes.AsSpan(0, length).StartsWith(Utf8Bom) ? Utf8Bom.Length : 0;
            return Inspect(Utf8.GetString(bytes, offset, length - offset), format.Value, cancellationToken);
        }
        catch (DecoderFallbackException)
        {
            return Failure("OA_ENCODING", "The specification must use valid UTF-8 text.");
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return Failure("OA_NOT_FOUND", "The specification file was not found.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Failure("OA_UNREADABLE", "The specification file could not be read.");
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException)
        {
            return Failure("OA_PATH", "The specification path is invalid.");
        }
    }

    private static ReadOnlySpan<byte> Utf8Bom => [0xef, 0xbb, 0xbf];

    private static OpenApiInspectionResult Failure(string code, string message) =>
        new(null, [new(code, OpenApiDiagnosticSeverity.Error, "/", message)]);

    private static OpenApiInspectionResult Result(OpenApiSpecification? specification, List<OpenApiInspectionDiagnostic> diagnostics) =>
        new(diagnostics.Any(item => item.Severity == OpenApiDiagnosticSeverity.Error) ? null : specification,
            diagnostics.OrderBy(item => item.Severity).ThenBy(item => item.Code, StringComparer.Ordinal)
                .ThenBy(item => item.Location, StringComparer.Ordinal).ToImmutableArray());
}
