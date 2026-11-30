namespace BolaDetector.Application;

public interface IOpenApiMappingLoader
{
    Task<(OpenApiMappingConfiguration Mapping, ValidatedDetectionConfiguration Model)> LoadAsync(string path,
        CancellationToken cancellationToken);
}
