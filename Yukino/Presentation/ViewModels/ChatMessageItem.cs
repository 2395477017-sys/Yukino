using CommunityToolkit.Mvvm.ComponentModel;
using Yukino.Domain.Enums;

namespace Yukino.Presentation.ViewModels;

public partial class ChatMessageItem : ObservableObject
{
    public long Id { get; set; }
    public string Role { get; }
    [ObservableProperty] private string _content;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(StatusText))] private MessageStatus _status;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(StatusText))] private string _error = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(StatusText))] private bool _isGenerating;

    public string StatusText => Role == "User" ? "" : IsGenerating ? "生成中…" : Status switch
    {
        MessageStatus.Stopped => "停止しました。",
        MessageStatus.Failed => $"返信できませんでした。{Error}",
        _ => ""
    };

    public ChatMessageItem(string role, string content, long id = 0,
        MessageStatus status = MessageStatus.Completed, string error = "")
    {
        Role = role; _content = content; Id = id; _status = status; _error = error;
    }
}
