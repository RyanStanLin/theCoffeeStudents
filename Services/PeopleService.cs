using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PhotoViewer.Storage;
using PhotoViewer.Middleware;

namespace PhotoViewer.Services;

internal interface IPeopleService
{
    Task<PeopleResponse> ListAsync(string? query, int? limit, int? offset, CancellationToken ct);
    Task<PredictionResponse> PredictAsync(string? query, int? limit, CancellationToken ct);
    Task<PersonResponse?> GetAsync(long id, CancellationToken ct);
    Task<PhotoFile?> GetPhotoAsync(long id, bool preview, CancellationToken ct);
    Task<PersonResponse> CreateAsync(PersonRequest request, IFormFile photo, CancellationToken ct);
    Task<PersonResponse?> UpdateAsync(long id, PersonRequest request, CancellationToken ct);
    Task<PersonResponse?> ReplacePhotoAsync(long id, IFormFile photo, CancellationToken ct);
    Task<bool> DeleteAsync(long id, CancellationToken ct);
    Task<BatchResponse> ImportAsync(IReadOnlyList<BatchEntry> entries, CancellationToken ct, Guid? uploadId = null);
    Task<BatchResponse?> GetBatchResultAsync(Guid uploadId, CancellationToken ct);
}

internal sealed record PhotoFile(string Version, string ContentType, byte[] Bytes);
internal sealed record BatchEntry(PersonData Person, Func<Stream> OpenPhoto, long PhotoLength, string PhotoPath);

internal sealed class PeopleService(Database database, IPhotoProcessor photoProcessor) : IPeopleService
{
    private const string PersonColumns = """
        p.id, p.name, p.english_name, p.gender, p.grade, p.birth_date,
        ph.version, ph.preview_width, ph.preview_height, ph.dominant_color
        """;

    private const string SearchRanking = """
        exact DESC, is_prefix DESC, (field = 2), position, length(display) DESC, display COLLATE NOCASE, field
        """;

    private static readonly string SearchSql = $"""
        WITH candidates AS (
            SELECT person_id, field, position, display, suffix = $nameFrom AS exact, position = 0 AS is_prefix
            FROM name_suffixes WHERE suffix >= $nameFrom AND suffix < $nameTo AND field <> 2
            UNION ALL
            SELECT person_id, field, position, display, suffix = $pinyinFrom AS exact, position = 0 AS is_prefix
            FROM name_suffixes WHERE suffix >= $pinyinFrom AND suffix < $pinyinTo AND field = 2
        ),
        ranked AS (
            SELECT *, ROW_NUMBER() OVER (PARTITION BY person_id ORDER BY {SearchRanking}) AS person_rank
            FROM candidates
        )
        SELECT {PersonColumns}, r.field, r.display, r.position
        FROM ranked r JOIN people p ON p.id = r.person_id JOIN photos ph ON ph.person_id = p.id
        WHERE r.person_rank = 1
        ORDER BY {SearchRanking}, p.id
        LIMIT $limit OFFSET $offset;
        """;

    public async Task<PeopleResponse> ListAsync(string? query, int? limit, int? offset, CancellationToken ct)
    {
        var normalizedQuery = PersonData.SearchQuery(query);
        var pageSize = PageSize(limit, 30, 100);
        var skip = offset.GetValueOrDefault();
        if (skip < 0 || skip > int.MaxValue - pageSize)
            throw ApiError.BadRequest("offset is out of range.");

        await using var connection = await database.OpenAsync(ct);
        using var command = Database.Command(connection, normalizedQuery.Length == 0
            ? $"SELECT {PersonColumns} FROM people p JOIN photos ph ON ph.person_id = p.id ORDER BY p.id LIMIT $limit OFFSET $offset;"
            : SearchSql);
        if (normalizedQuery.Length > 0)
            NameSearch.BindQuery(command, normalizedQuery);
        BindPage(command, pageSize + 1, skip);
        using var reader = await command.ExecuteReaderAsync(ct);
        var people = new List<PersonResponse>(pageSize);
        while (people.Count < pageSize && await reader.ReadAsync(ct))
            people.Add(ReadPerson(reader));
        int? next = people.Count == pageSize && await reader.ReadAsync(ct) ? skip + pageSize : null;
        return new PeopleResponse(people, next);
    }

    public async Task<PredictionResponse> PredictAsync(string? query, int? limit, CancellationToken ct)
    {
        var normalizedQuery = PersonData.SearchQuery(query);
        var pageSize = PageSize(limit, 10, 50);
        if (normalizedQuery.Length == 0)
            return new PredictionResponse(normalizedQuery, null, []);

        await using var connection = await database.OpenAsync(ct);
        using var command = Database.Command(connection, SearchSql);
        NameSearch.BindQuery(command, normalizedQuery);
        BindPage(command, pageSize, 0);
        using var reader = await command.ExecuteReaderAsync(ct);
        var matches = new List<PredictionMatch>(pageSize);
        while (await reader.ReadAsync(ct))
        {
            var field = reader.GetInt32(10);
            var display = reader.GetString(11);
            var position = reader.GetInt32(12);
            var matchedQuery = field == NameSearch.PinyinField ? NameSearch.NormalizePinyin(normalizedQuery) : normalizedQuery;
            var length = matchedQuery.Length;
            matches.Add(new PredictionMatch(ReadPerson(reader), field switch
            {
                0 => "name",
                1 => "englishName",
                _ => "pinyin"
            }, display, position, length));
        }

        var top = matches.Count > 0 ? matches[0] : null;
        var completion = top is { MatchStart: 0 } && top.MatchLength < top.MatchedValue.Length
            ? top.MatchedValue[top.MatchLength..]
            : null;
        return new PredictionResponse(normalizedQuery, completion, matches);
    }

