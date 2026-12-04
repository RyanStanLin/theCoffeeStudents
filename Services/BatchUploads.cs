using System.Text.Json;
using PhotoViewer.Middleware;

namespace PhotoViewer.Services;

/// <summary>A file's field name and byte length in the upload payload.</summary>
internal sealed record BatchUploadPart(string Name, long Length);

/// <summary>The import format and the files concatenated into the upload payload.</summary>
internal sealed record CreateBatchUploadRequest(string? Format, IReadOnlyList<BatchUploadPart?>? Parts);

/// <summary>The staging ID and maximum number of bytes in each chunk.</summary>
internal sealed record BatchUploadResponse(Guid Id, int ChunkBytes);

internal interface IBatchUploads
{
    Task<BatchUploadResponse> CreateAsync(CreateBatchUploadRequest request, CancellationToken ct);
    Task WriteChunkAsync(Guid id, int index, HttpRequest request, CancellationToken ct);
    Task<BatchResponse> CompleteAsync(Guid id, CancellationToken ct);
    Task CancelAsync(Guid id, CancellationToken ct);
}

internal sealed class BatchUploads(ViewerSettings settings, IBatchImporter importer, IPeopleService people) : IBatchUploads
{
    public const int ChunkBytes = 8 * 1024 * 1024;
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(6);
    private readonly string root = Path.Combine(settings.DataDirectory, "batch-uploads");

