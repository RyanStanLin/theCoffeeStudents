using System.IO.Compression;
using System.Text.Json;
using PhotoViewer.Middleware;

namespace PhotoViewer.Services;

internal interface IBatchImporter
{
    Task<BatchResponse> ImportZipAsync(IFormFile archive, CancellationToken ct, Guid? uploadId = null);
    Task<BatchResponse> ImportFolderAsync(IFormFileCollection files, CancellationToken ct, Guid? uploadId = null);
}

internal sealed class BatchImporter(IPeopleService people) : IBatchImporter
{
    public async Task<BatchResponse> ImportZipAsync(IFormFile archive, CancellationToken ct, Guid? uploadId = null)
    {
        if (archive.Length > ViewerSettings.MaxBatchBytes)
            throw ApiError.TooLarge($"The ZIP may be at most {ViewerSettings.MaxBatchMiB} MiB.");
        try
        {
            await using var source = archive.OpenReadStream();
            using var zip = new ZipArchive(source, ZipArchiveMode.Read);
            var parts = new Dictionary<string, BatchPart>(StringComparer.Ordinal);
            string? root = null;
            foreach (var entry in zip.Entries)
            {
                var path = entry.FullName;
                if (path.StartsWith("__MACOSX/", StringComparison.Ordinal) || path.EndsWith('/'))
                    continue;
                if (!parts.TryAdd(path, new BatchPart(entry.Open, entry.Length)))
                    throw ApiError.BadRequest("The ZIP contains duplicate file paths.");

                if (path == BatchFormat.ManifestName || (path.EndsWith("/" + BatchFormat.ManifestName, StringComparison.Ordinal) &&
                    path.Count(ch => ch == '/') == 1))
                {
                    if (root is not null)
                        throw ApiError.BadRequest("The ZIP contains more than one batch.json. Extract it and import each batch folder separately.");
                    root = path[..^BatchFormat.ManifestName.Length];
                }
            }

            if (root is null)
                throw ApiError.BadRequest("Place batch.json and img/ at the ZIP root or inside one top-level folder.");

            return await ImportAsync(path => parts.GetValueOrDefault(root + path), ct, uploadId);
        }
        catch (InvalidDataException)
        {
            throw ApiError.BadRequest("The uploaded ZIP is invalid or uses unsupported compression.");
        }
        catch (NotSupportedException)
        {
            throw ApiError.BadRequest("The uploaded ZIP uses an unsupported feature.");
        }
    }

    public Task<BatchResponse> ImportFolderAsync(IFormFileCollection files, CancellationToken ct, Guid? uploadId = null)
    {
        var parts = new Dictionary<string, BatchPart>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (file.Name != BatchFormat.ManifestName && !IsPhotoPath(file.Name))
                throw ApiError.BadRequest("Name each folder upload part batch.json or its img/ path.");
            if (!parts.TryAdd(file.Name, new BatchPart(file.OpenReadStream, file.Length)))
                throw ApiError.BadRequest("The folder upload contains duplicate file paths.");
        }

        return ImportAsync(path => parts.GetValueOrDefault(path), ct, uploadId);
    }

    private async Task<BatchResponse> ImportAsync(Func<string, BatchPart?> lookup, CancellationToken ct, Guid? uploadId)
    {
        var manifest = lookup(BatchFormat.ManifestName) ?? throw ApiError.BadRequest("batch.json is missing.");
        if (manifest.Length > ViewerSettings.MaxManifestBytes)
            throw ApiError.TooLarge("batch.json may be at most 2 MiB.");

        BatchRequest? batch;
        try
        {
            await using var input = manifest.Open();
            batch = await JsonSerializer.DeserializeAsync<BatchRequest>(input, BatchFormat.JsonOptions, ct);
        }
        catch (JsonException)
        {
            throw ApiError.BadRequest("batch.json must be valid JSON with a people array and birthDate in YYYY-MM-DD format.");
        }

        if (batch?.People is not { Count: > 0 } rows)
            throw ApiError.BadRequest("batch.json must include at least one person in people.");
        if (rows.Count > ViewerSettings.MaxBatchPeople)
            throw ApiError.TooLarge("Each batch may contain at most 2,000 people.");

        var entries = new List<BatchEntry>(rows.Count);
        var total = manifest.Length;
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index] ?? throw ApiError.BadRequest($"people[{index}] must be an object.");
            var path = row.PhotoPath;
            if (path is null || !IsPhotoPath(path))
                throw ApiError.BadRequest($"people[{index}].photoPath must be a relative file path under img/.");
            var part = lookup(path) ?? throw ApiError.BadRequest($"Photo file is missing for people[{index}]: {path}.");
            if (part.Length > ViewerSettings.MaxPhotoBytes)
                throw ApiError.TooLarge($"The photo for people[{index}] exceeds 20 MiB.");
            total += part.Length;
            if (total > ViewerSettings.MaxBatchBytes)
                throw ApiError.TooLarge($"The manifest and referenced photos may total at most {ViewerSettings.MaxBatchMiB} MiB.");

            try
            {
                entries.Add(new BatchEntry(PersonData.Validate(row.ToPerson()), part.Open, part.Length, path));
            }
            catch (ApiError error)
            {
                throw new ApiError(error.Status, $"people[{index}]: {error.Message}");
            }
        }

        return await people.ImportAsync(entries, ct, uploadId);
    }

    internal static bool IsPhotoPath(string path)
    {
        return path.StartsWith("img/", StringComparison.Ordinal) &&
               path.Length <= 512 &&
               !path.Contains('\\') &&
               !path.Contains(':') &&
               !path.Any(char.IsControl) &&
               path.Split('/').All(segment => segment.Length > 0 && segment is not ("." or ".."));
    }

    private sealed record BatchPart(Func<Stream> Open, long Length);
}
