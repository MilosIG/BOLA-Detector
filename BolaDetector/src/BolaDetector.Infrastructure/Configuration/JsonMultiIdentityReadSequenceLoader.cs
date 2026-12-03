using System.Collections.Immutable;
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

    public Task<MultiIdentityReadSequence> LoadAsync(string path, CancellationToken cancellationToken) =>
        LoadAsync<MultiIdentityReadSequence>(path, cancellationToken);

    public Task<FixtureReadCapture> LoadCaptureAsync(string path, CancellationToken cancellationToken) =>
        LoadCaptureAsync(path, discardUnrecognizedFields: false, cancellationToken);

    public async Task<FixtureReadCapture> LoadCaptureAsync(string path, bool discardUnrecognizedFields, CancellationToken cancellationToken)
    {
        await using var input = File.OpenRead(path);
        if (input.Length > 512 * 1024)
            throw new JsonException("Fixture capture exceeds the supported size.");
        var options = discardUnrecognizedFields
            ? new JsonSerializerOptions(Options) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip }
            : Options;
        return await JsonSerializer.DeserializeAsync<FixtureReadCapture>(input, options, cancellationToken)
            ?? throw new JsonException("A fixture capture is required.");
    }

    public async Task<LifecycleGenerationConfiguration> LoadGenerationAsync(string path, CancellationToken cancellationToken)
    {
        var input = await LoadAsync<GenerationInput>(path, cancellationToken);
        if (input.Resources.IsDefault || input.Relationships.IsDefault)
            throw new JsonException("Lifecycle resources and relationships must be arrays.");
        var resources = input.Resources.Select(item => item is null
            ? throw new JsonException("A lifecycle resource must be an object.")
            : new OwnedReadResource(item.Id, item.Type, item.Owner, item.Value)).ToImmutableArray();
        return new(resources, input.Relationships, input.AttachmentMutations);
    }

    private static async Task<T> LoadAsync<T>(string path, CancellationToken cancellationToken) where T : class
    {
        await using var input = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<T>(input, Options, cancellationToken)
            ?? throw new ArgumentException("A sequence or lifecycle generation definition is required.");
    }

    private sealed class GenerationInput
    {
        public required ImmutableArray<GenerationResource> Resources { get; init; }
        public required ImmutableArray<ResourceRelationship> Relationships { get; init; }
        public ImmutableArray<AttachmentMutationIntent> AttachmentMutations { get; init; }
    }

    private sealed class GenerationResource
    {
        public required string Id { get; init; }
        public required RelatedResourceType Type { get; init; }
        public required string Owner { get; init; }
        public required int Value { get; init; }
    }
}
