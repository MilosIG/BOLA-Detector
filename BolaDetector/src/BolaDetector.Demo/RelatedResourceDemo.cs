using System.Text.Json;
using System.Text.Json.Serialization;
using BolaDetector.Application;
using BolaDetector.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace BolaDetector.Demo;

internal static class RelatedResourceDemo
{
    public static async Task<int> RunAsync(string[] args, bool useHttp, CancellationToken cancellationToken)
    {
        if (args.Length != 0)
            throw new ArgumentException("The related-resource demo accepts no configuration or target.");

        var registrations = new ServiceCollection();
        if (useHttp)
            registrations.AddLocalHttpRelatedResourceSequences();
        else
            registrations.AddRelatedResourceSequences();
        using var services = registrations.BuildServiceProvider();
        var executor = services.GetRequiredService<IRelatedResourceSequenceExecutor>();
        var result = await executor.ExecuteAsync(CreateSequence(), cancellationToken);
        var options = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
        Console.WriteLine(JsonSerializer.Serialize(result, options));
        return result.Cancelled ? 130 : result.Succeeded ? 0 : 1;
    }

    internal static RelatedResourceSequence CreateSequence()
    {
        const string document = "document";
        const string attachment = "attachment";
        return new RelatedResourceSequence(
            [new(document, RelatedResourceType.Document), new(attachment, RelatedResourceType.Attachment)],
            [new(attachment, document, ResourceRelationshipKind.ParentChild)],
            [
                new(document, RelatedResourceOperation.Create, 1),
                new(document, RelatedResourceOperation.Observe),
                new(attachment, RelatedResourceOperation.Create, 10),
                new(attachment, RelatedResourceOperation.Observe),
                new(attachment, RelatedResourceOperation.Update, 20),
                new(attachment, RelatedResourceOperation.Observe),
                new(attachment, RelatedResourceOperation.Delete),
                new(attachment, RelatedResourceOperation.VerifyAbsent),
                new(document, RelatedResourceOperation.Delete),
                new(document, RelatedResourceOperation.VerifyAbsent)
            ]);
    }
}
