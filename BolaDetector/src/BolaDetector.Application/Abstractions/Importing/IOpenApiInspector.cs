namespace BolaDetector.Application;

public enum OpenApiDocumentFormat { Json, Yaml }

public interface IOpenApiInspector
{
    OpenApiInspectionResult Inspect(string document, OpenApiDocumentFormat format, CancellationToken cancellationToken = default);
    Task<OpenApiInspectionResult> InspectFileAsync(string path, CancellationToken cancellationToken = default);
}