    public async Task<PersonResponse?> GetAsync(long id, CancellationToken ct)
    {
        await using var connection = await database.OpenAsync(ct);
        return await GetAsync(connection, null, id, ct);
    }

    public async Task<PhotoFile?> GetPhotoAsync(long id, bool preview, CancellationToken ct)
    {
        await using var connection = await database.OpenAsync(ct);
        using var command = Database.Command(connection, preview
            ? "SELECT version, 'image/webp', preview FROM photos WHERE person_id = $id;"
            : "SELECT version, original_type, original FROM photos WHERE person_id = $id;");
        command.Parameters.AddWithValue("$id", id);
        using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new PhotoFile(reader.GetString(0), reader.GetString(1), reader.GetFieldValue<byte[]>(2))
            : null;
    }

    public async Task<PersonResponse> CreateAsync(PersonRequest request, IFormFile file, CancellationToken ct)
    {
        var person = PersonData.Validate(request);
        await using var stream = file.OpenReadStream();
        var photo = await photoProcessor.ProcessAsync(stream, file.Length, ct);
        await using var connection = await database.OpenAsync(ct);
        using var transaction = connection.BeginTransaction();
        var id = await InsertAsync(connection, transaction, person, photo, ct);
        var saved = await GetAsync(connection, transaction, id, ct);
        await transaction.CommitAsync(ct);
        return saved!;
    }

    public async Task<PersonResponse?> UpdateAsync(long id, PersonRequest request, CancellationToken ct)
    {
        var person = PersonData.Validate(request);
        await using var connection = await database.OpenAsync(ct);
        using var transaction = connection.BeginTransaction();
        using var update = Database.Command(connection, """
            UPDATE people SET name=$name, english_name=$english, gender=$gender, grade=$grade, birth_date=$date
            WHERE id=$id;
            """, transaction);
        update.Parameters.AddWithValue("$id", id);
        BindPerson(update, person);
        if (await update.ExecuteNonQueryAsync(ct) == 0)
            return null;

        using var remove = Database.Command(connection, "DELETE FROM name_suffixes WHERE person_id = $id;", transaction);
        remove.Parameters.AddWithValue("$id", id);
        await remove.ExecuteNonQueryAsync(ct);
        await NameSearch.IndexAsync(connection, transaction, id, person, ct);
        var saved = await GetAsync(connection, transaction, id, ct);
        await transaction.CommitAsync(ct);
        return saved;
    }

    public async Task<PersonResponse?> ReplacePhotoAsync(long id, IFormFile file, CancellationToken ct)
    {
        await using var stream = file.OpenReadStream();
        var photo = await photoProcessor.ProcessAsync(stream, file.Length, ct);
        await using var connection = await database.OpenAsync(ct);
        using var transaction = connection.BeginTransaction();
        using var update = Database.Command(connection, """
            UPDATE photos SET version=$version, original_type=$type, original=$original, preview=$preview,
                preview_width=$width, preview_height=$height, dominant_color=$color WHERE person_id=$id;
            """, transaction);
        BindPhoto(update, id, photo);
        if (await update.ExecuteNonQueryAsync(ct) == 0)
            return null;

        var saved = await GetAsync(connection, transaction, id, ct);
        await transaction.CommitAsync(ct);
        return saved;
    }

    public async Task<bool> DeleteAsync(long id, CancellationToken ct)
    {
        await using var connection = await database.OpenAsync(ct);
        using var delete = Database.Command(connection, "DELETE FROM people WHERE id = $id;");
        delete.Parameters.AddWithValue("$id", id);
        return await delete.ExecuteNonQueryAsync(ct) != 0;
    }

    public async Task<BatchResponse?> GetBatchResultAsync(Guid uploadId, CancellationToken ct)
    {
        await using var connection = await database.OpenAsync(ct);
        return await GetBatchResultAsync(connection, null, uploadId, ct);
    }

