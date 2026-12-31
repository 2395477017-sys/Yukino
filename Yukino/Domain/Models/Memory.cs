using Yukino.Domain.Enums;

namespace Yukino.Domain.Models;

public class Memory
{
    public long Id { get; set; }
    public MemoryCategory Category { get; set; }
    public string Content { get; set; } = "";
    public int Importance { get; set; } = 1; // 1~5
    public string CreatedAt { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
}
