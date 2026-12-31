namespace Yukino.Infrastructure.Configuration;

/// <summary>
/// 应用设置（云端 API 连接与对话参数）
/// </summary>
public class AppSettings
{
    /// <summary>OpenRouter（OpenAI 兼容）API Key，只允许可打印 ASCII。</summary>
    public string ApiKey { get; set; } = "";
    public string BaseUrl { get; set; } = "https://openrouter.ai/api/v1";
    public string Model { get; set; } = "baidu/ernie-5.5-flash-preview:free";
    public double Temperature { get; set; } = 0.3;
    public int MaxTokens { get; set; } = 256;
    public int ContextMessages { get; set; } = 20;
    public bool EnableStreaming { get; set; } = true;
    public string Language { get; set; } = "ja"; // 雪乃默认日语

    // 翻译模式：true=纯中→日翻译并朗读（不做雪乃对话）；false=雪乃对话模式
    public bool TranslatorMode { get; set; } = true;

    // 本地语音合成（GPT-SoVITS）：只负责朗读译文，翻译模型一律走云端 API
    public bool EnableVoice { get; set; } = true;
    public string VoiceBaseUrl { get; set; } = "http://127.0.0.1:9880";
    public string VoicePythonPath { get; set; } = ""; // 留空则自动探测 python
    public string VoiceServerDir { get; set; } = "";   // 留空则向上搜索 voice 目录
    public string PetFormId { get; set; } = "default"; // 当前桌宠服装形态
    public bool AutoSwitchForm { get; set; } = true;   // 按季节与星期自动换装

    /// <summary>Key 文本是否可用于 HTTP 请求头（非空且全为可打印 ASCII）。</summary>
    public static bool IsApiKeyTextValid(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        foreach (var ch in key)
            if (ch < 0x20 || ch > 0x7E) return false;
        return true;
    }

    /// <summary>当前设置的 API Key 是否可用于 HTTP 请求头。</summary>
    /// <remarks>写成方法而非属性，避免被 JsonSerializer 当成设置字段写进 settings.dat。</remarks>
    public bool IsApiKeyValid() => IsApiKeyTextValid(ApiKey);

    public static AppSettings Default() => new();
}
