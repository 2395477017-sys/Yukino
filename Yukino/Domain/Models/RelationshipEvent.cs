using System.Text.Json;

namespace Yukino.Domain.Models;

/// <summary>
/// 关系事件（变化依据的可审计日志）
/// </summary>
public class RelationshipEvent
{
    public long Id { get; set; }
    public string EventType { get; set; } = "";
    public string Description { get; set; } = "";
    public string ScoreChanges { get; set; } = "{}"; // JSON: {"Familiarity":1.0,...}
    public string CreatedAt { get; set; } = "";

    public Dictionary<string, double> GetChanges()
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, double>>(ScoreChanges)
                   ?? new Dictionary<string, double>();
        }
        catch
        {
            return new Dictionary<string, double>();
        }
    }
}
