namespace Yukino.Domain.Models;

/// <summary>
/// 关系状态（单行，Id=1）
/// </summary>
public class RelationshipState
{
    public long Id { get; set; } = 1;
    public double Familiarity { get; set; }
    public double Trust { get; set; }
    public double Closeness { get; set; }
    public double Initiative { get; set; }
    public string Stage { get; set; } = "A";
    public string UpdatedAt { get; set; } = "";
}
