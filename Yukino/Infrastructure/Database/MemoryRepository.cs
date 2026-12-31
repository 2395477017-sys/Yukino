using Yukino.Domain.Enums;
using Yukino.Domain.Models;

namespace Yukino.Infrastructure.Database;

/// <summary>
/// 长期记忆持久化（P3 记忆提取/检索将基于此类扩展）。
/// </summary>
public class MemoryRepository
{
    private readonly SqliteDb _db;

    public MemoryRepository(SqliteDb db) => _db = db;

    public List<Memory> GetAll()
    {
        using var connection = _db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Category, Content, Importance, CreatedAt, UpdatedAt FROM Memories ORDER BY Id";

        var list = new List<Memory>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new Memory
            {
                Id = reader.GetInt64(0),
                Category = Enum.TryParse<MemoryCategory>(reader.GetString(1), out var c) ? c : MemoryCategory.UserInfo,
                Content = reader.GetString(2),
                Importance = reader.GetInt32(3),
                CreatedAt = reader.GetString(4),
                UpdatedAt = reader.GetString(5)
            });
        }
        return list;
    }

    public void Add(Memory memory)
    {
        var now = DateTime.UtcNow.ToString("o");
        using var connection = _db.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO Memories (Category, Content, Importance, CreatedAt, UpdatedAt) VALUES (@cat, @content, @imp, @c, @c)";
        command.Parameters.AddWithValue("@cat", memory.Category.ToString());
        command.Parameters.AddWithValue("@content", memory.Content);
        command.Parameters.AddWithValue("@imp", memory.Importance);
        command.Parameters.AddWithValue("@c", now);
        command.ExecuteNonQuery();
    }

    public void Delete(long id)
    {
        using var connection = _db.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM Memories WHERE Id = @id";
        command.Parameters.AddWithValue("@id", id);
        command.ExecuteNonQuery();
    }
}
