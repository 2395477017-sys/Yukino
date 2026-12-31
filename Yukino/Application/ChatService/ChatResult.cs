using Yukino.Domain.Enums;

namespace Yukino.Core.ChatService;

public record ChatResult(string Content, MessageStatus Status, string Error = "", long UserId = 0, long AssistantId = 0);

