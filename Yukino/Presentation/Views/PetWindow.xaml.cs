using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Yukino.Domain.Enums;
using Yukino.Infrastructure.Configuration;
using Yukino.Infrastructure.Voice;
using Yukino.Presentation.Pet;
using Yukino.Presentation.ViewModels;

namespace Yukino.Presentation.Views;

public partial class PetWindow : Window
{
    private static readonly (PetAnimation Animation, string Prefix, bool Required)[] AnimationSets =
    [
        (PetAnimation.Idle, "idle", true),
        (PetAnimation.Thinking, "thinking", true),
        (PetAnimation.Reading, "reading", true),
        (PetAnimation.Resting, "resting", true),
        (PetAnimation.Greet, "greet", false),
        (PetAnimation.HeadPat, "headpat", false),
        (PetAnimation.Happy, "happy", false),
        (PetAnimation.Walk, "walk", false)
    ];
    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();
    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeBounds Monitor, WorkArea;
        public uint Flags;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeBounds { public int Left, Top, Right, Bottom; }

    private readonly string _voices = Path.Combine(AppContext.BaseDirectory, "Assets", "Voice");
    private readonly string _formVoiceCache = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "YukinoAI", "FormVoiceCache");
    private VoiceSynthesisService? _voiceSynthesis;
    private VoiceServerLauncher? _voiceLauncher;
    private CancellationTokenSource? _ttsCts;
    private readonly CancellationTokenSource _prewarmCts = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Random _random = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly ScaleTransform _scale = new();
    private readonly RotateTransform _turn = new();
    private readonly TranslateTransform _shift = new();
    private readonly Dictionary<PetAnimation, BitmapSource[]> _frames = new();
    private bool _modelLoaded;
    private PetVoiceCatalog? _catalog;
    private ChatViewModel? _chat;
    private MediaPlayer? _player;
    private PetAction _action = PetAction.Idle;
    private double _started, _duration = double.PositiveInfinity, _speechUntil;
    private double _hoverSince = -1, _lastSeen = -1, _lastObserve = -90000;
    private double _nextAmbient, _nextIdleMutter, _startupAt = 850, _speakAt, _walkFrom, _walkTo;
    private double _focusEndsAt = -1;
    private int _focusDisplaySeconds = -1;
    private double _nextFocusTurnPage;
    private double _singleAt = -1;
    private Point _press, _previous;
    private int _seed, _streak, _sector = -1;
    private bool _pressed, _dragged, _head, _speaking, _voiceEnabled = true;
    private PetVoiceLine? _pendingVoice;
    private PetAnimation _lastAnimation = PetAnimation.Idle;
    private BitmapSource? _transitionFrom;
    private double _transitionStart = -1000;
    private const double TransitionMs = 300;
    private const double AmbientSwitchMs = 15000;
    private static readonly PetAction[] AmbientActions = [PetAction.Idle, PetAction.Sigh, PetAction.ReadBook, PetAction.TeaBreak];
    private static readonly (string Id, string Label)[] PetForms =
    [
        ("default", "默认 · 冬服西装"),
        ("summer_uniform", "夏季校服"),
        ("winter_shirt", "冬季白衬衫"),
        ("sweater_vest", "浅蓝针织背心"),
        ("twintail_dress", "双马尾连衣裙"),
        ("apron", "烹饪围裙"),
        ("burgundy_knit", "酒红针织裙"),
        ("orange_tshirt", "高马尾橘色T恤"),
        ("tuxedo", "高马尾燕尾服"),
        ("beret_date", "白色贝雷帽约会服"),
    ];
    private string _currentFormId = "default";
    private bool _autoSwitchForm = true;
    private DateTime _lastAutoFormDate = DateTime.MinValue;
    private ISettingsService? _settingsService;

    public PetWindow()
    {
        InitializeComponent();
        var transforms = new TransformGroup();
        transforms.Children.Add(_scale);
        transforms.Children.Add(_turn);
        transforms.Children.Add(_shift);
        PetVisual.RenderTransformOrigin = new Point(.5, .976);
        PetVisual.RenderTransform = transforms;
        Loaded += OnLoaded;
        Closed += OnClosed;
        LostMouseCapture += (_, _) => { if (_pressed) EndPress(false); };
        _timer.Tick += (_, _) => Tick();
    }

    private double Now => _clock.Elapsed.TotalMilliseconds;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (Application.Current is App app && app.Services is not null)
        {
            _settingsService = app.Services.GetService<ISettingsService>();
            _voiceSynthesis = app.Services.GetService<VoiceSynthesisService>();
            _voiceLauncher = app.Services.GetService<VoiceServerLauncher>();
            _chat = app.Services.GetRequiredService<ChatViewModel>();
            _chat.GeneratingStateChanged += ChatChanged;
            _chat.ReadingStarted += EndSpeech;
        }
        var settings = _settingsService?.Load();
        _autoSwitchForm = settings?.AutoSwitchForm ?? true;
        _lastAutoFormDate = DateTime.Today;
        var initialForm = _autoSwitchForm
            ? ResolveScheduledForm(DateTime.Now)
            : (settings?.PetFormId ?? "default");
        if (!TryLoadForm(initialForm, showErrorIfMissing: false))
            TryLoadForm("default", showErrorIfMissing: true);
        RefreshFormMenu();
        _catalog = new PetVoiceCatalog(_voices, _random);
        var bounds = SystemParameters.WorkArea;
        Left = bounds.Right - Width - 40;
        Top = bounds.Bottom - Height - 36;
        ScheduleAmbient();
        ScheduleIdleMutter();
        _clock.Restart();
        _timer.Start();
        Draw(0);
        _ = PrewarmFormVoicesAsync(_prewarmCts.Token);
    }

    private static string GetFormDirectory(string formId) =>
        string.Equals(formId, "default", StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(AppContext.BaseDirectory, "Assets", "PetModel")
            : Path.Combine(AppContext.BaseDirectory, "Assets", "PetModel", "Forms", formId);

    private static bool IsFormAvailable(string formId) =>
        File.Exists(Path.Combine(GetFormDirectory(formId), "frame-idle-00.png"));

    private bool TryLoadForm(string formId, bool showErrorIfMissing)
    {
        var modelDir = GetFormDirectory(formId);
        if (!File.Exists(Path.Combine(modelDir, "frame-idle-00.png")))
        {
            if (showErrorIfMissing)
            {
                SpeechText.Text = $"未找到形态素材：{formId}";
                SpeechBubble.Visibility = Visibility.Visible;
            }
            return false;
        }
        try
        {
            var loaded = new Dictionary<PetAnimation, BitmapSource[]>();
            foreach (var (animation, prefix, required) in AnimationSets)
            {
                var firstPath = Path.Combine(modelDir, $"frame-{prefix}-00.png");
                if (!File.Exists(firstPath))
                {
                    if (required && animation == PetAnimation.Idle)
                        throw new FileNotFoundException($"缺少待机帧：{firstPath}");
                    continue;
                }
                var frames = new BitmapSource[PetChoreography.FrameCount];
                for (int i = 0; i < frames.Length; i++)
                {
                    var framePath = Path.Combine(modelDir, $"frame-{prefix}-{i:D2}.png");
                    using var file = File.OpenRead(framePath);
                    var bitmap = BitmapFrame.Create(file, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    if (bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
                        throw new InvalidDataException($"帧图像无效：{Path.GetFileName(framePath)}");
                    bitmap.Freeze();
                    frames[i] = bitmap;
                }
                loaded[animation] = frames;
            }
            _frames.Clear();
            foreach (var kv in loaded) _frames[kv.Key] = kv.Value;
            _currentFormId = formId;
            _modelLoaded = true;
            _transitionFrom = null;
            PetImageBack.Opacity = 0;
            PetImageBack.Source = null;
            return true;
        }
        catch (Exception ex)
        {
            if (showErrorIfMissing)
            {
                SpeechText.Text = $"无法加载桌宠模型：{ex.Message}";
                SpeechBubble.Visibility = Visibility.Visible;
            }
            return false;
        }
    }
    private static string ResolveScheduledForm(DateTime now)
    {
        // 双休日：白色贝雷帽约会服（周六）与双马尾连衣裙（周日）轮换
        if (now.DayOfWeek == DayOfWeek.Saturday)
            return IsFormAvailable("beret_date") ? "beret_date" : "default";
        if (now.DayOfWeek == DayOfWeek.Sunday)
            return IsFormAvailable("twintail_dress") ? "twintail_dress" : "default";

        // 工作日：夏季（5~9 月）穿夏季校服，其余月份（秋冬春）穿冬服西装
        if (now.Month is >= 5 and <= 9)
            return IsFormAvailable("summer_uniform") ? "summer_uniform" : "default";
        return "default";
    }

    private void SaveFormSettings()
    {
        if (_settingsService is null) return;
        try
        {
            var s = _settingsService.Load();
            s.PetFormId = _currentFormId;
            s.AutoSwitchForm = _autoSwitchForm;
            _settingsService.Save(s);
        }
        catch { /* ignore DPAPI errors in restricted environments */ }
    }

    private void RefreshFormMenu()
    {
        FormMenu.Items.Clear();
        var autoItem = new MenuItem
        {
            Header = "按时间自动换装",
            IsCheckable = true,
            IsChecked = _autoSwitchForm
        };
        autoItem.Click += MenuItem_ToggleAutoForm_Click;
        FormMenu.Items.Add(autoItem);
        FormMenu.Items.Add(new Separator());

        foreach (var (id, label) in PetForms)
        {
            var available = IsFormAvailable(id);
            var item = new MenuItem
            {
                Header = available ? label : $"{label}（未导入）",
                Tag = id,
                IsCheckable = true,
                IsChecked = string.Equals(_currentFormId, id, StringComparison.OrdinalIgnoreCase),
                IsEnabled = available
            };
            item.Click += MenuItem_SwitchForm_Click;
            FormMenu.Items.Add(item);
        }
    }

    private void FormMenu_SubmenuOpened(object sender, RoutedEventArgs e) => RefreshFormMenu();

    private void MenuItem_ToggleAutoForm_Click(object sender, RoutedEventArgs e)
    {
        _autoSwitchForm = !_autoSwitchForm;
        _lastAutoFormDate = DateTime.Today;
        if (_autoSwitchForm)
        {
            var target = ResolveScheduledForm(DateTime.Now);
            if (!string.Equals(target, _currentFormId, StringComparison.OrdinalIgnoreCase) &&
                TryLoadForm(target, showErrorIfMissing: false))
            {
                Play(PetAction.Greet, _catalog?.PickFormLine(_currentFormId));
            }
        }
        SaveFormSettings();
        RefreshFormMenu();
        Draw(Now);
    }

    private void MenuItem_SwitchForm_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string formId }) return;
        if (TryLoadForm(formId, showErrorIfMissing: true))
        {
            _autoSwitchForm = false;
            SaveFormSettings();
            RefreshFormMenu();
            Play(PetAction.Greet, _catalog?.PickFormLine(formId));
        }
    }
    private void Draw(double now)
    {
        if (!_modelLoaded) return;
        var elapsed = Math.Max(0, now - _started);
        var pose = PetChoreography.PoseAt(_action, elapsed, _duration, _sector, _seed);
        if (!_frames.TryGetValue(pose.Animation, out var frames))
            frames = _frames[PetAnimation.Idle];

        // 仅在切换不同动作序列时做短暂柔化过渡，序列内部播放清晰原帧，不产生重影。
        if (pose.Animation != _lastAnimation)
        {
            _transitionFrom = PetImage.Source as BitmapSource ?? frames[0];
            _transitionStart = now;
            _lastAnimation = pose.Animation;
        }

        var target = frames[Math.Clamp(pose.FrameIndex, 0, frames.Length - 1)];
        double transitionProgress = Math.Clamp((now - _transitionStart) / 180.0, 0, 1);
        if (_transitionFrom is not null && transitionProgress < 1)
        {
            if (!ReferenceEquals(PetImageBack.Source, _transitionFrom)) PetImageBack.Source = _transitionFrom;
            if (!ReferenceEquals(PetImage.Source, target)) PetImage.Source = target;
            double eased = transitionProgress * transitionProgress * (3 - 2 * transitionProgress);
            PetImageBack.Opacity = 1 - eased;
            PetImage.Opacity = eased;
        }
        else
        {
            _transitionFrom = null;
            if (!ReferenceEquals(PetImage.Source, target)) PetImage.Source = target;
            PetImageBack.Opacity = 0;
            PetImage.Opacity = 1;
        }
        _scale.ScaleX = pose.ScaleX;
        _scale.ScaleY = pose.ScaleY;
        _shift.X = pose.OffsetX;
        _shift.Y = pose.OffsetY;
    }
    private void Tick()
    {
        if (!_modelLoaded) return;
        double now = Now;
        if (_startupAt >= 0 && now >= _startupAt)
        {
            _startupAt = -1;
            Play(PetAction.Greet, _catalog?.PickGreeting(DateTime.Now.Hour));
        }
        if (_singleAt >= 0 && now >= _singleAt)
        {
            _singleAt = -1;
            Play(_head ? PetAction.HeadPat : PetAction.Greet);
        }
        if (_pendingVoice is not null && now >= _speakAt)
        {
            var line = _pendingVoice;
            _pendingVoice = null;
            Speak(line);
        }
        if (_speaking && now >= _speechUntil) EndSpeech();
        if (_action is PetAction.WalkLeft or PetAction.WalkRight)
        {
            var t = Math.Clamp((now - _started) / _duration, 0, 1);
            Left = _walkFrom + (_walkTo - _walkFrom) * t;
        }
        if (now - _started >= _duration && !_speaking && _pendingVoice is null)
        {
            var resting = _focusEndsAt >= 0 ? PetAction.ReadBook :
                _chat?.IsGenerating == true ? PetAction.Think : PetAction.Idle;
            Start(resting, double.PositiveInfinity);
            if (resting == PetAction.Idle) ScheduleAmbient();
        }
        if (_autoSwitchForm && DateTime.Today != _lastAutoFormDate)
        {
            _lastAutoFormDate = DateTime.Today;
            var scheduled = ResolveScheduledForm(DateTime.Now);
            if (!string.Equals(scheduled, _currentFormId, StringComparison.OrdinalIgnoreCase) &&
                TryLoadForm(scheduled, showErrorIfMissing: false))
            {
                RefreshFormMenu();
                Play(PetAction.Greet, _catalog?.PickFormLine(_currentFormId));
            }
        }
        if (_focusEndsAt >= 0) UpdateFocus(now);
        if (_focusEndsAt < 0 && IsAmbientAction(_action) && !_pressed && PetImage.ContextMenu?.IsOpen != true)
        {
            ObservePointer(now);
            if (!_speaking && _pendingVoice is null)
            {
                if (_chat?.IsReadingAloud != true && now >= _nextIdleMutter)
                {
                    ScheduleIdleMutter();
                    Play(PetAction.Mutter);
                }
                else if (now >= _nextAmbient)
                {
                    PlayAmbient();
                }
            }
        }
        Draw(now);
    }

    private void ObservePointer(double now)
    {
        var p = Mouse.GetPosition(PetImage);
        var w = PetImage.ActualWidth;
        var h = PetImage.ActualHeight;
        if (w <= 0 || h <= 0) return;
        var dx = p.X - w * .5; var dy = p.Y - h * .32;
        if (Math.Abs(dx) > w * 1.35 || Math.Abs(dy) > h * 1.25)
        {
            _hoverSince = -1;
            _sector = -1;
            return;
        }
        if (_hoverSince < 0)
        {
            _hoverSince = now;
            if (_lastSeen >= 0 && now - _lastSeen > 300000) Play(PetAction.Wake);
        }
        _lastSeen = now;
        if (now - _hoverSince < 180) return;
        _sector = Math.Abs(dx) + Math.Abs(dy) < 12 ? -1 :
            ((int)Math.Round(Math.Atan2(dx, -dy) * 8 / Math.PI) + 16) % 16;
        if (_action == PetAction.Idle && now - _hoverSince > 2200 && now - _lastObserve > 90000 && IsMouseOver)
        {
            _lastObserve = now;
            Play(PetAction.Observe);
        }
    }

    private void Start(PetAction action, double ms)
    {
        _started = Now;
        _action = action;
        _duration = ms;
        _seed = _random.Next();
    }

    private void Play(PetAction action, PetVoiceLine? chosen = null, bool silent = false)
    {
        _startupAt = -1;
        _singleAt = -1;
        EndSpeech();
        var line = silent ? null : chosen ?? _catalog?.Pick(action, _currentFormId);
        var lead = action == PetAction.Surprise ? 55 : 150;
        var duration = Math.Max(action is PetAction.WalkLeft or PetAction.WalkRight ? 3200 : 1800,
            lead + (line?.DurationMs ?? 650) + 310);
        if (action == PetAction.Greet || action == PetAction.Wake) duration = Math.Max(duration, 2200);
        if (action == PetAction.HeadPat) duration = Math.Max(duration, 2600);
        if (action == PetAction.Happy || action == PetAction.Done) duration = Math.Max(duration, 2400);
        if (action == PetAction.ReadBook) duration = Math.Max(duration, 13000);
        if (action == PetAction.TeaBreak) duration = Math.Max(duration, 5600);
        if (action == PetAction.Sigh) duration = Math.Max(duration, 2400);
        if (action == PetAction.HairTuck) duration = Math.Max(duration, 2600);
        if (action == PetAction.LookAway) duration = Math.Max(duration, 2900);
        if (action == PetAction.TurnPage) duration = Math.Max(duration, 3200);
        if (action == PetAction.Pondering) duration = Math.Max(duration, 3600);
        if (action == PetAction.Dozing) duration = Math.Max(duration, 4200);
        Start(action, action is PetAction.Think or PetAction.DragLeft or PetAction.DragRight ? double.PositiveInfinity : duration);
        _pendingVoice = line;
        _speakAt = Now + lead;
        ScheduleAmbient();
        ScheduleIdleMutter();
        Draw(Now);
    }

    private void Speak(PetVoiceLine line)
    {
        SpeechText.Text = line.Text;
        FocusBadge.Visibility = Visibility.Collapsed;
        SpeechBubble.Visibility = Visibility.Visible;
        _speaking = true;

        var audioPath = ResolveVoiceAudioPath(line.File);
        _speechUntil = Now + line.DurationMs + (audioPath is not null && _voiceEnabled ? 1500 : 300);
        if (!_voiceEnabled || _chat?.IsReadingAloud == true) return;

        if (audioPath is not null)
        {
            PlayAudioFile(audioPath, line.DurationMs);
            return;
        }

        if (_voiceSynthesis is null || string.IsNullOrWhiteSpace(line.Text) || string.IsNullOrWhiteSpace(line.File))
            return;

        // 首次播放某句形态专属台词时，调用本地 GPT-SoVITS 合成并持久化缓存，之后即可秒播。
        _speechUntil = Now + Math.Max(line.DurationMs, 15000);
        var cts = new CancellationTokenSource();
        _ttsCts = cts;
        _ = SynthesizeAndPlayFormVoiceAsync(line, cts.Token);
    }

    private string? ResolveVoiceAudioPath(string file)
    {
        if (string.IsNullOrWhiteSpace(file)) return null;
        var builtIn = Path.Combine(_voices, file);
        if (File.Exists(builtIn)) return builtIn;
        var cached = Path.Combine(_formVoiceCache, file);
        return File.Exists(cached) ? cached : null;
    }

    private void PlayAudioFile(string audioPath, int fallbackDurationMs)
    {
        var previous = _player;
        _player = null;
        previous?.Close();

        var player = new MediaPlayer { Volume = .78 };
        _player = player;
        player.MediaOpened += (_, _) =>
        {
            if (!ReferenceEquals(_player, player)) return;
            var actualMs = player.NaturalDuration.HasTimeSpan
                ? Math.Max(800, (int)player.NaturalDuration.TimeSpan.TotalMilliseconds)
                : fallbackDurationMs;
            _speechUntil = Now + actualMs + 600;
            if (double.IsFinite(_duration))
                _duration = Math.Max(_duration, Now - _started + actualMs + 270);
        };
        player.MediaEnded += (_, _) =>
        {
            if (ReferenceEquals(_player, player)) EndSpeech();
        };
        player.MediaFailed += (_, _) =>
        {
            if (ReferenceEquals(_player, player)) _speechUntil = Now + Math.Clamp(fallbackDurationMs, 1000, 3500);
        };
        player.Open(new Uri(audioPath));
        player.Play();
    }
    private async Task PrewarmFormVoicesAsync(CancellationToken ct)
    {
        if (_voiceSynthesis is null || _catalog is null) return;
        try
        {
            if (_voiceLauncher is not null && !_voiceLauncher.IsRunning())
            {
                var ready = await _voiceLauncher.EnsureRunningAsync(ct);
                if (!ready || ct.IsCancellationRequested) return;
            }
            Directory.CreateDirectory(_formVoiceCache);
            foreach (var line in _catalog.GetAllFormLines(_currentFormId))
            {
                if (ct.IsCancellationRequested) return;
                if (string.IsNullOrWhiteSpace(line.File)) continue;
                var cachePath = Path.Combine(_formVoiceCache, line.File);
                if (File.Exists(cachePath)) continue;

                var tempWav = await _voiceSynthesis.SynthesizeAsync(line.Text, ct);
                if (string.IsNullOrEmpty(tempWav) || !File.Exists(tempWav)) continue;
                SaveCachedWav(tempWav, cachePath);
            }
        }
        catch { /* 后台预合成失败时静默忽略 */ }
    }

    private static void SaveCachedWav(string tempWav, string cachePath)
    {
        try
        {
            File.Move(tempWav, cachePath, overwrite: true);
        }
        catch
        {
            try
            {
                File.Copy(tempWav, cachePath, overwrite: true);
                File.Delete(tempWav);
            }
            catch { }
        }
    }

    private async Task SynthesizeAndPlayFormVoiceAsync(PetVoiceLine line, CancellationToken playCt)
    {
        if (_voiceSynthesis is null) return;
        try
        {
            if (_voiceLauncher is not null && !_voiceLauncher.IsRunning())
            {
                var ready = await _voiceLauncher.EnsureRunningAsync(_prewarmCts.Token);
                if (!ready) return;
            }

            // 用窗口级 token 保证即使气泡先关闭也能把合成结果写入缓存，下次即可秒播。
            var tempWav = await _voiceSynthesis.SynthesizeAsync(line.Text, _prewarmCts.Token);
            if (string.IsNullOrEmpty(tempWav) || !File.Exists(tempWav)) return;

            Directory.CreateDirectory(_formVoiceCache);
            var cachePath = Path.Combine(_formVoiceCache, line.File);
            SaveCachedWav(tempWav, cachePath);

            if (playCt.IsCancellationRequested || !_speaking || !_voiceEnabled || _chat?.IsReadingAloud == true)
                return;

            PlayAudioFile(cachePath, line.DurationMs);
        }
        catch
        {
            // 语音服务尚未就绪或已取消时静默降级为仅文字气泡
        }
    }

    private void EndSpeech()
    {
        _pendingVoice = null;
        var cts = _ttsCts;
        _ttsCts = null;
        try { cts?.Cancel(); cts?.Dispose(); } catch { }
        var previous = _player;
        _player = null;
        previous?.Close();
        _speaking = false;
        SpeechBubble.Visibility = Visibility.Collapsed;
        FocusBadge.Visibility = _focusEndsAt >= 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    private static bool IsAmbientAction(PetAction action) =>
        action is PetAction.Idle or PetAction.Observe or PetAction.Sigh or PetAction.ReadBook or PetAction.TeaBreak;

    private void ScheduleAmbient() => _nextAmbient = Now + AmbientSwitchMs;

    private void ScheduleIdleMutter() => _nextIdleMutter = Now + _random.Next(180000, 300000);

    private void ScheduleFocusTurnPage() => _nextFocusTurnPage = Now + _random.Next(38000, 68000);

    private void PlayAmbient()
    {
        var candidates = AmbientActions.Where(a => a != _action).ToArray();
        var next = candidates[_random.Next(candidates.Length)];
        Start(next, double.PositiveInfinity);
        ScheduleAmbient();
        Draw(Now);
    }

    private void ChatChanged(bool generating)
    {
        Play(generating ? PetAction.Think : _chat?.LastOutcome switch
        {
            MessageStatus.Completed => PetAction.Done,
            MessageStatus.Stopped => PetAction.Stopped,
            _ => PetAction.Failed
        });
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _press = _previous = PointToScreen(e.GetPosition(this));
        _startupAt = -1;
        _singleAt = -1;
        _streak = e.ClickCount;
        _pressed = true;
        _dragged = false;
        CaptureMouse();
    }

    private void Window_MouseMove(object sender, MouseEventArgs e)
    {
        if (_pressed && e.LeftButton == MouseButtonState.Pressed)
            DragTo(PointToScreen(e.GetPosition(this)));
    }

    private void DragTo(Point point)
    {
        var distance = point - _press;
        var dpi = VisualTreeHelper.GetDpi(this);
        if (!_dragged && Math.Abs(distance.X) / dpi.DpiScaleX < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(distance.Y) / dpi.DpiScaleY < SystemParameters.MinimumVerticalDragDistance) return;
        var delta = point - _previous;
        var direction = delta.X >= 0 ? PetAction.DragRight : PetAction.DragLeft;
        if (!_dragged)
        {
            _dragged = true;
            _streak = 0;
            Play(direction);
        }
        else if (Math.Abs(delta.X) / dpi.DpiScaleX >= 3 && direction != _action)
            _action = direction;
        Left += delta.X / dpi.DpiScaleX;
        Top += delta.Y / dpi.DpiScaleY;
        _previous = point;
    }

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_pressed) return;
        var p = e.GetPosition(PetImage);
        var wasDrag = _dragged;
        EndPress(true);
        if (wasDrag) { Play(PetAction.Land); return; }
        var now = Now;
        _head = p.Y > 0 && p.Y < PetImage.ActualHeight * .48 && Math.Abs(p.X - PetImage.ActualWidth / 2) < PetImage.ActualWidth * .35;
        if (_streak >= 3) Play(PetAction.Annoyed);
        else if (_streak == 2) Play(PetAction.Surprise);
        else _singleAt = now + GetDoubleClickTime();
    }

    private void EndPress(bool released)
    {
        _pressed = false;
        ReleaseMouseCapture();
        if (!released && _dragged) Play(PetAction.Land);
        _dragged = false;
    }

    private void Window_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _singleAt = -1;
        if (PetImage.ContextMenu is { } menu) menu.IsOpen = true;
    }
    private void MenuItem_Greet_Click(object sender, RoutedEventArgs e) => Play(PetAction.Greet);
    private void MenuItem_Head_Click(object sender, RoutedEventArgs e) => Play(PetAction.HeadPat);
    private void MenuItem_Happy_Click(object sender, RoutedEventArgs e) => Play(PetAction.Happy);
    private void MenuItem_StartFocus_Click(object sender, RoutedEventArgs e)
    {
        if (_focusEndsAt >= 0 || sender is not MenuItem { Tag: string tag } || !int.TryParse(tag, out var minutes)) return;
        _startupAt = _singleAt = -1;
        _focusEndsAt = Now + TimeSpan.FromMinutes(minutes).TotalMilliseconds;
        FocusFive.IsEnabled = FocusTwentyFive.IsEnabled = false;
        FocusCancel.IsEnabled = true;
        EndSpeech();
        ScheduleFocusTurnPage();
        Start(PetAction.ReadBook, double.PositiveInfinity);
        UpdateFocus(Now);
        Draw(Now);
    }

    private void UpdateFocus(double now)
    {
        var remaining = Math.Max(0, (int)Math.Ceiling((_focusEndsAt - now) / 1000));
        if (remaining != _focusDisplaySeconds)
        {
            _focusDisplaySeconds = remaining;
            FocusText.Text = $"专注 {remaining / 60:00}:{remaining % 60:00}";
        }
        // 专注阅读期间偶尔自然翻页，保持静谧中的陪伴感。
        if (remaining > 5 && !_pressed && _singleAt < 0 && _chat?.IsReadingAloud != true &&
            _action == PetAction.ReadBook && double.IsPositiveInfinity(_duration) && now >= _nextFocusTurnPage)
        {
            ScheduleFocusTurnPage();
            Start(PetAction.TurnPage, 3200);
            return;
        }
        // 到点时若正在拖动、朗读或回应手势，等这次互动结束再提醒一次。
        if (remaining == 0 && !_pressed && _singleAt < 0 && _chat?.IsReadingAloud != true &&
            _action == PetAction.ReadBook && double.IsPositiveInfinity(_duration))
        {
            ResetFocus();
            Play(PetAction.FocusDone);
        }
    }

    private void ResetFocus()
    {
        _focusEndsAt = _focusDisplaySeconds = -1;
        FocusFive.IsEnabled = FocusTwentyFive.IsEnabled = true;
        FocusCancel.IsEnabled = false;
        FocusBadge.Visibility = Visibility.Collapsed;
        ScheduleAmbient();
    }

    private void MenuItem_CancelFocus_Click(object sender, RoutedEventArgs e)
    {
        if (_focusEndsAt < 0) return;
        ResetFocus();
        if (_action == PetAction.ReadBook && double.IsPositiveInfinity(_duration))
        {
            Start(_chat?.IsGenerating == true ? PetAction.Think : PetAction.Idle, double.PositiveInfinity);
            Draw(Now);
        }
    }
    private void MenuItem_Walk_Click(object sender, RoutedEventArgs e)
    {
        var minimum = SystemParameters.WorkArea.Left;
        var maximum = SystemParameters.WorkArea.Right - ActualWidth;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        var monitor = MonitorFromWindow(new WindowInteropHelper(this).Handle, 2); // nearest monitor
        if (GetMonitorInfo(monitor, ref info))
        {
            var origin = PointToScreen(new Point(0, 0));
            var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            minimum = Left + (info.WorkArea.Left - origin.X) / dpi;
            maximum = Left + (info.WorkArea.Right - origin.X) / dpi - ActualWidth;
        }
        maximum = Math.Max(minimum, maximum);
        var goRight = Left - minimum < 140 || (maximum - Left >= 140 && _random.Next(2) == 0);
        var stepDistance = _random.Next(125, 185);
        _walkFrom = Left;
        _walkTo = Math.Clamp(Left + (goRight ? stepDistance : -stepDistance), minimum, maximum);
        Play(goRight ? PetAction.WalkRight : PetAction.WalkLeft);
    }
    private void MenuItem_Voice_Click(object sender, RoutedEventArgs e)
    {
        _voiceEnabled = ((MenuItem)sender).IsChecked;
        if (!_voiceEnabled && _player is not null)
        {
            var player = _player;
            _player = null;
            player.Close();
        }
    }
    private void MenuItem_Exit_Click(object sender, RoutedEventArgs e) => Application.Current.Shutdown();
    private void MenuItem_Chat_Click(object sender, RoutedEventArgs e)
    {
        var existing = Application.Current.Windows.OfType<ChatWindow>().FirstOrDefault();
        if (existing is not null)
        {
            existing.Activate();
            return;
        }
        var app = (App)Application.Current;
        new ChatWindow { Owner = this, DataContext = app.Services.GetRequiredService<ChatViewModel>() }.Show();
    }
    private void OnClosed(object? sender, EventArgs e)
    {
        _timer.Stop();
        try { _prewarmCts.Cancel(); _prewarmCts.Dispose(); } catch { }
        if (_chat is not null)
        {
            _chat.GeneratingStateChanged -= ChatChanged;
            _chat.ReadingStarted -= EndSpeech;
        }
        EndSpeech();
    }
}
