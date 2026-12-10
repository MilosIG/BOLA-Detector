using System.Buffers;
using System.Text;

namespace BolaDetector.Domain;

public static class ProjectName
{
    public const int MaximumLength = 160;

    public static string? Normalize(string? input)
    {
        var name = input?.Trim();
        if (name is not { Length: > 0 and <= MaximumLength })
        {
            return null;
        }

        var remainder = name.AsSpan();
        while (!remainder.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remainder, out var rune, out var consumed) != OperationStatus.Done ||
                Rune.IsControl(rune))
            {
                return null;
            }

            remainder = remainder[consumed..];
        }

        return name;
    }
}
