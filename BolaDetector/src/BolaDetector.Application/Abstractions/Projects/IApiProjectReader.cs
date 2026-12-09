using BolaDetector.Domain;
namespace BolaDetector.Application;

public interface IApiProjectReader
{
    Task<IReadOnlyList<ApiProject>> ReadAsync(string trustedOwnerId, CancellationToken cancellationToken);
}
