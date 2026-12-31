using Yukino.Core;
using Yukino.Infrastructure.AI;
using Yukino.Infrastructure.Configuration;
using Yukino.Infrastructure.Database;
using Yukino.Domain.Enums;
using Yukino.Domain.Models;
using System.Text;

namespace Yukino.Core.ChatService;

/// <summary>
/// 对话编排：组装提示词 → 获取回复 → 将完整或中断的这一轮原子保存。
/// P1 不触发记忆提取与关系评分（后续阶段接入）。
/// </summary>
public class ChatService : IChatService
{
    private readonly ChatRepository _chatRepo;
    private readonly MemoryService _memory;
    private readonly RelationshipService _relationship;
    private readonly PromptBuilder _prompt;
    private readonly OpenAIChatClient _ai;
    private readonly ISettingsService _settings;
    private readonly long _sessionId;

    public ChatService(
        ChatRepository chatRepo,
        MemoryService memory,
        RelationshipService relationship,
        PromptBuilder prompt,
        OpenAIChatClient ai,
        ISettingsService settings)
    {
        _chatRepo = chatRepo;
        _memory = memory;
        _relationship = relationship;
        _prompt = prompt;
        _ai = ai;
        _settings = settings;
        _sessionId = _chatRepo.EnsureDefaultSession();
    }

    public async Task<ChatResult> SendAsync(string userInput, CancellationToken ct, IProgress<string>? onToken = null)
    {
        var prefs = _settings.Load();
        var history = _chatRepo.GetRecent(_sessionId, Math.Clamp(prefs.ContextMessages, 1, 1000));
        // 翻译是逐句独立任务：带上文只会拉长 prompt（实测 20 条让单次耗时从 1.9s 涨到 4.6s），
        // 还会让模型误以为要承接前文而改动译文，所以翻译模式下完全不带上文。
        if (prefs.TranslatorMode) history.Clear();
        while (history.Count > 0 && history[0].Role != "User") history.RemoveAt(0);

        // 长期记忆检索尚未实现。
        var memories = _memory.RetrieveRelevant(userInput);

        // 当前关系阶段。
        var stage = _relationship.GetCurrent().Stage;

        // 组合 System、已完成的历史与当前输入。
        // 翻译模式下使用极简翻译提示；对话模式下使用雪乃人格 + 语言策略。
        var system = prefs.TranslatorMode
            ? TranslatorSystemPrompt
            : _prompt.BuildSystem(stage, memories) + TranslationPolicy;
        var messages = new List<OpenAIChatClient.ChatMessage> { new("system", system) };
        foreach (var (role, content) in history)
            messages.Add(new OpenAIChatClient.ChatMessage(role == "User" ? "user" : "assistant", content));
        messages.Add(new OpenAIChatClient.ChatMessage("user", userInput));

        var partial = new StringBuilder();
        var progress = new InlineProgress(token => { partial.Append(token); onToken?.Report(token); });
        ChatResult result;
        try
        {
            var reply = await _ai.StreamAsync(messages, ct, progress);
            // 云端模型仍可能吐敬语，翻译模式统一由代码收口语体，保证界面与 TTS 读到同一份文本。
            // 最终结果同时用于界面回显与 TTS 朗读，两者不会出现文本不一致。
            if (prefs.TranslatorMode)
                reply = await PolishTranslationAsync(messages, reply, ct);
            result = new ChatResult(reply, MessageStatus.Completed);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            result = new ChatResult(partial.ToString(), MessageStatus.Stopped);
        }
        catch (Exception ex)
        {
            result = new ChatResult(partial.ToString(), MessageStatus.Failed, ex.Message);
        }
        var ids = _chatRepo.AddTurn(_sessionId, userInput, result.Content, result.Status, result.Error);
        return result with { UserId = ids.UserId, AssistantId = ids.AssistantId };
    }