    public async Task<BatchUploadResponse> CreateAsync(CreateBatchUploadRequest request, CancellationToken ct)
    {
        var descriptor = Validate(request);
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(root);
        else
            Directory.CreateDirectory(root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            if (Directory.GetLastWriteTimeUtc(directory) < DateTime.UtcNow - Lifetime)
                Remove(directory);
        }

        if (Directory.EnumerateDirectories(root).Take(4).Count() == 4)
            throw ApiError.Conflict("There are four uploads in progress. Cancel an unfinished upload and try again.");

        var id = Guid.NewGuid();
        var directoryPath = GetDirectory(id);
        Directory.CreateDirectory(directoryPath);
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(directoryPath, "files.json"),
                JsonSerializer.SerializeToUtf8Bytes(descriptor, BatchFormat.JsonOptions), ct);
            using var payload = File.Create(Path.Combine(directoryPath, "payload"));
            return new BatchUploadResponse(id, ChunkBytes);
        }
        catch
        {
            Remove(directoryPath);
            throw;
        }
    }

    public async Task WriteChunkAsync(Guid id, int index, HttpRequest request, CancellationToken ct)
    {
        var directory = GetDirectory(id);
        var descriptor = await ReadDescriptorAsync(directory, ct);
        var offset = (long)index * ChunkBytes;
        if (offset < 0 || offset >= descriptor.Length)
            throw ApiError.BadRequest("The chunk number is outside this upload.");

        var length = Math.Min(ChunkBytes, descriptor.Length - offset);
        if (request.ContentLength is { } declared && declared != length)
            throw ApiError.BadRequest("The chunk has an unexpected length.");

        await using var payload = OpenPayload(directory);
        if (payload.Length >= offset + length)
            return;
        if (payload.Length < offset)
            throw ApiError.Conflict("Upload each chunk in order.");

        // Discard a partial write if an interrupted process did not reach the end of this chunk.
        payload.SetLength(offset);
        payload.Position = offset;
        try
        {
            await request.Body.CopyToAsync(payload, ct);
            if (payload.Length != offset + length)
                throw ApiError.BadRequest("The chunk has an unexpected length.");
            await payload.FlushAsync(ct);
            Directory.SetLastWriteTimeUtc(directory, DateTime.UtcNow);
        }
        catch
        {
            payload.SetLength(offset);
            throw;
        }
    }

    public async Task<BatchResponse> CompleteAsync(Guid id, CancellationToken ct)
    {
        if (await people.GetBatchResultAsync(id, ct) is { } previous)
            return previous;

        var directory = GetDirectory(id);
        BatchResponse result;
        try
        {
            var descriptor = await ReadDescriptorAsync(directory, ct);
            await using var payload = OpenPayload(directory);
            if (payload.Length != descriptor.Length)
                throw ApiError.Conflict("Finish uploading all chunks before starting the import.");

            var files = new FormFileCollection();
            long offset = 0;
            foreach (var part in descriptor.Parts)
            {
                files.Add(new FormFile(payload, offset, part.Length, part.Name, part.Name));
                offset += part.Length;
            }

            result = descriptor.Format == "zip"
                ? await importer.ImportZipAsync(files[0], ct, id)
                : await importer.ImportFolderAsync(files, ct, id);
        }
        catch (ApiError error) when (error.Status == StatusCodes.Status404NotFound)
        {
            // A concurrent completion may have committed the batch and removed its payload.
            if (await people.GetBatchResultAsync(id, ct) is { } completed)
                return completed;
            throw;
        }

        Remove(directory);
        return result;
    }

    public async Task CancelAsync(Guid id, CancellationToken ct)
    {
        var directory = GetDirectory(id);
        try
        {
            await using var payload = OpenPayload(directory);
            await File.WriteAllTextAsync(Path.Combine(directory, "canceled"), "", ct);
        }
        catch (ApiError error) when (error.Status == StatusCodes.Status404NotFound)
        {
            return;
        }
        Remove(directory);
    }

    private string GetDirectory(Guid id) => Path.Combine(root, id.ToString("N"));

    private static async Task<UploadDescriptor> ReadDescriptorAsync(string directory, CancellationToken ct)
    {
        try
        {
            if (Directory.GetLastWriteTimeUtc(directory) < DateTime.UtcNow - Lifetime)
                throw MissingUpload();
            await using var file = File.OpenRead(Path.Combine(directory, "files.json"));
            return await JsonSerializer.DeserializeAsync<UploadDescriptor>(file, BatchFormat.JsonOptions, ct)
                ?? throw MissingUpload();
        }
        catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            throw MissingUpload();
        }
    }

    private static FileStream OpenPayload(string directory)
    {
        try
        {
            var payload = new FileStream(Path.Combine(directory, "payload"), FileMode.Open, FileAccess.ReadWrite,
                FileShare.None, bufferSize: 64 * 1024, FileOptions.Asynchronous);
            if (!File.Exists(Path.Combine(directory, "canceled")))
                return payload;
            payload.Dispose();
            throw MissingUpload();
        }
        catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            throw MissingUpload();
        }
        catch (IOException)
        {
            throw new ApiError(StatusCodes.Status503ServiceUnavailable, "The upload is busy. Retry shortly.");
        }
    }

    private static ApiError MissingUpload()
        => new(StatusCodes.Status404NotFound, "The upload has expired or could not be found. Select the files again.");

    private static void Remove(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
            // Expired uploads can be pruned on the next upload.
        }
    }

    private static UploadDescriptor Validate(CreateBatchUploadRequest request)
    {
        if (request.Format is not ("zip" or "folder") || request.Parts is not { Count: > 0 } parts)
            throw ApiError.BadRequest("Declare the ZIP or folder files before uploading.");
        if (parts.Count > ViewerSettings.MaxBatchPeople + 10)
            throw ApiError.TooLarge("The folder contains too many files.");

        var files = new List<BatchUploadPart>(parts.Count);
        var names = new HashSet<string>(StringComparer.Ordinal);
        long total = 0;
        foreach (var part in parts)
        {
            if (part?.Name is not { Length: > 0 and <= 512 } || part.Length < 0 || !names.Add(part.Name))
                throw ApiError.BadRequest("The upload contains an invalid or duplicate file.");
            var limit = request.Format == "zip" ? ViewerSettings.MaxBatchBytes
                : part.Name == BatchFormat.ManifestName ? ViewerSettings.MaxManifestBytes : ViewerSettings.MaxPhotoBytes;
            if (part.Length > limit)
                throw ApiError.TooLarge($"The file {part.Name} exceeds its import size limit.");
            files.Add(part);
            total += part.Length;
        }

        if (total == 0)
            throw ApiError.BadRequest("The upload is empty.");
        if (request.Format == "zip")
        {
            if (files.Count != 1 || files[0].Name != "archive")
                throw ApiError.BadRequest("Declare exactly one ZIP archive.");
        }
        else
        {
            if (!names.Contains(BatchFormat.ManifestName) || files.Any(file =>
                file.Name != BatchFormat.ManifestName && !BatchImporter.IsPhotoPath(file.Name)))
                throw ApiError.BadRequest("The folder must contain batch.json and files under img/.");
            if (total > ViewerSettings.MaxBatchRequestBytes)
                throw ApiError.TooLarge("The folder exceeds the batch import size limit.");
        }
        return new UploadDescriptor(request.Format, files, total);
    }

    private sealed record UploadDescriptor(string Format, IReadOnlyList<BatchUploadPart> Parts, long Length);
}
