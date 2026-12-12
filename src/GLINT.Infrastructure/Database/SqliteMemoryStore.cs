using System.Globalization;
using GLINT.Core.Memory;
using GLINT.Infrastructure.Security;
using Microsoft.Data.Sqlite;

namespace GLINT.Infrastructure.Database;

/// <summary>Names, notes, relationships, categories and reminder texts are encrypted per field (see <see cref="FieldCipher"/>).</summary>
public sealed class SqliteMemoryStore(SqliteDatabase db, TimeProvider time, FieldCipher? cipher = null) : IMemoryStore
{
    private readonly FieldCipher _cipher = cipher ?? FieldCipher.None;
    private const string Columns = "id, kind, title, detail, relationship, birthday, anniversary, event_date, event_time, category, updated_at";

    public async Task<IReadOnlyList<MemoryItem>> ListAsync(CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM memories;";
        var list = new List<MemoryItem>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(Read(r));
        // Sorted here: titles are ciphertext in the database.
        return [.. list.OrderBy(m => m.Kind).ThenBy(m => m.Title, StringComparer.OrdinalIgnoreCase)];
    }

    public async Task<MemoryItem> SaveAsync(MemoryItem item, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        var now = time.GetUtcNow();
        await using var c = await db.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = item.Id == 0
            ? $"""
               INSERT INTO memories (kind, title, detail, relationship, birthday, anniversary, event_date, event_time, category, created_at, updated_at)
               VALUES ($kind, $title, $detail, $rel, $bday, $anniv, $date, $time, $cat, $now, $now) RETURNING {Columns};
               """
            : $"""
               UPDATE memories SET kind = $kind, title = $title, detail = $detail, relationship = $rel, birthday = $bday,
                   anniversary = $anniv, event_date = $date, event_time = $time, category = $cat, updated_at = $now
               WHERE id = $id RETURNING {Columns};
               """;
        cmd.Parameters.AddWithValue("$id", item.Id);
        cmd.Parameters.AddWithValue("$kind", (int)item.Kind);
        cmd.Parameters.AddWithValue("$title", _cipher.Seal(item.Title));
        cmd.Parameters.AddWithValue("$detail", (object?)_cipher.Seal(item.Detail) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$rel", (object?)_cipher.Seal(item.Relationship) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$bday", (object?)item.Birthday?.ToString() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$anniv", (object?)item.Anniversary?.ToString() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$date", (object?)item.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$time", (object?)item.Time?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cat", (object?)_cipher.Seal(item.Category) ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$now", now.ToUnixTimeMilliseconds());
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await r.ReadAsync(ct).ConfigureAwait(false)
            ? Read(r)
            : throw new KeyNotFoundException($"Memory {item.Id} does not exist.");
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM memories WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<bool> WasRemindedAsync(string key, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM reminders_sent WHERE key = $k;";
        cmd.Parameters.AddWithValue("$k", key);
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
    }

    public async Task MarkRemindedAsync(string key, string text, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT OR IGNORE INTO reminders_sent (key, text, sent_at) VALUES ($k, $t, $now);";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$t", _cipher.Seal(text));
        cmd.Parameters.AddWithValue("$now", time.GetUtcNow().ToUnixTimeMilliseconds());
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> RemindersSinceAsync(DateTimeOffset since, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        // Empty text marks "nothing to say" bookkeeping (e.g. a skipped brief), not something the user heard.
        cmd.CommandText = "SELECT text FROM reminders_sent WHERE sent_at >= $since AND text <> '' ORDER BY sent_at DESC LIMIT 20;";
        cmd.Parameters.AddWithValue("$since", since.ToUnixTimeMilliseconds());
        var list = new List<string>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(_cipher.Open(r.GetString(0))!);
        return list;
    }

    private MemoryItem Read(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        Kind = (MemoryKind)r.GetInt32(1),
        Title = _cipher.Open(r.GetString(2))!,
        Detail = r.IsDBNull(3) ? null : _cipher.Open(r.GetString(3)),
        Relationship = r.IsDBNull(4) ? null : _cipher.Open(r.GetString(4)),
        Birthday = !r.IsDBNull(5) && MonthDay.TryParse(r.GetString(5), out var b) ? b : null,
        Anniversary = !r.IsDBNull(6) && MonthDay.TryParse(r.GetString(6), out var a) ? a : null,
        Date = r.IsDBNull(7) ? null : DateOnly.ParseExact(r.GetString(7), "yyyy-MM-dd", CultureInfo.InvariantCulture),
        Time = r.IsDBNull(8) ? null : TimeOnly.ParseExact(r.GetString(8), "HH:mm", CultureInfo.InvariantCulture),
        Category = r.IsDBNull(9) ? null : _cipher.Open(r.GetString(9)),
        UpdatedAt = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(10))
    };
}
