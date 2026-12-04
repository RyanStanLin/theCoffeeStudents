using Microsoft.Data.Sqlite;

namespace PhotoViewer.Storage;

internal sealed class Database(ViewerSettings settings)
{
    private readonly string connectionString = new SqliteConnectionStringBuilder
    {
        DataSource = Path.Combine(settings.DataDirectory, "viewer.sqlite"),
        ForeignKeys = true,
        DefaultTimeout = 15
    }.ToString();

    public async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(connectionString);
        try
        {
            await connection.OpenAsync(ct);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    public async Task InitializeAsync(CancellationToken ct)
    {
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(settings.DataDirectory);
        else
            Directory.CreateDirectory(settings.DataDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await using var connection = await OpenAsync(ct);
        using var wal = Command(connection, "PRAGMA journal_mode = WAL;");
        await wal.ExecuteScalarAsync(ct);

        using var schema = Command(connection, """
            CREATE TABLE IF NOT EXISTS people (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL,
                english_name TEXT,
                gender TEXT NOT NULL,
                grade TEXT NOT NULL,
                birth_date TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS photos (
                person_id INTEGER PRIMARY KEY REFERENCES people(id) ON DELETE CASCADE,
                version TEXT NOT NULL,
                original_type TEXT NOT NULL,
                original BLOB NOT NULL,
                preview BLOB NOT NULL,
                preview_width INTEGER NOT NULL,
                preview_height INTEGER NOT NULL,
                dominant_color TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS name_suffixes (
                person_id INTEGER NOT NULL REFERENCES people(id) ON DELETE CASCADE,
                field INTEGER NOT NULL,
                position INTEGER NOT NULL,
                suffix BLOB NOT NULL,
                display TEXT NOT NULL,
                PRIMARY KEY (person_id, field, position)
            ) WITHOUT ROWID;

            CREATE INDEX IF NOT EXISTS name_suffix_lookup ON name_suffixes(suffix);

            CREATE TABLE IF NOT EXISTS access_settings (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                passcode_hash TEXT,
                version TEXT NOT NULL
            );

            INSERT OR IGNORE INTO access_settings VALUES (1, NULL, '');

            CREATE TABLE IF NOT EXISTS administrator (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                generation TEXT NOT NULL,
                revision INTEGER NOT NULL,
                credential_id BLOB NOT NULL,
                public_key BLOB NOT NULL,
                sign_count INTEGER NOT NULL
            );

            CREATE TABLE IF NOT EXISTS passkey_challenges (
                id TEXT PRIMARY KEY,
                purpose TEXT NOT NULL,
                generation TEXT,
                options TEXT NOT NULL,
                expires_at INTEGER NOT NULL
            ) WITHOUT ROWID;

            CREATE INDEX IF NOT EXISTS passkey_challenge_expiry ON passkey_challenges(expires_at);

            CREATE TABLE IF NOT EXISTS batch_import_results (
                id TEXT PRIMARY KEY,
                result TEXT NOT NULL
            ) WITHOUT ROWID;
            """);
        await schema.ExecuteNonQueryAsync(ct);
    }

    public static SqliteCommand Command(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        return command;
    }
}