    /// <summary>
    /// 翻译结果收口：转常体；若仍残留英文单词或中文词语，用更严格的提示重译一次。
    /// 只有在重译结果更干净时才替换，重译失败不影响已拿到的结果。
    /// </summary>
    private async Task<string> PolishTranslationAsync(
        List<OpenAIChatClient.ChatMessage> messages, string reply, CancellationToken ct)
    {
        var plain = JapanesePlainSpeech.ToPlain(reply);
        if (!JapanesePlainSpeech.HasLeftovers(plain)) return plain;

        try
        {
            // 重译只带当前这一句：翻译不依赖上文，把历史再发一遍等于让重译慢一倍。
            var strict = new List<OpenAIChatClient.ChatMessage> { new("system", StrictTranslatorPrompt) };
            strict.Add(messages[^1]);
            var retried = JapanesePlainSpeech.ToPlain(await _ai.StreamAsync(strict, ct));
            if (!JapanesePlainSpeech.HasLeftovers(retried)) return retried;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { /* 重译失败时保留原译文 */ }
        return plain;
    }

    /// <summary>
    /// 语言策略：用户可能用中文输入，需译为日文并以雪乃人格、日文作答；
    /// 输出必须只有日文台词，不含中文译文或解释，便于本地 TTS 直接朗读。
    /// </summary>
    private const string TranslationPolicy = """

        # 言語と応答方針
        - ユーザーは中国語や日本語で書くことがある。中国語の場合は、その意味を日本語に訳してから、雪乃として日本語のみで返答せよ。
        - 出力は雪乃のセリフ（日本語）のみとし、中国語の訳文・注釈・解説は一切含めないこと。
        - 常体（タメ口）で話すこと。です／ます／でした／ください／お疲れさま等の敬語・定型挨拶は使わない。
        - 短文で端的に。「……」は毎回使わない。
        """;

    /// <summary>
    /// 翻译模式系统提示：只负责忠实翻译，提示词保持极简，避免角色设定与长规则干扰译文。
    /// 「纯日语」这条硬约束能减少漏词（英文/中文残留），敬语则交给 JapanesePlainSpeech。
    /// </summary>
    private const string TranslatorSystemPrompt = """
        把用户输入翻译成自然、准确的日语，只输出日语译文，不要解释、不要备注。
        译文必须是纯日语，禁止出现任何英文字母或中文词语。每个词都要译成日语：now→今、you→あなた、stairs→階段、downstairs→階下。
        用简短的常体（タメ口），语气略冷，不要用敬语。
        """;

    /// <summary>检测到漏词时的重译提示，比常规提示更强调逐词翻译。</summary>
    private const string StrictTranslatorPrompt = """
        把用户输入逐词翻译成自然、准确的日语，只输出日语译文。
        严格要求：译文中不得出现任何英文字母，也不得残留中文词语；所有词都要译成日语（now→今、you→あなた、stairs→階段、downstairs→階下）。
        用简短的常体（タメ口），语气略冷，不要用敬语。
        输出前自查一遍，若还有拉丁字母或中文词就重新翻译。
        """;

    public HistoryPage LoadHistory(long? beforeId = null, int count = 100) => _chatRepo.LoadPage(_sessionId, beforeId, count);

    public void ClearHistory() => _chatRepo.ClearSession(_sessionId);

    // 同步累计片段，取消或异常发生时可靠保存最后一段。
    private sealed class InlineProgress(Action<string> callback) : IProgress<string>
    {
        public void Report(string value) => callback(value);
    }
}

/// <summary>
/// 把模型输出的敬体日语确定性地转成常体（タメ口），只改语体不改内容。
/// 顺序敏感：先整句寒暄，再长词尾，最后短词尾；未覆盖的形态保持原样，
/// 宁可留一点敬体也不做会造出病句的机械替换。
/// </summary>
internal static class JapanesePlainSpeech
{
    private static readonly (string From, string To)[] PoliteForms =
    {
        ("お疲れさまでした", "疲れてたのね"),
        ("お疲れさま", "疲れたでしょ"),
        ("ありがとうございます", "礼なんていらないわ"),
        ("よろしくお願いします", "頼んだわよ"),
        ("おはようございます", "おはよう"),
        ("おやすみなさい", "おやすみ"),
        ("いらっしゃいませ", "来たのね"),
        ("どういたしまして", "別に、礼はいらないわ"),
        ("ごめんなさい", "悪かったわね"),
        ("すみません", "悪かったわね"),
        ("ございます", "ある"),
        ("ないでください", "ないで"),
        ("てください", "なさい"),
        ("ください", "なさい"),
        ("ませんでした", "なかった"),
        ("ていました", "ていた"),
        ("しました", "した"),
        ("いました", "いた"),
        ("けました", "けた"),
        ("めました", "めた"),
        ("ています", "てる"),
        ("でいます", "でいる"),
        ("ません", "ない"),
        ("ましょう", "よう"),
        ("でしたか", "だったの"),
        ("でした", "だった"),
        ("ですか", "なの"),
        ("です", "だ"),
    };

    // い形容词与形容词过去式后面不能接「だ」，换完再收掉。
    private static readonly (string From, string To)[] AdjectiveFixes =
    {
        ("かっただ", "かった"),
        ("しいだ", "しい"),
        ("ないだ", "ない"),
        ("いいだ", "いい"),
        ("高いだ", "高い"),
        ("安いだ", "安い"),
        ("大きいだ", "大きい"),
        ("小さいだ", "小さい"),
    };

    public static string ToPlain(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return text;
        var s = text.Trim();
        foreach (var (from, to) in PoliteForms)
            s = s.Replace(from, to, StringComparison.Ordinal);
        foreach (var (from, to) in AdjectiveFixes)
            s = s.Replace(from, to, StringComparison.Ordinal);
        return s.Replace("、。", "。").Replace("。。", "。").Replace("，", "、");
    }

    // 现代日语译文里基本不会出现的简体字；命中只代表「可能漏翻」，触发一次重译。
    private const string ChineseOnlyChars = "了吗呢这买卖们谁什么怎还吧啊哦嗯给让";
    // 日语日常里常见的大写缩写，不算漏翻。
    private static readonly HashSet<string> AllowedLatinWords = new(StringComparer.Ordinal)
    {
        "OK", "NG", "AI", "PC", "TV", "CD", "DVD", "USB", "SNS", "LINE", "BGM", "OP", "ED", "API", "URL", "ID"
    };

    /// <summary>译文中是否残留未翻译的拉丁单词或中文特有字，用于判断要不要重译。</summary>
    public static bool HasLeftovers(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is >= 'A' and <= 'Z' or >= 'a' and <= 'z')
            {
                int start = i;
                while (i < text.Length && text[i] is >= 'A' and <= 'Z' or >= 'a' and <= 'z')
                    i++;
                var word = text[start..i];
                if (!AllowedLatinWords.Contains(word))
                    return true;
            }
        }
        return text.IndexOfAny(ChineseOnlyChars.ToCharArray()) >= 0;
    }
}
