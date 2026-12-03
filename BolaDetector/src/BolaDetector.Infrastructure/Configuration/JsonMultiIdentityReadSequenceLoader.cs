using System.Text.Json;
using System.Text.Json.Serialization;
using BolaDetector.Application;

namespace BolaDetector.Infrastructure;

public sealed class JsonMultiIdentityReadSequenceLoader
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false, namingPolicy: null) }
    };

    public async Task<MultiIdentityReadSequence> LoadAsync(string path, CancellationToken cancellationToken)
    {
        await using var input = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<MultiIdentityReadSequence>(input, Options, cancellationToken)
            ?? throw new ArgumentException("A sequence definition is required.");
    }
}
