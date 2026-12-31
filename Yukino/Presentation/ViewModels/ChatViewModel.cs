using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yukino.Core;
using Yukino.Core.ChatService;
using Yukino.Domain.Enums;
using Yukino.Infrastructure.Configuration;
using Yukino.Infrastructure.Voice;
using Yukino.Presentation.Views;

namespace Yukino.Presentation.ViewModels;

public partial class ChatViewModel : ObservableObject
{
    private readonly IChatService _chat;
    private readonly RelationshipService _relationship;
    private readonly ISettingsService _settings;
    private readonly SettingsViewModel _settingsViewModel;
    private readonly VoiceSynthesisService _voice;
    private readonly MediaPlayer _voicePlayer = new();
    private string? _lastVoicePath;
    private long _readingRevision;
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _voiceCts;
    [ObservableProperty] private string _inputText = "";
    [ObservableProperty] private bool _isGenerating;
    [ObservableProperty] private string _relationshipStatus = "";
    [ObservableProperty] private bool _hasMoreHistory;
    public bool IsLoadingHistory { get; private set; }
    public MessageStatus? LastOutcome { get; private set; }
    public event Action<bool>? GeneratingStateChanged;
    public bool IsReadingAloud { get; private set; }
    public event Action? ReadingStarted;
    public ObservableCollection<ChatMessageItem> Messages { get; } = new();

    public ChatViewModel(IChatService chat, RelationshipService relationship,
        ISettingsService settings, SettingsViewModel settingsViewModel,
        VoiceSynthesisService voice)
    {
        _chat = chat; _relationship = relationship; _settings = settings;
        _settingsViewModel = settingsViewModel; _voice = voice;
        _voicePlayer.MediaEnded += (_, _) => IsReadingAloud = false;
        _voicePlayer.MediaFailed += (_, _) => IsReadingAloud = false;
        var page = _chat.LoadHistory();
        foreach (var item in page.Messages)
            Messages.Add(new ChatMessageItem(item.Role.ToString(), item.Content, item.Id, item.Status, item.Error));
        HasMoreHistory = page.HasMore;
        UpdateRelationshipStatus();
    }

    [RelayCommand]
    private void LoadEarlierHistory()
    {
        if (!HasMoreHistory || Messages.Count == 0) return;
        IsLoadingHistory = true;
        try
        {
            var page = _chat.LoadHistory(Messages[0].Id);
            for (var i = page.Messages.Count - 1; i >= 0; i--)
            {
                var item = page.Messages[i];
                Messages.Insert(0, new ChatMessageItem(item.Role.ToString(), item.Content, item.Id, item.Status, item.Error));
            }
            HasMoreHistory = page.HasMore;
        }
        finally { IsLoadingHistory = false; }
    }

    [RelayCommand]
    private async Task Send()
    {
        if (IsGenerating || string.IsNullOrWhiteSpace(InputText)) return;
        // 翻译走云端 API，必须有合法 Key；缺失或误填中文时直接跳到设置。
        var prefs = _settings.Load();
        if (!prefs.IsApiKeyValid()) { OpenSettings(); return; }
        var readingRevision = ++_readingRevision;
        var userText = InputText.Trim();
        InputText = "";
        var userItem = new ChatMessageItem("User", userText);
        var assistantItem = new ChatMessageItem("Assistant", "") { IsGenerating = true };
        Messages.Add(userItem);
        Messages.Add(assistantItem);
        using var cts = new CancellationTokenSource();
        _cts = cts;
        IsGenerating = true;
        LastOutcome = null;
        var acceptTokens = true;
        var progress = new Progress<string>(token => { if (acceptTokens) assistantItem.Content += token; });
        try
        {
            GeneratingStateChanged?.Invoke(true);
            var result = await _chat.SendAsync(userText, cts.Token, progress);
            // Progress 回调可能仍在 UI 队列里，最终结果必须覆盖而不能重复追加。
            acceptTokens = false;
            userItem.Id = result.UserId;
            assistantItem.Id = result.AssistantId;
            assistantItem.Content = result.Content;
            assistantItem.Status = result.Status;
            assistantItem.Error = result.Error;
            LastOutcome = result.Status;
            if (result.Status == MessageStatus.Completed && readingRevision == _readingRevision)
                _ = SpeakAsync(result.Content, readingRevision);
        }
        catch (Exception ex)
        {
            assistantItem.Status = MessageStatus.Failed;
            assistantItem.Error = $"请求或历史保存失败：{ex.Message}";
            LastOutcome = MessageStatus.Failed;
        }
        finally
        {
            acceptTokens = false;
            assistantItem.IsGenerating = false;
            _cts = null;
            IsGenerating = false;
            GeneratingStateChanged?.Invoke(false);
            UpdateRelationshipStatus();
        }
    }

