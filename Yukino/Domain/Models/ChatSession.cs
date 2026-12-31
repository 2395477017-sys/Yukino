namespace Yukino.Domain.Models;

public class ChatSession
{
    public long Id { get; set; }
    public string Title { get; set; } = "新对话";
    public string CreatedAt { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
}