    public async Task<BatchResponse> ImportAsync(IReadOnlyList<BatchEntry> entries, CancellationToken ct, Guid? uploadId = null)
    {
        // A batch uses one transaction so reads remain available and no row survives a failed import.
        await using var connection = await database.OpenAsync(ct);
        using var transaction = connection.BeginTransaction();
        if (uploadId is { } id && await GetBatchResultAsync(connection, transaction, id, ct) is { } previous)
            return previous;

        var ids = new List<long>(entries.Count);
        foreach (var entry in entries)
        {
            await using var stream = entry.OpenPhoto();
            ProcessedPhoto photo;
            try
            {
                photo = await photoProcessor.ProcessAsync(stream, entry.PhotoLength, ct);
            }
            catch (ApiError error)
            {
                throw new ApiError(error.Status, $"{entry.PhotoPath}: {error.Message}");
            }
            catch (InvalidDataException)
            {
                throw ApiError.BadRequest($"{entry.PhotoPath}: The photo data is invalid.");
            }
            catch (EndOfStreamException)
            {
                throw ApiError.BadRequest($"{entry.PhotoPath}: The photo data ended unexpectedly.");
            }
            ids.Add(await InsertAsync(connection, transaction, entry.Person, photo, ct));
        }

        var result = new BatchResponse(ids.Count, ids);
        if (uploadId is { } completedId)
        {
            using var save = Database.Command(connection, "INSERT INTO batch_import_results VALUES ($id, $result);", transaction);
            save.Parameters.AddWithValue("$id", completedId.ToString("N"));
            save.Parameters.AddWithValue("$result", JsonSerializer.Serialize(result, BatchFormat.JsonOptions));
            await save.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return result;
    }

    private static async Task<BatchResponse?> GetBatchResultAsync(SqliteConnection connection,
        SqliteTransaction? transaction, Guid uploadId, CancellationToken ct)
    {
        using var query = Database.Command(connection, "SELECT result FROM batch_import_results WHERE id = $id;", transaction);
        query.Parameters.AddWithValue("$id", uploadId.ToString("N"));
        return await query.ExecuteScalarAsync(ct) is string json
            ? JsonSerializer.Deserialize<BatchResponse>(json, BatchFormat.JsonOptions) : null;
    }

    private static async Task<long> InsertAsync(SqliteConnection connection, SqliteTransaction transaction,
        PersonData person, ProcessedPhoto photo, CancellationToken ct)
    {
        using var insert = Database.Command(connection, """
            INSERT INTO people(name, english_name, gender, grade, birth_date)
            VALUES ($name, $english, $gender, $grade, $date) RETURNING id;
            """, transaction);
        BindPerson(insert, person);
        var id = (long)(await insert.ExecuteScalarAsync(ct))!;

        using var image = Database.Command(connection, """
            INSERT INTO photos(person_id, version, original_type, original, preview, preview_width, preview_height, dominant_color)
            VALUES ($id, $version, $type, $original, $preview, $width, $height, $color);
            """, transaction);
        BindPhoto(image, id, photo);
        await image.ExecuteNonQueryAsync(ct);
        await NameSearch.IndexAsync(connection, transaction, id, person, ct);
        return id;
    }

    private static async Task<PersonResponse?> GetAsync(SqliteConnection connection, SqliteTransaction? transaction, long id,
        CancellationToken ct)
    {
        using var command = Database.Command(connection, $"""
            SELECT {PersonColumns} FROM people p JOIN photos ph ON ph.person_id = p.id WHERE p.id = $id;
            """, transaction);
        command.Parameters.AddWithValue("$id", id);
        using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadPerson(reader) : null;
    }

    private static PersonResponse ReadPerson(SqliteDataReader reader)
    {
        var id = reader.GetInt64(0);
        var path = $"/api/people/{id}/photo";
        return new PersonResponse(id, reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetString(3), reader.GetString(4), DateOnly.ParseExact(reader.GetString(5), "yyyy-MM-dd", CultureInfo.InvariantCulture),
            new PhotoResponse(path, $"{path}/preview", reader.GetInt32(7), reader.GetInt32(8), reader.GetString(9)));
    }

    private static void BindPerson(SqliteCommand command, PersonData person)
    {
        command.Parameters.AddWithValue("$name", person.Name);
        command.Parameters.AddWithValue("$english", (object?)person.EnglishName ?? DBNull.Value);
        command.Parameters.AddWithValue("$gender", person.Gender);
        command.Parameters.AddWithValue("$grade", person.Grade);
        command.Parameters.AddWithValue("$date", person.BirthDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    private static void BindPhoto(SqliteCommand command, long id, ProcessedPhoto photo)
    {
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$version", photo.Version);
        command.Parameters.AddWithValue("$type", photo.OriginalType);
        command.Parameters.AddWithValue("$original", photo.Original);
        command.Parameters.AddWithValue("$preview", photo.Preview);
        command.Parameters.AddWithValue("$width", photo.Width);
        command.Parameters.AddWithValue("$height", photo.Height);
        command.Parameters.AddWithValue("$color", photo.DominantColor);
    }

    private static void BindPage(SqliteCommand command, int limit, int offset)
    {
        command.Parameters.AddWithValue("$limit", limit);
        command.Parameters.AddWithValue("$offset", offset);
    }

    private static int PageSize(int? limit, int fallback, int maximum)
    {
        if (limit is < 1 || limit > maximum)
            throw ApiError.BadRequest($"limit must be between 1 and {maximum}.");
        return limit ?? fallback;
    }
}
