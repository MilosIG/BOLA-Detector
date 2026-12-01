using System.Text.Json;
using BolaDetector.Application;

namespace BolaDetector.Infrastructure;

internal sealed class LocalRecordedEvidenceArtifactStore : IRecordedEvidenceArtifactStore
{
    private const int MaximumBytes = 1024 * 1024;
    private const int BufferSize = 8192;

    public async Task<ArtifactSaveResult> SaveAsync(RecordedEvidenceArtifact artifact, string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string? temporary = null;
        try
        {
            var destination = LocalJsonPath(path);
            var parent = Path.GetDirectoryName(destination)!;
            CheckLocalEntries(parent);
            if (File.Exists(destination) || Directory.Exists(destination))
                return SaveFailure("RA_EXISTS", "The destination already exists.");

            using var contents = new BoundedBuffer();
            RecordedEvidenceArtifactJson.Write(contents, artifact);
            cancellationToken.ThrowIfCancellationRequested();
            var candidate = Path.Combine(parent, $".evidence-{Guid.NewGuid():N}.tmp");
            await using (var output = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, FileOptions.Asynchronous))
            {
                temporary = candidate;
                contents.Position = 0;
                await contents.CopyToAsync(output, BufferSize, cancellationToken);
                await output.FlushAsync(cancellationToken);
                output.Flush(flushToDisk: true);
            }

            CheckLocalEntries(parent);
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                File.Move(temporary, destination, overwrite: false);
            }
            catch (IOException) when (File.Exists(destination) || Directory.Exists(destination))
            {
                return SaveFailure("RA_EXISTS", "The destination already exists.");
            }

            temporary = null;
            return new([]);
        }
        catch (ArtifactLimitException)
        {
            return SaveFailure("RA_LIMIT", "An artifact file is limited to 1 MiB.");
        }
        catch (InvalidLocalPathException)
        {
            return SaveFailure("RA_PATH", "Use a local JSON path without symbolic links or reparse points.");
        }
        catch (Exception error) when (error is JsonException or NotSupportedException)
        {
            return SaveFailure("RA_STRUCTURE", "The artifact could not be serialized as version 1 JSON.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return SaveFailure("RA_FILE", "The artifact could not be written.");
        }
        finally
        {
            if (temporary is not null)
            {
                try { File.Delete(temporary); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    public async Task<RecordedEvidenceArtifactResult> LoadAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var source = LocalJsonPath(path);
            CheckLocalEntries(source);
            await using var stream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length > MaximumBytes)
                return LoadFailure("RA_LIMIT", "An artifact file is limited to 1 MiB.");
            var bytes = new byte[MaximumBytes + 1];
            var count = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken);
            if (count > MaximumBytes)
                return LoadFailure("RA_LIMIT", "An artifact file is limited to 1 MiB.");
            cancellationToken.ThrowIfCancellationRequested();
            return RecordedEvidenceArtifactJson.Read(bytes.AsMemory(0, count), cancellationToken);
        }
        catch (InvalidLocalPathException)
        {
            return LoadFailure("RA_PATH", "Use a local JSON path without symbolic links or reparse points.");
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return LoadFailure("RA_NOT_FOUND", "The artifact file was not found.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return LoadFailure("RA_FILE", "The artifact file could not be read.");
        }
    }

    private static string LocalJsonPath(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || path.StartsWith("//", StringComparison.Ordinal) ||
                path.StartsWith(@"\\", StringComparison.Ordinal) ||
                path.AsSpan(OperatingSystem.IsWindows() && path.Length >= 2 && path[1] == ':' ? 2 : 0).Contains(':') ||
                (OperatingSystem.IsWindows() && Path.IsPathRooted(path) && !Path.IsPathFullyQualified(path)))
                throw new InvalidLocalPathException();
            var full = Path.GetFullPath(path);
            if (!Path.GetExtension(full).Equals(".json", StringComparison.OrdinalIgnoreCase) ||
                full.StartsWith(@"\\", StringComparison.Ordinal) ||
                (OperatingSystem.IsWindows() && new DriveInfo(Path.GetPathRoot(full)!).DriveType == DriveType.Network))
                throw new InvalidLocalPathException();
            return full;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new InvalidLocalPathException();
        }
    }

    private static void CheckLocalEntries(string path)
    {
        // Visit parents before checking a child to avoid traversing a known link.
        var entries = new Stack<string>();
        for (var entry = path; entry is not null; entry = Path.GetDirectoryName(entry))
            entries.Push(entry);
        foreach (var entry in entries)
            if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidLocalPathException();
    }

    private static ArtifactSaveResult SaveFailure(string code, string message) => new([new(code, "path", message)]);
    private static RecordedEvidenceArtifactResult LoadFailure(string code, string message) => new(null, [new(code, "path", message)]);

    private sealed class InvalidLocalPathException : Exception;
    private sealed class ArtifactLimitException : IOException;

    private sealed class BoundedBuffer : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            CheckSize(count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            CheckSize(buffer.Length);
            base.Write(buffer);
        }

        private void CheckSize(int bytes)
        {
            if (Position + bytes > MaximumBytes)
                throw new ArtifactLimitException();
        }
    }
}
