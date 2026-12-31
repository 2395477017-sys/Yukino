using CommunityToolkit.Mvvm.ComponentModel;
using Yukino.Infrastructure.Configuration;

namespace Yukino.Presentation.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsService _service;

    [ObservableProperty]
    private string _apiKey = "";

    [ObservableProperty]
    private string _baseUrl = "";

    [ObservableProperty]
    private string _model = "";

    [ObservableProperty]
    private double _temperature;

    [ObservableProperty]
    private int _maxTokens;

    [ObservableProperty]
    private int _contextMessages;

    [ObservableProperty]
    private bool _enableStreaming;

    [ObservableProperty]
    private string _language = "";

    [ObservableProperty]
    private bool _translatorMode;

    [ObservableProperty]
    private bool _enableVoice;

    [ObservableProperty]
    private string _voiceBaseUrl = "";

    public SettingsViewModel(ISettingsService service)
    {
        _service = service;
        Reload();
    }

    public void Reload()
    {
        var s = _service.Load();
        ApiKey = s.ApiKey;
        BaseUrl = s.BaseUrl;
        Model = s.Model;
        Temperature = s.Temperature;
        MaxTokens = s.MaxTokens;
        ContextMessages = s.ContextMessages;
        EnableStreaming = s.EnableStreaming;
        Language = s.Language;
        TranslatorMode = s.TranslatorMode;
        EnableVoice = s.EnableVoice;
        VoiceBaseUrl = s.VoiceBaseUrl;
    }

    /// <summary>将当前属性写回加密配置文件。</summary>
    public void Apply()
    {
        if (!Uri.TryCreate(BaseUrl.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) ||
            !string.IsNullOrEmpty(uri.UserInfo))
            throw new ArgumentException("API 地址必须是有效的 HTTP(S) 地址，不包含查询参数、片段或登录信息。");
        if (string.IsNullOrWhiteSpace(Model))
            throw new ArgumentException("请填写模型名称。");
        // 输入法误输入的中文（例如把按钮文字敲进了 Key 框）会存成合法字符串，
        // 但发请求时 Authorization 头只允许 ASCII，报错会被误判成网络故障。
        // 允许留空（用户可能只是改别的设置），填了就必须合法。
        if (!string.IsNullOrWhiteSpace(ApiKey) && !AppSettings.IsApiKeyTextValid(ApiKey))
            throw new ArgumentException("API Key 含有中文或全角字符，请切换英文输入法后重新粘贴。");
        if (!double.IsFinite(Temperature) || Temperature < 0 || Temperature > 2)
            throw new ArgumentException("Temperature 必须在 0 到 2 之间。");
        if (MaxTokens < 1)
            throw new ArgumentException("最大输出必须是正整数。");
        if (ContextMessages < 1 || ContextMessages > 1000)
            throw new ArgumentException("上下文消息数必须在 1 到 1000 之间。");
        if (!Uri.TryCreate(VoiceBaseUrl.Trim(), UriKind.Absolute, out var vUri) ||
            (vUri.Scheme != Uri.UriSchemeHttps && vUri.Scheme != Uri.UriSchemeHttp))
            throw new ArgumentException("语音服务地址必须是有效的 HTTP(S) 地址。");

        // 保留未在界面暴露的语音路径字段，避免保存时被清空。
        var previous = _service.Load();
        _service.Save(new AppSettings
        {
            ApiKey = ApiKey.Trim(),
            BaseUrl = BaseUrl.Trim().TrimEnd('/'),
            Model = Model.Trim(),
            Temperature = Temperature,
            MaxTokens = MaxTokens,
            ContextMessages = ContextMessages,
            EnableStreaming = EnableStreaming,
            Language = Language,
            TranslatorMode = TranslatorMode,
            EnableVoice = EnableVoice,
            VoiceBaseUrl = VoiceBaseUrl.Trim().TrimEnd('/'),
            VoicePythonPath = previous.VoicePythonPath,
            VoiceServerDir = previous.VoiceServerDir,
        });
    }
}
