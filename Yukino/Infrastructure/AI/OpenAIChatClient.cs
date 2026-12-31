using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Yukino.Infrastructure.Configuration;

namespace Yukino.Infrastructure.AI;

/// <summary>标准 Chat Completions 客户端，同时支持 JSON 和 SSE。</summary>
public class OpenAIChatClient
{
    private readonly HttpClient _http;
    private readonly ISettingsService _settings;
    public OpenAIChatClient(HttpClient http, ISettingsService settings)
    {
        _http = http;
        _settings = settings;
    }

    public record ChatMessage(string Role, string Content);

    public async Task<string> StreamAsync(
        IEnumerable<ChatMessage> messages, CancellationToken ct, IProgress<string>? onToken = null)
    {
        var settings = _settings.Load();
        // 翻译一律走云端 API，Key 必填；Authorization 头只接受可打印 ASCII，
        // 中文/全角字符会在 SendAsync 抛 HttpRequestException，被下面的 catch 误报成网络故障。
        if (string.IsNullOrWhiteSpace(settings.ApiKey))
            throw new InvalidOperationException("API Key 未配置，请先在设置中填写。");
        if (!settings.IsApiKeyValid())
            throw new InvalidOperationException("API Key 含有中文或全角字符，请切换英文输入法后重新粘贴。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // ResponseHeadersRead 的超时不覆盖后续读流，需要限制完整请求。
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var requestToken = timeout.Token;
        try
        {
            var url = $"{settings.BaseUrl.TrimEnd('/')}/chat/completions";
            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            if (!string.IsNullOrWhiteSpace(settings.ApiKey))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
            request.Content = new StringContent(JsonSerializer.Serialize(new
            {
                model = settings.Model,
                messages = messages.Select(m => new { role = m.Role, content = m.Content }),
                temperature = settings.Temperature,
                max_tokens = settings.MaxTokens,
                stream = settings.EnableStreaming
            }), Encoding.UTF8, "application/json");
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestToken);
            if (!response.IsSuccessStatusCode)
            {
                var hint = response.StatusCode switch
                {
                    System.Net.HttpStatusCode.Unauthorized => "（HTTP 401：API Key 无效、已过期或与当前接口地址不匹配）",
                    System.Net.HttpStatusCode.Forbidden => "（HTTP 403：无权访问该模型或接口）",
                    System.Net.HttpStatusCode.NotFound => "（HTTP 404：API 地址或模型名称不正确）",
                    System.Net.HttpStatusCode.TooManyRequests => "（HTTP 429：请求过于频繁或免费额度已用完，请稍后重试）",
                    _ => ""
                };
                throw new InvalidOperationException($"翻译服务请求失败（HTTP {(int)response.StatusCode}）。请检查 API 配置或稍后重试。{hint}");
            }
            await using var stream = await response.Content.ReadAsStreamAsync(requestToken);
            if (!settings.EnableStreaming || response.Content.Headers.ContentType?.MediaType == "application/json")
            {
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: requestToken);
                var root = document.RootElement;
                ThrowIfError(root);
                if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
                    throw new InvalidOperationException("服务没有返回回复内容。");
                var reply = choices[0].GetProperty("message").GetProperty("content").GetString();
                if (string.IsNullOrWhiteSpace(reply))
                    throw new InvalidOperationException("服务返回了空回复，请重试。");
                onToken?.Report(reply);
                requestToken.ThrowIfCancellationRequested();
                ValidateFinishReason(choices[0]);
                return reply;
            }
            using var reader = new StreamReader(stream);
            var builder = new StringBuilder();
            var eventData = new StringBuilder();
            var finished = false;
            var done = false;
            void ProcessEvent()
            {
                if (eventData.Length == 0) return;
                var data = eventData.ToString().Trim();
                eventData.Clear();
                if (data == "[DONE]") { done = true; return; }
                using var document = JsonDocument.Parse(data);
                var root = document.RootElement;
                ThrowIfError(root);
                if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
                    return; // usage 等元信息事件没有 choices。
                var choice = choices[0];
                // 先保留文字，再报告截断或过滤状态。
                if (choice.TryGetProperty("delta", out var delta) &&
                    delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                {
                    var token = content.GetString();
                    if (!string.IsNullOrEmpty(token)) { builder.Append(token); onToken?.Report(token); }
                }
                ValidateFinishReason(choice);
                if (choice.TryGetProperty("finish_reason", out var reason) && reason.ValueKind == JsonValueKind.String)
                    finished = true;
            }
            while (await reader.ReadLineAsync(requestToken) is { } line)
            {
                if (line.Length == 0) { ProcessEvent(); if (done) break; }
                else if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    if (eventData.Length > 0) eventData.Append('\n');
                    eventData.Append(line[5..].TrimStart(' '));
                }
                // 忽略 SSE 注释、id 和 event 字段。
            }
            if (!done) ProcessEvent();
            requestToken.ThrowIfCancellationRequested();
            if (!done && !finished)
                throw new IOException("连接在回复完成前中断，请重试。已收到的文字已保留。");
            if (string.IsNullOrWhiteSpace(builder.ToString()))
                throw new InvalidOperationException("服务返回了空回复，请重试。");
            return builder.ToString();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("请求超时，请稍后重试。已收到的文字已保留。");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("服务返回的回复格式无效，请检查 API 地址或重试。", ex);
        }
        catch (HttpRequestException ex)
        {
            var detail = ex.InnerException?.Message ?? ex.Message;
            throw new InvalidOperationException($"无法连接翻译服务，请检查网络、代理与 API 地址。（{detail}）");
        }
    }

    /// <summary>
    /// 后台预热：上游首次请求常伴随冷启动（实测 36.7s，预热后降到 1.9s）。
    /// 启动时静默发一条最小请求把模型唤醒，失败不影响正常使用。
    /// </summary>
    public async Task WarmUpAsync()
    {
        var settings = _settings.Load();
        if (!settings.IsApiKeyValid()) return;
        try
        {
            var url = $"{settings.BaseUrl.TrimEnd('/')}/chat/completions";
            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
            request.Content = new StringContent(JsonSerializer.Serialize(new
            {
                model = settings.Model,
                messages = new[] { new { role = "user", content = "hi" } },
                max_tokens = 1,
                stream = false
            }), Encoding.UTF8, "application/json");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token);
            await response.Content.ReadAsStringAsync(timeout.Token);
        }
        catch { /* 预热失败静默忽略，真正的问题会在用户点翻译时暴露 */ }
    }

    private static void ThrowIfError(JsonElement root)
    {
        if (root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
            throw new InvalidOperationException("服务在生成过程中返回错误，请稍后重试。");
    }

    private static void ValidateFinishReason(JsonElement choice)
    {
        if (!choice.TryGetProperty("finish_reason", out var reason) || reason.ValueKind != JsonValueKind.String) return;
        var value = reason.GetString();
        if (value == "length")
            throw new InvalidOperationException("回复达到输出上限，尚未完成。可以提高最大输出后重试。");
        if (value != "stop")
            throw new InvalidOperationException("服务未正常完成文字回复，请重试或检查模型配置。");
    }
}
