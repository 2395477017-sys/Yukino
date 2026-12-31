using Yukino.Domain.Enums;

namespace Yukino.Domain.Models;

public class ChatMessage
{
    public long Id { get; set; }
    public long SessionId { get; set; }
    public Role Role { get; set; }
    public string Content { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public MessageStatus Status { get; set; } = MessageStatus.Completed;
    public string Error { get; set; } = "";
}
