using Microsoft.Data.Sqlite;
using System.IO;

namespace Yukino.Infrastructure.Database;

/// <summary>
/// SQLite 数据库访问。库文件位于 %LOCALAPPDATA%\YukinoAI\yukino.db
/// </summary>
public class SqliteDb
{
    private readonly string _connectionString;

    public SqliteDb(string? directory = null)
    {
        var dir = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "YukinoAI");
        Directory.CreateDirectory(dir);
        var dbPath = Path.Combine(dir, "yukino.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            ForeignKeys = true
        }.ToString();
        Initialize();
    }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private void Initialize()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = Schema;
        command.ExecuteNonQuery();

        // 已有聊天记录自动兼容新状态字段，不删除或重建旧表。
        using var columns = connection.CreateCommand();
        columns.CommandText = "PRAGMA table_info(ChatMessages)";
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var reader = columns.ExecuteReader())
            while (reader.Read()) names.Add(reader.GetString(1));
        foreach (var (name, definition) in new[]
        {
            ("Status", "TEXT NOT NULL DEFAULT 'Completed'"),
            ("Error", "TEXT NOT NULL DEFAULT ''")
        })
        {
            if (names.Contains(name)) continue;
            using var migration = connection.CreateCommand();
            migration.CommandText = $"ALTER TABLE ChatMessages ADD COLUMN {name} {definition}";
            migration.ExecuteNonQuery();
        }
    }

    private const string Schema = @"
CREATE TABLE IF NOT EXISTS ChatSessions (
    Id        INTEGER PRIMARY KEY AUTOINCREMENT,
    Title     TEXT    NOT NULL DEFAULT '新对话',
    CreatedAt TEXT    NOT NULL,
    UpdatedAt TEXT    NOT NULL
);

CREATE TABLE IF NOT EXISTS ChatMessages (
    Id        INTEGER PRIMARY KEY AUTOINCREMENT,
    SessionId INTEGER NOT NULL REFERENCES ChatSessions(Id) ON DELETE CASCADE,
    Role      TEXT    NOT NULL,
    Content   TEXT    NOT NULL,
    CreatedAt TEXT    NOT NULL
);
CREATE INDEX IF NOT EXISTS IX_ChatMessages_Session ON ChatMessages(SessionId, Id);

CREATE TABLE IF NOT EXISTS Memories (
    Id          INTEGER PRIMARY KEY AUTOINCREMENT,
    Category    TEXT    NOT NULL,
    Content     TEXT    NOT NULL,
    Importance  INTEGER NOT NULL DEFAULT 1,
    CreatedAt   TEXT    NOT NULL,
    UpdatedAt   TEXT    NOT NULL
);

CREATE TABLE IF NOT EXISTS Relationship (
    Id          INTEGER PRIMARY KEY AUTOINCREMENT,
    Familiarity REAL    NOT NULL DEFAULT 0,
    Trust       REAL    NOT NULL DEFAULT 0,
    Closeness   REAL    NOT NULL DEFAULT 0,
    Initiative  REAL    NOT NULL DEFAULT 0,
    Stage       TEXT    NOT NULL DEFAULT 'A',
    UpdatedAt   TEXT    NOT NULL
);

CREATE TABLE IF NOT EXISTS RelationshipEvents (
    Id           INTEGER PRIMARY KEY AUTOINCREMENT,
    EventType    TEXT    NOT NULL,
    Description  TEXT    NOT NULL,
    ScoreChanges TEXT    NOT NULL,
    CreatedAt    TEXT    NOT NULL
);";
}
