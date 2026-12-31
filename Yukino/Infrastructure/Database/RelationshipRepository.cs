using Yukino.Domain.Models;

namespace Yukino.Infrastructure.Database;

/// <summary>
/// 关系状态与事件持久化。状态为单行（Id=1）。
/// </summary>
public class RelationshipRepository
{
    private readonly SqliteDb _db;

    public RelationshipRepository(SqliteDb db) => _db = db;

    public RelationshipState EnsureInitial()
    {
        using var connection = _db.Open();
        using var select = connection.CreateCommand();
        select.CommandText =
            "SELECT Id, Familiarity, Trust, Closeness, Initiative, Stage, UpdatedAt FROM Relationship WHERE Id = 1";
        using var reader = select.ExecuteReader();
        if (reader.Read())
        {
            return new RelationshipState
            {
                Id = reader.GetInt64(0),
                Familiarity = reader.GetDouble(1),
                Trust = reader.GetDouble(2),
                Closeness = reader.GetDouble(3),
                Initiative = reader.GetDouble(4),
                Stage = reader.GetString(5),
                UpdatedAt = reader.GetString(6)
            };
        }

        var now = DateTime.UtcNow.ToString("o");
        using var insert = connection.CreateCommand();
        insert.CommandText =
            "INSERT INTO Relationship (Id, Familiarity, Trust, Closeness, Initiative, Stage, UpdatedAt) " +
            "VALUES (1, 0, 0, 0, 0, 'A', @c)";
        insert.Parameters.AddWithValue("@c", now);
        insert.ExecuteNonQuery();

        return new RelationshipState { Id = 1, Stage = "A", UpdatedAt = now };
    }

    public void Save(RelationshipState state)
    {
        var now = DateTime.UtcNow.ToString("o");
        using var connection = _db.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "UPDATE Relationship SET Familiarity=@f, Trust=@t, Closeness=@c, Initiative=@i, Stage=@s, UpdatedAt=@u WHERE Id=1";
        command.Parameters.AddWithValue("@f", state.Familiarity);
        command.Parameters.AddWithValue("@t", state.Trust);
        command.Parameters.AddWithValue("@c", state.Closeness);
        command.Parameters.AddWithValue("@i", state.Initiative);
        command.Parameters.AddWithValue("@s", state.Stage);
        command.Parameters.AddWithValue("@u", now);
        command.ExecuteNonQuery();
    }

    public void AddEvent(string eventType, string description, string scoreChanges)
    {
        using var connection = _db.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO RelationshipEvents (EventType, Description, ScoreChanges, CreatedAt) VALUES (@t, @d, @s, @c)";
        command.Parameters.AddWithValue("@t", eventType);
        command.Parameters.AddWithValue("@d", description);
        command.Parameters.AddWithValue("@s", scoreChanges);
        command.Parameters.AddWithValue("@c", DateTime.UtcNow.ToString("o"));
        command.ExecuteNonQuery();
    }
}
