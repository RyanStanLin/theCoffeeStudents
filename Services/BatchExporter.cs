using System.Globalization;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoViewer.Storage;

namespace PhotoViewer.Services;

internal interface IBatchExporter
{
    Task WriteZipAsync(Stream output, CancellationToken ct);
}

internal sealed class BatchExporter(Database database) : IBatchExporter
{
    private static readonly byte[] ManifestStart = "{\"people\":["u8.ToArray();
    private static readonly byte[] ManifestEnd = "]}"u8.ToArray();
    private static readonly byte[] Separator = ","u8.ToArray();

    public async Task WriteZipAsync(Stream output, CancellationToken ct)
    {
        await using var connection = await database.OpenAsync(ct);
        // Keep the manifest and original photos on the same snapshot while other requests make edits.
        await using var snapshot = connection.BeginTransaction(deferred: true);
        await using var batches = ReadBatchesAsync(connection, snapshot, ct).GetAsyncEnumerator(ct);
        await batches.MoveNextAsync();
        var first = batches.Current;
        var multiple = await batches.MoveNextAsync();

        await using var zip = await ZipArchive.CreateAsync(output, ZipArchiveMode.Create,
            leaveOpen: true, entryNameEncoding: null, ct);
        await WriteBatchAsync(zip, connection, first, multiple ? "batch-0001/" : "", ct);
        if (multiple)
        {
            var number = 2;
            do
            {
                await WriteBatchAsync(zip, connection, batches.Current, FormattableString.Invariant($"batch-{number:D4}/"), ct);
                number++;
            } while (await batches.MoveNextAsync());
        }
    }

    private static async IAsyncEnumerable<ExportBatch> ReadBatchesAsync(SqliteConnection connection, SqliteTransaction snapshot,
        [EnumeratorCancellation] CancellationToken ct)
    {
        using var query = Database.Command(connection, """
            SELECT p.id, p.name, p.english_name, p.gender, p.grade, p.birth_date, ph.original_type, length(ph.original)
            FROM people p JOIN photos ph ON ph.person_id = p.id
            ORDER BY p.id;
            """, snapshot);
        using var reader = await query.ExecuteReaderAsync(ct);
        var batch = new ExportBatch();
        while (await reader.ReadAsync(ct))
        {
            var id = reader.GetInt64(0);
            var extension = reader.GetString(6) switch
            {
                "image/jpeg" => "jpg",
                "image/png" => "png",
                "image/webp" => "webp",
                _ => throw new InvalidOperationException("A stored photo has an unsupported media type.")
            };
            var path = FormattableString.Invariant($"img/{id}.{extension}");
            var person = new BatchPersonRequest(reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3), reader.GetString(4),
                DateOnly.ParseExact(reader.GetString(5), "yyyy-MM-dd", CultureInfo.InvariantCulture), path);
            var entry = new ExportEntry(id, path, reader.GetInt64(7),
                JsonSerializer.SerializeToUtf8Bytes(person, BatchFormat.JsonOptions));
            if (batch.TryAdd(entry))
                continue;

            yield return batch;
            batch = new ExportBatch();
            if (!batch.TryAdd(entry))
                throw new InvalidOperationException("A stored record exceeds the export batch limits.");
        }

        yield return batch;
    }

    private static async Task WriteBatchAsync(ZipArchive zip, SqliteConnection connection, ExportBatch batch, string prefix,
        CancellationToken ct)
    {
        var manifest = zip.CreateEntry(prefix + BatchFormat.ManifestName, CompressionLevel.NoCompression);
        await using (var stream = await manifest.OpenAsync(ct))
        {
            await stream.WriteAsync(ManifestStart, ct);
            var separator = ReadOnlyMemory<byte>.Empty;
            foreach (var entry in batch.Entries)
            {
                await stream.WriteAsync(separator, ct);
                await stream.WriteAsync(entry.ManifestRow, ct);
                separator = Separator;
            }
            await stream.WriteAsync(ManifestEnd, ct);
        }

        if (batch.Entries.Count == 0)
        {
            await using var images = await zip.CreateEntry(prefix + "img/", CompressionLevel.NoCompression).OpenAsync(ct);
        }

        foreach (var entry in batch.Entries)
        {
            ct.ThrowIfCancellationRequested();
            await using var destination = await zip.CreateEntry(prefix + entry.Path, CompressionLevel.NoCompression).OpenAsync(ct);
            using var original = new SqliteBlob(connection, "photos", "original", entry.Id, readOnly: true);
            await original.CopyToAsync(destination, ct);
        }
    }

    private sealed record ExportEntry(long Id, string Path, long Bytes, byte[] ManifestRow);

    private sealed class ExportBatch
    {
        // Reserve space for the ZIP headers, filenames and directory so a standalone ZIP fits the upload limit.
        private const int ZipOverheadPerEntry = 256;
        private const int ZipOverheadFixed = 1024;
        private long imagesBytes;
        private int manifestBytes = ManifestStart.Length + ManifestEnd.Length;

        public List<ExportEntry> Entries { get; } = [];

        public bool TryAdd(ExportEntry entry)
        {
            var nextManifestSize = manifestBytes + entry.ManifestRow.Length + (Entries.Count == 0 ? 0 : Separator.Length);
            var nextImagesSize = imagesBytes + entry.Bytes;
            var zipOverhead = ZipOverheadPerEntry * (Entries.Count + 2) + ZipOverheadFixed;
            if (Entries.Count >= ViewerSettings.MaxBatchPeople || nextManifestSize > ViewerSettings.MaxManifestBytes ||
                nextManifestSize + nextImagesSize + zipOverhead > ViewerSettings.MaxBatchBytes)
                return false;

            Entries.Add(entry);
            manifestBytes = nextManifestSize;
            imagesBytes = nextImagesSize;
            return true;
        }
    }
}
