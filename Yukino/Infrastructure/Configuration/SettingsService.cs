using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.IO;

namespace Yukino.Infrastructure.Configuration;

/// <summary>
/// 设置存取。配置文件用 DPAPI（当前用户作用域）加密后落盘，
/// 不保存明文 API Key。日志中严禁输出 Key 与消息正文。
/// </summary>
public class SettingsService : ISettingsService
{
    private readonly string _filePath;
    private readonly object _cacheLock = new();
    private AppSettings? _cached;

    public SettingsService(string? filePath = null)
    {
        _filePath = filePath ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "YukinoAI", "settings.dat");
    }

    public AppSettings Load()
    {
        lock (_cacheLock)
        {
            if (_cached != null) return Clone(_cached);
            try
            {
                if (!File.Exists(_filePath))
                    return _cached = AppSettings.Default();

                var encrypted = File.ReadAllBytes(_filePath);
                var plain = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
                var json = Encoding.UTF8.GetString(plain);
                _cached = JsonSerializer.Deserialize<AppSettings>(json) ?? AppSettings.Default();
                return Clone(_cached);
            }
            catch
            {
                // 损坏或解密失败：回退默认值，避免程序崩溃
                return AppSettings.Default();
            }
        }
    }

    public void Save(AppSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
        var plain = Encoding.UTF8.GetBytes(json);
        var encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);

        var dir = Path.GetDirectoryName(Path.GetFullPath(_filePath))!;
        Directory.CreateDirectory(dir);
        var temporaryPath = Path.Combine(dir, $"settings-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temporaryPath, encrypted);
            File.Move(temporaryPath, _filePath, overwrite: true);
            lock (_cacheLock)
                _cached = Clone(settings);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    private static AppSettings Clone(AppSettings s) => new()
    {
        ApiKey = s.ApiKey,
        BaseUrl = s.BaseUrl,
        Model = s.Model,
        Temperature = s.Temperature,
        MaxTokens = s.MaxTokens,
        ContextMessages = s.ContextMessages,
        EnableStreaming = s.EnableStreaming,
        Language = s.Language,
        TranslatorMode = s.TranslatorMode,
        EnableVoice = s.EnableVoice,
        VoiceBaseUrl = s.VoiceBaseUrl,
        VoicePythonPath = s.VoicePythonPath,
        VoiceServerDir = s.VoiceServerDir,
        PetFormId = s.PetFormId,
        AutoSwitchForm = s.AutoSwitchForm,
    };
}
