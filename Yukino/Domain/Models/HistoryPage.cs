namespace Yukino.Domain.Models;

public record HistoryPage(IReadOnlyList<ChatMessage> Messages, bool HasMore);
