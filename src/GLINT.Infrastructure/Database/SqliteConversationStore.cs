using GLINT.Core.AI;
using GLINT.Core.Conversations;
using Microsoft.Data.Sqlite;

namespace GLINT.Infrastructure.Database;

public sealed class SqliteConversationStore(SqliteDatabase db, TimeProvider time) : IConversationStore
{
    public async Task<ConversationSummary> CreateAsync(string title, CancellationToken ct = default)
    {
        var summary = new ConversationSummary(Guid.CreateVersion7(), title, time.GetUtcNow());
        await using var c = await db.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO conversations (id, title, created_at, updated_at) VALUES ($id, $t, $now, $now);";
        cmd.Parameters.AddWithValue("$id", summary.Id.ToString());
        cmd.Parameters.AddWithValue("$t", title);
        cmd.Parameters.AddWithValue("$now", summary.UpdatedAt.ToUnixTimeMilliseconds());
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return summary;
    }

    public async Task<IReadOnlyList<ConversationSummary>> ListAsync(int limit, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id, title, updated_at FROM conversations ORDER BY updated_at DESC LIMIT $n;";
        cmd.Parameters.AddWithValue("$n", limit);
        var list = new List<ConversationSummary>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(new ConversationSummary(Guid.Parse(r.GetString(0)), r.GetString(1), DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2))));
        return list;
    }

    public async Task<IReadOnlyList<StoredMessage>> GetMessagesAsync(Guid conversationId, int limit, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        // Inner query walks the (conversation_id, id) index backwards; outer restores chronological order.
        cmd.CommandText = """
            SELECT id, role, content, status, created_at FROM (
                SELECT id, role, content, status, created_at FROM messages
                WHERE conversation_id = $c ORDER BY id DESC LIMIT $n)
            ORDER BY id;
            """;
        cmd.Parameters.AddWithValue("$c", conversationId.ToString());
        cmd.Parameters.AddWithValue("$n", limit);
        var list = new List<StoredMessage>(Math.Min(limit, 256));
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(new StoredMessage(r.GetInt64(0), conversationId, (ChatRole)r.GetInt32(1), r.GetString(2),
                (MessageStatus)r.GetInt32(3), DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(4))));
        return list;
    }

    public async Task<IReadOnlyList<StoredMessage>> GetUserMessagesAsync(DateTimeOffset? since, int limit, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT id, conversation_id, content, status, created_at FROM messages
            WHERE role = $user AND created_at >= $since ORDER BY id DESC LIMIT $n;
            """;
        cmd.Parameters.AddWithValue("$user", (int)ChatRole.User);
        cmd.Parameters.AddWithValue("$since", since?.ToUnixTimeMilliseconds() ?? 0);
        cmd.Parameters.AddWithValue("$n", limit);
        var list = new List<StoredMessage>(Math.Min(limit, 256));
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
            list.Add(new StoredMessage(r.GetInt64(0), Guid.Parse(r.GetString(1)), ChatRole.User, r.GetString(2),
                (MessageStatus)r.GetInt32(3), DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(4))));
        return list;
    }

    public async Task<StoredMessage> AppendMessageAsync(Guid conversationId, ChatRole role, string text, MessageStatus status, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        var ms = now.ToUnixTimeMilliseconds();
        await using var c = await db.OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await c.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            UPDATE conversations SET updated_at = $now WHERE id = $c;
            INSERT INTO messages (conversation_id, role, content, status, created_at)
            VALUES ($c, $r, $t, $s, $now) RETURNING id;
            """;
        cmd.Parameters.AddWithValue("$c", conversationId.ToString());
        cmd.Parameters.AddWithValue("$r", (int)role);
        cmd.Parameters.AddWithValue("$t", text);
        cmd.Parameters.AddWithValue("$s", (int)status);
        cmd.Parameters.AddWithValue("$now", ms);
        var id = (long)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return new StoredMessage(id, conversationId, role, text, status, DateTimeOffset.FromUnixTimeMilliseconds(ms));
    }

    public Task RenameAsync(Guid conversationId, string title, CancellationToken ct = default)
        => ExecuteAsync("UPDATE conversations SET title = $t WHERE id = $c;", conversationId, ct, ("$t", title));

    public async Task<bool> IsPrivateAsync(Guid conversationId, CancellationToken ct = default)
    {
        await using var c = await db.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT private FROM conversations WHERE id = $c;";
        cmd.Parameters.AddWithValue("$c", conversationId.ToString());
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is long p && p != 0;
    }

    public Task SetPrivateAsync(Guid conversationId, bool isPrivate, CancellationToken ct = default)
        => ExecuteAsync("UPDATE conversations SET private = $p WHERE id = $c;", conversationId, ct, ("$p", isPrivate ? 1 : 0));

    public Task DeleteAsync(Guid conversationId, CancellationToken ct = default)
        => ExecuteAsync("DELETE FROM conversations WHERE id = $c;", conversationId, ct);

    private async Task ExecuteAsync(string sql, Guid conversationId, CancellationToken ct, params (string Name, object Value)[] args)
    {
        await using var c = await db.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$c", conversationId.ToString());
        foreach (var (n, v) in args) cmd.Parameters.AddWithValue(n, v);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
