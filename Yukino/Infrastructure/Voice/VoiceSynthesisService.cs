using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Yukino.Infrastructure.Configuration;

namespace Yukino.Infrastructure.Voice;

/// <summary>
/// 调用本地 GPT-SoVITS 语音服务，把日文文本合成为雪乃声线的 WAV。
/// 返回临时 wav 文件路径；失败（服务未就绪 / 网络错误）时返回 null，由调用方静默降级为仅文字。
/// </summary>
public class VoiceSynthesisService
{
    private static readonly HttpClient HttpClient = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly ISettingsService _settings;

    // 参考音频对应的参考文本（来自雪乃模型 README）。
    private const string RefText = "そ、そうね。今のうちに少しでも慣れておかないと。";

    public VoiceSynthesisService(ISettingsService settings)
    {
        _settings = settings;
    }

    public async Task<string?> SynthesizeAsync(string japanese, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(japanese))
            return null;

        try
        {
            var refWav = ResolveRefWav();
            if (string.IsNullOrEmpty(refWav))
                return null;

            var baseUrl = _settings.Load().VoiceBaseUrl.TrimEnd('/');
            var text = WebUtility.UrlEncode(japanese);
            var prompt = WebUtility.UrlEncode(RefText);
            var refArg = WebUtility.UrlEncode(refWav);

            // 按句末标点切换韵律：问号=疑问（语调起伏更大）、叹号=惊讶（更快更跳）。
            // 参考音频保持不变，音色不会跳脱成另一个人。
            var tone = ResolveTone(japanese);

            var url = $"{baseUrl}/tts?text={text}&text_lang=ja&ref_audio_path={refArg}"
                      + $"&prompt_text={prompt}&prompt_lang=ja&text_split_method=cut0"
                      + $"&speed_factor={F(tone.Speed)}&temperature={F(tone.Temperature)}&top_p={F(tone.TopP)}";

            using var response = await HttpClient.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode)
                return null;

            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length < 1024) // 过小的返回视为异常（如错误页）
                return null;

            var path = Path.Combine(Path.GetTempPath(), $"yukino_tts_{Guid.NewGuid():N}.wav");
            await File.WriteAllBytesAsync(path, bytes, ct);
            return path;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 由句末标点推导语气参数。temperature / top_p 越高韵律越跳，speed_factor 控制语速。
    /// 数值经实听调整过：参数再往极端推会出现发音发飘、尾音断裂。
    /// </summary>
    private static (double Temperature, double TopP, double Speed) ResolveTone(string japanese)
    {
        // 译文句末常带收尾符号（「……？」『……！』…），真正的语气标点不在最后一位，先跳过。
        var tail = japanese.TrimEnd();
        var i = tail.Length - 1;
        while (i >= 0 && IsClosingMark(tail[i])) i--;
        if (i < 0) return (1.00, 1.00, 1.00);

        var end = tail[i];
        if (end == '？' || end == '?') return (1.15, 0.90, 1.02); // 疑问：起伏更大、略快
        if (end == '！' || end == '!') return (1.30, 0.85, 1.06); // 惊讶：更跳更急
        if (end == '…' || end == '‥') return (0.95, 0.95, 0.94); // 迟疑：更平更慢
        return (1.00, 1.00, 1.00);
    }

    // 只跳过纯收尾符号，不跳过「。」「、」——它们是陈述语气本身。
    private static bool IsClosingMark(char c) =>
        c is '」' or '』' or '）' or ')' or '】' or '＞' or '”' or '’' or '"' or '\'' or ' ';

    // 小数点必须用不变文化，中文系统下会输出「1,15」，服务端解析直接失败。
    private static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string? ResolveRefWav()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir != null; i++)
        {
            var candidate = Path.Combine(
                dir.FullName, "voice", "yukino_model", "yukino_v2_GPT-SoVITS", "ref", "yukino_v2_ref.wav");
            if (File.Exists(candidate))
                return Path.GetFullPath(candidate);
            dir = dir.Parent;
        }
        return null;
    }
}
