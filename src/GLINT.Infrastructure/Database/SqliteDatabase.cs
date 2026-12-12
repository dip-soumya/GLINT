using Microsoft.Data.Sqlite;

namespace GLINT.Infrastructure.Database;

/// <summary>
/// Owns the SQLite file: connection creation and forward-only schema migrations tracked by PRAGMA user_version.
/// Connections are pooled by Microsoft.Data.Sqlite, so opening one per operation is cheap.
/// </summary>
public sealed class SqliteDatabase
{
    private readonly string _connectionString;
    private readonly Lazy<Task> _init;

    // Append-only. Never edit a shipped migration; add a new one.
    private static readonly string[] Migrations =
    [
        """
        CREATE TABLE conversations (
            id         TEXT    NOT NULL PRIMARY KEY,
            title      TEXT    NOT NULL,
            created_at INTEGER NOT NULL,
            updated_at INTEGER NOT NULL);
        CREATE INDEX ix_conversations_updated ON conversations (updated_at DESC);
        CREATE TABLE messages (
            id              INTEGER NOT NULL PRIMARY KEY,
            conversation_id TEXT    NOT NULL REFERENCES conversations (id) ON DELETE CASCADE,
            role            INTEGER NOT NULL,
            content         TEXT    NOT NULL,
            status          INTEGER NOT NULL,
            created_at      INTEGER NOT NULL);
        CREATE INDEX ix_messages_conversation ON messages (conversation_id, id);
        """,
        """
        CREATE TABLE memories (
            id           INTEGER NOT NULL PRIMARY KEY,
            kind         INTEGER NOT NULL,
            title        TEXT    NOT NULL,
            detail       TEXT,
            relationship TEXT,
            birthday     TEXT,
            anniversary  TEXT,
            event_date   TEXT,
            event_time   TEXT,
            category     TEXT,
            created_at   INTEGER NOT NULL,
            updated_at   INTEGER NOT NULL);
        CREATE TABLE reminders_sent (
            key     TEXT    NOT NULL PRIMARY KEY,
            text    TEXT    NOT NULL,
            sent_at INTEGER NOT NULL);
        """,
        """
        ALTER TABLE conversations ADD COLUMN private INTEGER NOT NULL DEFAULT 0;
        """
    ];

    public SqliteDatabase(string databasePath)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            Pooling = true
        }.ToString();
        _init = new Lazy<Task>(MigrateAsync);
    }

    internal static int SchemaVersion => Migrations.Length;

    public async Task<SqliteConnection> OpenAsync(CancellationToken ct = default)
    {
        await _init.Value.WaitAsync(ct).ConfigureAwait(false);
        return await OpenRawAsync(ct).ConfigureAwait(false);
    }

    private async Task<SqliteConnection> OpenRawAsync(CancellationToken ct)
    {
        var c = new SqliteConnection(_connectionString);
        try { await c.OpenAsync(ct).ConfigureAwait(false); }
        catch { await c.DisposeAsync().ConfigureAwait(false); throw; }
        return c;
    }

    private async Task MigrateAsync()
    {
        await using var c = await OpenRawAsync(CancellationToken.None).ConfigureAwait(false);
        await using (var wal = c.CreateCommand())
        {
            wal.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL;";
            await wal.ExecuteNonQueryAsync().ConfigureAwait(false);
        }
        long version;
        await using (var v = c.CreateCommand())
        {
            v.CommandText = "PRAGMA user_version;";
            version = (long)(await v.ExecuteScalarAsync().ConfigureAwait(false))!;
        }
        if (version > Migrations.Length)
            throw new InvalidOperationException($"Database schema v{version} is newer than this build supports (v{Migrations.Length}).");

        for (var i = (int)version; i < Migrations.Length; i++)
        {
            await using var tx = (SqliteTransaction)await c.BeginTransactionAsync().ConfigureAwait(false);
            await using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = Migrations[i] + $"\nPRAGMA user_version = {i + 1};";
            await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
            await tx.CommitAsync().ConfigureAwait(false);
        }
    }
}
