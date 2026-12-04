using System.Security.Cryptography;
using Microsoft.AspNetCore.WebUtilities;
using PhotoViewer.Middleware;

namespace PhotoViewer.Storage;

internal sealed record Administrator(string Generation, long Revision, byte[] CredentialId, byte[] PublicKey, uint SignCount);
internal sealed record PasskeyChallenge(string? Generation, string Options);

internal sealed class AdministratorStore(Database database, TimeProvider clock)
{
    public async Task<Administrator?> ReadAsync(CancellationToken ct)
    {
        await using var connection = await database.OpenAsync(ct);
        using var statement = Database.Command(connection,
            "SELECT generation, revision, credential_id, public_key, sign_count FROM administrator WHERE id = 1;");
        using var reader = await statement.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return null;
        return new Administrator(reader.GetString(0), reader.GetInt64(1), reader.GetFieldValue<byte[]>(2),
            reader.GetFieldValue<byte[]>(3), (uint)reader.GetInt64(4));
    }

    public async Task<bool> IsGenerationAsync(string expected, CancellationToken ct)
    {
        await using var connection = await database.OpenAsync(ct);
        using var statement = Database.Command(connection, "SELECT generation FROM administrator WHERE id = 1;");
        return string.Equals(await statement.ExecuteScalarAsync(ct) as string, expected, StringComparison.Ordinal);
    }

    public async Task<string> CreateChallengeAsync(string purpose, string? generation, string options, CancellationToken ct)
    {
        var id = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var now = clock.GetUtcNow();
        await using var connection = await database.OpenAsync(ct);
        using var statement = Database.Command(connection, """
            DELETE FROM passkey_challenges WHERE expires_at <= $now;
            INSERT INTO passkey_challenges (id, purpose, generation, options, expires_at)
            VALUES ($id, $purpose, $generation, $options, $expires);
            """);
        statement.Parameters.AddWithValue("$now", now.ToUnixTimeSeconds());
        statement.Parameters.AddWithValue("$expires", now.AddMinutes(5).ToUnixTimeSeconds());
        statement.Parameters.AddWithValue("$id", id);
        statement.Parameters.AddWithValue("$purpose", purpose);
        statement.Parameters.AddWithValue("$generation", (object?)generation ?? DBNull.Value);
        statement.Parameters.AddWithValue("$options", options);
        await statement.ExecuteNonQueryAsync(ct);
        return id;
    }

    public async Task<PasskeyChallenge> TakeChallengeAsync(string id, string purpose, CancellationToken ct)
    {
        await using var connection = await database.OpenAsync(ct);
        using var statement = Database.Command(connection, """
            DELETE FROM passkey_challenges
            WHERE id = $id AND purpose = $purpose AND expires_at > $now
            RETURNING generation, options;
            """);
        statement.Parameters.AddWithValue("$id", id);
        statement.Parameters.AddWithValue("$purpose", purpose);
        statement.Parameters.AddWithValue("$now", clock.GetUtcNow().ToUnixTimeSeconds());

        using var reader = await statement.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            throw ApiError.BadRequest("The passkey challenge is invalid, expired, or already used.");
        var challenge = new PasskeyChallenge(reader.IsDBNull(0) ? null : reader.GetString(0), reader.GetString(1));
        await reader.ReadAsync(ct);
        return challenge;
    }

    public async Task<string?> SaveAsync(string? expectedGeneration, byte[] credentialId, byte[] publicKey, uint signCount,
        CancellationToken ct)
    {
        var generation = Guid.NewGuid().ToString("N");
        await using var connection = await database.OpenAsync(ct);
        using var statement = Database.Command(connection, expectedGeneration is null
            ? """
              INSERT OR IGNORE INTO administrator (id, generation, revision, credential_id, public_key, sign_count)
              VALUES (1, $generation, 0, $credential, $key, $counter);
              """
            : """
              UPDATE administrator SET generation = $generation, revision = 0, credential_id = $credential,
                  public_key = $key, sign_count = $counter WHERE id = 1 AND generation = $expected;
              """);
        if (expectedGeneration is not null)
            statement.Parameters.AddWithValue("$expected", expectedGeneration);
        statement.Parameters.AddWithValue("$generation", generation);
        statement.Parameters.AddWithValue("$credential", credentialId);
        statement.Parameters.AddWithValue("$key", publicKey);
        statement.Parameters.AddWithValue("$counter", (long)signCount);
        return await statement.ExecuteNonQueryAsync(ct) == 1 ? generation : null;
    }

    public async Task<bool> UpdateCounterAsync(Administrator admin, uint signCount, CancellationToken ct)
    {
        await using var connection = await database.OpenAsync(ct);
        using var statement = Database.Command(connection, """
            UPDATE administrator SET sign_count = $counter, revision = revision + 1
            WHERE id = 1 AND generation = $generation AND revision = $revision;
            """);
        statement.Parameters.AddWithValue("$generation", admin.Generation);
        statement.Parameters.AddWithValue("$revision", admin.Revision);
        statement.Parameters.AddWithValue("$counter", (long)signCount);
        return await statement.ExecuteNonQueryAsync(ct) == 1;
    }
}
