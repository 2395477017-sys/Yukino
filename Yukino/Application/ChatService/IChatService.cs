using Yukino.Domain.Models;

namespace Yukino.Core.ChatService;

public interface IChatService
{
    /// <summary>
    /// 发送一条用户消息并流式获取雪乃回复；onToken 用于增量回传。
    /// </summary>
    Task<ChatResult> SendAsync(string userInput, CancellationToken ct, IProgress<string>? onToken = null);

    /// <summary>按 Id 游标加载历史，默认恢复最近 100 条。</summary>
    HistoryPage LoadHistory(long? beforeId = null, int count = 100);

    /// <summary>清空当前会话的全部聊天记录。</summary>
    void ClearHistory();
}