    [RelayCommand] private void Stop()
    {
        _cts?.Cancel();
        _voiceCts?.Cancel();
    }

    /// <summary>清空当前会话：停止生成、清掉界面消息与数据库历史。</summary>
    [RelayCommand]
    private void Clear()
    {
        ++_readingRevision;
        _cts?.Cancel();
        CancelVoice();
        Messages.Clear();
        _chat.ClearHistory();
        HasMoreHistory = false;
        LastOutcome = null;
    }

    public void CleanupVoice() => CancelVoice();

    private void CancelVoice()
    {
        var previousCts = _voiceCts;
        _voiceCts = null;
        previousCts?.Cancel();
        previousCts?.Dispose();
        try { _voicePlayer.Close(); } catch { }
        IsReadingAloud = false;
        if (_lastVoicePath != null)
        {
            DeleteSpeechFile(_lastVoicePath);
            _lastVoicePath = null;
        }
    }

    public void UpdateRelationshipStatus()
    {
        var state = _relationship.GetCurrent();
        RelationshipStatus = $"関係: {StageName(state.Stage)}";
    }
    private static string StageName(string stage) => stage switch
    {
        "A" => "初識", "B" => "熟悉", "C" => "信任", "D" => "親近", _ => stage
    };
    private void OpenSettings()
    {
        new SettingsWindow { DataContext = _settingsViewModel, Owner = System.Windows.Application.Current.MainWindow }.ShowDialog();
    }

    /// <summary>
    /// 把雪乃的日文回复合成为语音并播放；服务未就绪或关闭语音时静默降级为仅文字。
    /// </summary>
    private async Task SpeakAsync(string japanese, long readingRevision)
    {
        if (!_settings.Load().EnableVoice) return;
        if (string.IsNullOrWhiteSpace(japanese)) return;
        CancelVoice();
        var voiceCts = new CancellationTokenSource();
        _voiceCts = voiceCts;
        try
        {
            var path = await _voice.SynthesizeAsync(japanese, voiceCts.Token);
            if (string.IsNullOrEmpty(path)) return;
            // 合成期间可能已经开始下一次翻译或清空了会话。
            if (voiceCts.IsCancellationRequested || readingRevision != _readingRevision)
            {
                DeleteSpeechFile(path);
                return;
            }
            _voicePlayer.Close();
            // 释放并删除上一条临时语音，避免临时目录无限增长
            if (_lastVoicePath != null)
            {
                DeleteSpeechFile(_lastVoicePath);
                _lastVoicePath = null;
            }
            _voicePlayer.Open(new Uri(path));
            IsReadingAloud = true;
            ReadingStarted?.Invoke();
            _voicePlayer.Play();
            _lastVoicePath = path;
        }
        catch (OperationCanceledException)
        {
            if (readingRevision == _readingRevision) IsReadingAloud = false;
        }
        catch
        {
            if (readingRevision == _readingRevision) IsReadingAloud = false;
            // 语音失败不影响已显示的文本回复
        }
        finally
        {
            if (ReferenceEquals(_voiceCts, voiceCts))
                _voiceCts = null;
            voiceCts.Dispose();
        }
    }

    private static void DeleteSpeechFile(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

}
