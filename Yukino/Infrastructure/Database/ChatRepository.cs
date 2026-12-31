using Yukino.Domain.Enums;
using Yukino.Domain.Models;

namespace Yukino.Infrastructure.Database;

/// <summary>聊天记录、状态和分页。每一轮对话在同一个事务中保存。</summary>
public class ChatRepository
{
    private readonly SqliteDb _db;
    public ChatRepository(SqliteDb db) => _db = db;
    public long EnsureDefaultSession()
    {
        using var connection = _db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT OR IGNORE INTO ChatSessions (Id, Title, CreatedAt, UpdatedAt) VALUES (1, '雪乃との対話', @c, @c)";
        command.Parameters.AddWithValue("@c", DateTime.UtcNow.ToString("o"));
        command.ExecuteNonQuery();
        return 1;
    }
    public (long UserId, long AssistantId) AddTurn(long sessionId, string input, string content,
        MessageStatus status, string error = "")
    {
        using var connection = _db.Open();
        using var transaction = connection.BeginTransaction();
        var now = DateTime.UtcNow.ToString("o");
        long Insert(string role, string content, string error)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO ChatMessages (SessionId, Role, Content, CreatedAt, Status, Error) VALUES (@s, @r, @text, @c, @status, @error); SELECT last_insert_rowid();";
            command.Parameters.AddWithValue("@s", sessionId);
            command.Parameters.AddWithValue("@r", role);
            command.Parameters.AddWithValue("@text", content);
            command.Parameters.AddWithValue("@c", now);
            command.Parameters.AddWithValue("@status", status.ToString());
            command.Parameters.AddWithValue("@error", error);
            return (long)command.ExecuteScalar()!;
        }
        var userId = Insert("User", input, "");
        var assistantId = Insert("Assistant", content, error);
        using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = "UPDATE ChatSessions SET UpdatedAt = @c WHERE Id = @s";
        update.Parameters.AddWithValue("@c", now);
        update.Parameters.AddWithValue("@s", sessionId);
        update.ExecuteNonQuery();
        transaction.Commit();
        return (userId, assistantId);
    }
    public List<(string Role, string Content)> GetRecent(long sessionId, int count)
    {
        using var connection = _db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Role, Content FROM ChatMessages WHERE SessionId = @s AND Status = 'Completed' ORDER BY Id DESC LIMIT @n";
        command.Parameters.AddWithValue("@s", sessionId);
        command.Parameters.AddWithValue("@n", count);
        var list = new List<(string, string)>();
        using var reader = command.ExecuteReader();
        while (reader.Read()) list.Add((reader.GetString(0), reader.GetString(1)));
        list.Reverse();
        return list;
    }
    public HistoryPage LoadPage(long sessionId, long? beforeId = null, int count = 100)
    {
        count = Math.Clamp(count, 1, 500);
        using var connection = _db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Role, Content, CreatedAt, Status, Error FROM ChatMessages WHERE SessionId = @s AND Id < @before ORDER BY Id DESC LIMIT @n";
        command.Parameters.AddWithValue("@s", sessionId);
        command.Parameters.AddWithValue("@before", beforeId ?? long.MaxValue);
        command.Parameters.AddWithValue("@n", count + 1);
        var list = new List<ChatMessage>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            list.Add(new ChatMessage
            {
                Id = reader.GetInt64(0), SessionId = sessionId,
                Role = Enum.Parse<Role>(reader.GetString(1)), Content = reader.GetString(2),
                CreatedAt = reader.GetString(3),
                Status = Enum.TryParse<MessageStatus>(reader.GetString(4), out var status) ? status : MessageStatus.Completed,
                Error = reader.GetString(5)
            });
        var hasMore = list.Count > count;
        if (hasMore) list.RemoveAt(list.Count - 1);
        list.Reverse();
        return new HistoryPage(list, hasMore);
    }

    /// <summary>清空指定会话的全部聊天记录。</summary>
    public void ClearSession(long sessionId)
    {
        using var connection = _db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM ChatMessages WHERE SessionId = @s";
        command.Parameters.AddWithValue("@s", sessionId);
        command.ExecuteNonQuery();
    }
}
