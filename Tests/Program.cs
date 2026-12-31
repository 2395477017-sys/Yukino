using System.Collections;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Yukino.Core;
using Yukino.Core.ChatService;
using Yukino.Domain.Enums;
using Yukino.Domain.Models;
using Yukino.Infrastructure.AI;
using Yukino.Infrastructure.Configuration;
using Yukino.Infrastructure.Database;
using Yukino.Presentation.Pet;
using Yukino.Presentation.ViewModels;
using Yukino.Presentation.Views;
using ChatService = Yukino.Core.ChatService.ChatService;

internal static class Program
{
    private static string _root = "";
    private static int _failures;
    private static int _skipped;
    private const string StreamHello = "data: {\"choices\":[{\"delta\":{\"content\":\"hello\"},\"finish_reason\":null}]}\n\ndata: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n";
    private const string JsonHello = "{\"choices\":[{\"message\":{\"content\":\"hello\"},\"finish_reason\":\"stop\"}]}";
    private const string Partial = "data: {\"choices\":[{\"delta\":{\"content\":\"partial\"}}]}\n\n";

    [STAThread]
    public static int Main(string[] args)
    {
        _root = args.Length > 0 ? Path.GetFullPath(args[0]) : Path.Combine(AppContext.BaseDirectory, "test-data", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try { await RunAll(); }
            catch (Exception ex) { Console.WriteLine("FATAL " + ex); _failures++; }
            finally { app.Shutdown(_failures == 0 ? 0 : 1); }
        };
        app.Run();
        return _failures == 0 ? 0 : 1;
    }

    private static async Task RunAll()
    {
        var tests = new (string, Func<Task>)[]
        {
            ("encrypted settings round-trip and model-only save", SettingsRoundTrip),
            ("settings validation and unsaved changes reset", SettingsValidation),
            ("settings window restores existing password", SettingsWindowRestoresKey),
            ("first dialog closes without ending startup", StartupLifecycle),
            ("SSE completion and token delivery", Streaming),
            ("non-streaming JSON response", NonStreaming),
            ("JSON fallback for streaming request", JsonFallback),
            ("SSE multiline events and metadata", Multiline),
            ("normal finish without DONE", FinishWithoutDone),
            ("truncated stream rejected", Truncated),
            ("stream error event rejected", StreamError),
            ("malformed and empty responses rejected", InvalidResponses),
            ("output limit preserves partial text", OutputLimit),
            ("HTTP errors do not expose response body", HttpError),
            ("non-ASCII API key rejected before sending", NonAsciiApiKeyRejected),
            ("completed turn saved and reopened", CompletedPersistence),
            ("translator output converted to plain speech", PlainSpeechConversion),
            ("untranslated leftovers trigger one retry", LeftoverRetry),
            ("translator skips history but chat keeps it", TranslatorSkipsHistory),
            ("stopped partial turn saved and reopened", CancellationPersistence),
            ("failed partial turn saved and excluded from context", FailurePersistence),
            ("legacy schema migration preserves messages", Migration),
            ("turn insert rolls back atomically", AtomicTurn),
            ("history pagination has no gaps or duplicates", Pagination),
            ("view model keeps authoritative final text", ViewModelResult),
            ("view model cancellation state and restoration", ViewModelCancellation),
            ("chat window scroll, virtualization and unsubscribe", WindowLifecycle),
            ("pet model loads 32 HD frames without legacy spritesheet", PetModelFrames)
        };
        foreach (var (name, run) in tests)
        {
            try { await run(); Console.WriteLine("PASS " + name); }
            catch (SkippedException ex) { _skipped++; Console.WriteLine("SKIP " + name + ": " + ex.Message); }
            catch (Exception ex) { _failures++; Console.WriteLine("FAIL " + name + ": " + ex); }
        }
        Console.WriteLine($"RESULT {tests.Length - _failures - _skipped} passed, {_failures} failed, {_skipped} skipped");
    }

    private static Task SettingsRoundTrip()
    {
        using var f = new Fixture();
        var disk = new SettingsService(f.SettingsPath);
        try { disk.Save(f.Settings.Load()); }
        catch (System.Security.Cryptography.CryptographicException)
        { throw new SkippedException("DPAPI user profile unavailable in this execution environment"); }
        var vm = new SettingsViewModel(disk) { Model = "changed-model" };
        vm.Apply();
        Check(disk.Load().ApiKey == "synthetic-test-key", "key overwritten");
        Check(disk.Load().Model == "changed-model", "model not saved");
        Check(!Encoding.UTF8.GetString(File.ReadAllBytes(f.SettingsPath)).Contains("synthetic-test-key"), "key saved as plaintext");
        return Task.CompletedTask;
    }
    private static async Task SettingsValidation()
    {
        using var f = new Fixture();
        var vm = new SettingsViewModel(f.Settings) { MaxTokens = 0 };
        await Throws<ArgumentException>(() => { vm.Apply(); return Task.CompletedTask; });
        vm.Reload(); vm.Temperature = double.NaN;
        await Throws<ArgumentException>(() => { vm.Apply(); return Task.CompletedTask; });
        vm.Reload(); vm.BaseUrl = "not-a-url";
        await Throws<ArgumentException>(() => { vm.Apply(); return Task.CompletedTask; });
        vm.Reload(); vm.ApiKey = "保存设置";
        await Throws<ArgumentException>(() => { vm.Apply(); return Task.CompletedTask; });
        vm.Reload(); vm.Model = "unsaved"; vm.Reload();
        Check(vm.Model == "test-model", "unsaved changes survived reload");
    }
    private static async Task NonAsciiApiKeyRejected()
    {
        using var f = new Fixture();
        var saved = f.Settings.Load();
        saved.ApiKey = "保存设置";
        f.Settings.Save(saved);
        Check(!saved.IsApiKeyValid(), "non-ASCII key reported as valid");
        Check(!new AppSettings().IsApiKeyValid(), "empty key reported as valid");
        Check(new AppSettings { ApiKey = "sk-or-v1-test" }.IsApiKeyValid(), "ASCII key reported as invalid");
        var client = f.Client(StreamHello);
        try
        {
            await client.StreamAsync(Request(), CancellationToken.None);
            throw new Exception("non-ASCII key was accepted");
        }
        catch (InvalidOperationException ex)
        {
            Check(ex.Message.Contains("API Key"), "misleading error for non-ASCII key: " + ex.Message);
        }
        Check(f.LastUrl == "", "request was sent with an invalid key");
    }
    private static async Task SettingsWindowRestoresKey()
    {
        using var f = new Fixture();
        var window = Hide(new SettingsWindow { DataContext = new SettingsViewModel(f.Settings) });
        try
        {
            window.Show(); await Pump();
            Check(((PasswordBox)window.FindName("ApiKeyBox")).Password == "synthetic-test-key", "password box not populated");
            var maxTokens = VisualChildren<TextBox>(window).Single(box =>
                box.GetBindingExpression(TextBox.TextProperty)?.ParentBinding.Path.Path == "MaxTokens");
            maxTokens.Text = "not-a-number";
            Check((bool)typeof(SettingsWindow).GetMethod("HasValidationError", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, new object[] { window })!, "invalid numeric binding accepted");
            maxTokens.Text = "1024";
            ((SettingsViewModel)window.DataContext).Model = "model-only-change";
            typeof(SettingsWindow).GetMethod("Save_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, new object[] { window, new RoutedEventArgs() });
            Check(f.Settings.Load().ApiKey == "synthetic-test-key" && f.Settings.Load().Model == "model-only-change", "model-only save cleared key");
        }
        finally { if (window.IsVisible) window.Close(); }
    }
    private static async Task StartupLifecycle()
    {
        var settings = Hide(new Window()); settings.Show(); await Pump(); settings.Close();
        var pet = Hide(new Window());
        System.Windows.Application.Current.MainWindow = pet;
        try { pet.Show(); await Pump(); Check(pet.IsVisible, "app shut down after setup"); }
        finally { pet.Close(); }
    }
    private static async Task Streaming()
    {
        using var f = new Fixture(); var text = new StringBuilder();
        var result = await f.Client(StreamHello).StreamAsync(Request(), CancellationToken.None, new InlineProgress(text.Append));
        Check(result == "hello" && text.ToString() == result, "token duplication or loss");
        Check(f.LastUrl == "https://example.invalid/v1/chat/completions", "incorrect endpoint");
    }
    private static async Task NonStreaming()
    {
        using var f = new Fixture(false);
        Check(await f.Client(JsonHello, "application/json").StreamAsync(Request(), CancellationToken.None) == "hello", "non-streaming empty");
        Check(f.LastRequest.Contains("\"stream\":false"), "stream flag ignored");
    }
    private static async Task JsonFallback()
    {
        using var f = new Fixture();
        Check(await f.Client(JsonHello, "application/json").StreamAsync(Request(), CancellationToken.None) == "hello", "JSON response ignored");
    }
    private static async Task Multiline()
    {
        using var f = new Fixture();
        var body = ": heartbeat\n\nevent: message\ndata: {\"choices\":\ndata: [{\"delta\":{\"content\":\"hello\"}}]}\n\ndata: {\"choices\":[],\"usage\":{}}\n\ndata: [DONE]\n\n";
        Check(await f.Client(body).StreamAsync(Request(), CancellationToken.None) == "hello", "multiline SSE failed");
    }
    private static async Task FinishWithoutDone()
    {
        using var f = new Fixture();
        Check(await f.Client(StreamHello.Replace("data: [DONE]\n\n", "")).StreamAsync(Request(), CancellationToken.None) == "hello", "valid finish rejected");
    }
    private static async Task Truncated()
    {
        using var f = new Fixture(); await Throws<IOException>(() => f.Client(Partial).StreamAsync(Request(), CancellationToken.None));
    }
    private static async Task StreamError()
    {
        using var f = new Fixture();
        await Throws<InvalidOperationException>(() => f.Client("data: {\"error\":{\"message\":\"test error\"}}\n\n").StreamAsync(Request(), CancellationToken.None));
    }
    private static async Task InvalidResponses()
    {
        using var f = new Fixture();
        await Throws<InvalidOperationException>(() => f.Client("data: {broken}\n\n").StreamAsync(Request(), CancellationToken.None));
        await Throws<InvalidOperationException>(() => f.Client("data: [DONE]\n\n").StreamAsync(Request(), CancellationToken.None));
    }
    private static async Task OutputLimit()
    {
        using var f = new Fixture(); var text = new StringBuilder();
        await Throws<InvalidOperationException>(() => f.Client(Partial + "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"length\"}]}\n\n")
            .StreamAsync(Request(), CancellationToken.None, new InlineProgress(text.Append)));
        Check(text.ToString() == "partial", "partial output lost");
    }
    private static async Task HttpError()
    {
        using var f = new Fixture();
        try { await f.Client("synthetic-test-key secret response", status: HttpStatusCode.Unauthorized).StreamAsync(Request(), CancellationToken.None); }
        catch (InvalidOperationException ex) { Check(!ex.Message.Contains("secret") && !ex.Message.Contains("synthetic"), "error leaked raw body"); return; }
        throw new Exception("HTTP error accepted");
    }
    private static async Task PlainSpeechConversion()
    {
        using var f = new Fixture();
        const string polite = "今日はお疲れさまでした、早めに休息してください。";
        const string plain = "今日は疲れてたのね、早めに休息しなさい。";
        var sse = "data: {\"choices\":[{\"delta\":{\"content\":\"" + polite + "\"},\"finish_reason\":null}]}\n\n"
                + "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n";
        var translated = await f.Service(f.Client(sse)).SendAsync("今天辛苦了，早点休息吧。", CancellationToken.None);
        Check(translated.Status == MessageStatus.Completed && translated.Content == plain,
            "polite form not converted: " + translated.Content);
        Check(f.Repo.LoadPage(1).Messages[1].Content == plain, "converted text not persisted");

        // 对话模式走完整人设，不应被翻译模式的语体转换改写。
        var settings = f.Settings.Load(); settings.TranslatorMode = false; f.Settings.Save(settings);
        var dialogue = await f.Service(f.Client(sse)).SendAsync("今天辛苦了，早点休息吧。", CancellationToken.None);
        Check(dialogue.Content == polite, "dialogue mode was rewritten unexpectedly: " + dialogue.Content);
    }
    private static string SseOf(string content) =>
        "data: {\"choices\":[{\"delta\":{\"content\":\"" + content + "\"},\"finish_reason\":null}]}\n\n"
        + "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n";

    private static async Task LeftoverRetry()
    {
        using var f = new Fixture();
        var dirty = SseOf("私は今 stairs に行きます");
        var clean = SseOf("今、階下に下りる");
        var result = await f.Service(f.ClientSequence(dirty, clean)).SendAsync("我现在下楼", CancellationToken.None);
        Check(result.Content == "今、階下に下りる", "leftover retry not applied: " + result.Content);
        Check(f.Repo.LoadPage(1).Messages[1].Content == "今、階下に下りる", "retried text not persisted");

        // 重译也不干净时，必须保留第一次的译文，不能把结果弄丢。
        using var g = new Fixture();
        var again = await g.Service(g.Client(dirty)).SendAsync("我现在下楼", CancellationToken.None);
        Check(again.Content == "私は今 stairs に行きます", "dirty retry discarded original: " + again.Content);
    }
    private static async Task TranslatorSkipsHistory()
    {
        // Cookie：请求体里的中文会被 JsonSerializer 转义成 \uXXXX，不能直接 Contains 原文。
        static string Esc(string value) => JsonSerializer.Serialize(value)[1..^1];

        // 翻译模式：上文只会拖慢请求并污染译文，必须不带。
        using var f = new Fixture();
        await f.Service(f.Client(StreamHello)).SendAsync("第一句中文", CancellationToken.None);
        await f.Service(f.Client(StreamHello)).SendAsync("第二句中文", CancellationToken.None);
        Check(!f.LastRequest.Contains(Esc("第一句中文")), "translator mode still sent history");
        Check(f.LastRequest.Contains(Esc("第二句中文")), "current input missing from request");

        // 对话模式：必须保留历史，别把上下文一起砍了。
        using var g = new Fixture();
        var chat = g.Settings.Load();
        chat.TranslatorMode = false;
        g.Settings.Save(chat);
        await g.Service(g.Client(StreamHello)).SendAsync("第一句中文", CancellationToken.None);
        await g.Service(g.Client(StreamHello)).SendAsync("第二句中文", CancellationToken.None);
        Check(g.LastRequest.Contains(Esc("第一句中文")), "chat mode lost history");
    }
    private static async Task CompletedPersistence()
    {
        using var f = new Fixture();
        var result = await f.Service(f.Client(StreamHello)).SendAsync("hello-user", CancellationToken.None);
        Check(result.Status == MessageStatus.Completed && result.Content == "hello", "wrong completion");
        var page = new ChatRepository(new SqliteDb(f.Directory)).LoadPage(1);
        Check(page.Messages.Count == 2 && page.Messages[1].Content == "hello", "completed turn lost");
    }
    private static async Task CancellationPersistence()
    {
        using var f = new Fixture(); using var cts = new CancellationTokenSource();
        var service = f.Service(f.Client(Partial));
        var result = await service.SendAsync("stop-user", cts.Token, new InlineProgress(_ => cts.Cancel()));
        Check(result.Status == MessageStatus.Stopped && result.Content == "partial", "stop discarded partial");
        var repo = new ChatRepository(new SqliteDb(f.Directory));
        Check(repo.LoadPage(1).Messages[1].Status == MessageStatus.Stopped, "stop status lost on restart");
        Check(repo.GetRecent(1, 100).Count == 0, "stopped turn sent as completed context");
    }
    private static async Task FailurePersistence()
    {
        using var f = new Fixture();
        var failed = await f.Service(f.Client(Partial)).SendAsync("failed-user", CancellationToken.None);
        Check(failed.Status == MessageStatus.Failed && failed.Content == "partial", "failed partial not retained");
        var next = await f.Service(f.Client(StreamHello)).SendAsync("new-user", CancellationToken.None);
        Check(next.Status == MessageStatus.Completed, "next request failed");
        Check(!f.LastRequest.Contains("failed-user") && !f.LastRequest.Contains("partial"), "failed context leaked");
        Check(f.Repo.LoadPage(1).Messages[1].Error.Length > 0, "failure not recorded");
    }
    private static Task Migration()
    {
        var dir = Path.Combine(_root, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(dir, "yukino.db") }.ToString()))
        {
            connection.Open(); using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE ChatSessions (Id INTEGER PRIMARY KEY,Title TEXT NOT NULL,CreatedAt TEXT NOT NULL,UpdatedAt TEXT NOT NULL); CREATE TABLE ChatMessages (Id INTEGER PRIMARY KEY,SessionId INTEGER NOT NULL,Role TEXT NOT NULL,Content TEXT NOT NULL,CreatedAt TEXT NOT NULL); INSERT INTO ChatSessions VALUES (1,'old','old','old'); INSERT INTO ChatMessages VALUES (1,1,'User','legacy text','old');";
            command.ExecuteNonQuery();
        }
        var repo = new ChatRepository(new SqliteDb(dir));
        var message = repo.LoadPage(1).Messages.Single();
        Check(message.Content == "legacy text" && message.Status == MessageStatus.Completed && message.Error == "", "migration changed legacy data");
        _ = new SqliteDb(dir); // 迁移可重复运行。
        return Task.CompletedTask;
    }
    private static async Task AtomicTurn()
    {
        using var f = new Fixture();
        using (var connection = f.Db.Open())
        {
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TRIGGER reject_assistant BEFORE INSERT ON ChatMessages WHEN NEW.Role='Assistant' BEGIN SELECT RAISE(ABORT,'injected failure'); END;";
            command.ExecuteNonQuery();
        }
        await Throws<SqliteException>(() => { f.Repo.AddTurn(1, "user", "reply", MessageStatus.Completed); return Task.CompletedTask; });
        Check(f.Repo.LoadPage(1).Messages.Count == 0, "half turn committed");
    }
    private static Task Pagination()
    {
        using var f = new Fixture();
        for (var i = 0; i < 123; i++) f.Repo.AddTurn(1, "u" + i, "a" + i, MessageStatus.Completed);
        var first = f.Repo.LoadPage(1); var second = f.Repo.LoadPage(1, first.Messages[0].Id);
        var third = f.Repo.LoadPage(1, second.Messages[0].Id);
        Check(first.Messages.Count == 100 && second.Messages.Count == 100 && third.Messages.Count == 46, "wrong page sizes");
        Check(first.HasMore && second.HasMore && !third.HasMore, "wrong has-more flag");
        Check(first.Messages.Concat(second.Messages).Concat(third.Messages).Select(m => m.Id).Distinct().Count() == 246, "pagination lost records");
        return Task.CompletedTask;
    }
    private static async Task ViewModelResult()
    {
        using var f = new Fixture();
        var vm = f.ViewModel(f.Service(f.Client(StreamHello)));
        var states = new List<bool>(); vm.GeneratingStateChanged += states.Add;
        vm.InputText = "test"; await vm.SendCommand.ExecuteAsync(null); await Pump();
        Check(vm.Messages[^1].Content == "hello", "late progress duplicated final text");
        Check(vm.LastOutcome == MessageStatus.Completed && !vm.IsGenerating && states.SequenceEqual(new[] { true, false }), "generation state incorrect");
    }
    private static async Task ViewModelCancellation()
    {
        using var f = new Fixture();
        var started = new TaskCompletionSource();
        var fake = new FakeChat(async (ct, progress) =>
        {
            progress?.Report("partial"); started.SetResult();
            try { await Task.Delay(Timeout.Infinite, ct); }
            catch (OperationCanceledException) { }
            return new ChatResult("partial", MessageStatus.Stopped);
        });
        var vm = f.ViewModel(fake); vm.InputText = "stop";
        var sending = vm.SendCommand.ExecuteAsync(null);
        await started.Task; vm.StopCommand.Execute(null); await sending; await Pump();
        Check(vm.LastOutcome == MessageStatus.Stopped && vm.Messages[^1].Content == "partial" && vm.Messages[^1].StatusText.Contains("停止"), "cancel displayed as error");
    }
    private static async Task WindowLifecycle()
    {
        using var f = new Fixture();
        for (var i = 0; i < 80; i++) f.Repo.AddTurn(1, "user " + i, "answer " + i, MessageStatus.Completed);
        var vm = f.ViewModel(f.Service(f.Client(StreamHello)));
        Check(vm.Messages.Count == 100 && vm.HasMoreHistory, "startup loaded all history");
        var window = Hide(new ChatWindow { DataContext = vm });
        try
        {
            window.Show(); await Pump(); await Pump();
            var list = (ListBox)window.FindName("MessagesList");
            var generated = Enumerable.Range(0, vm.Messages.Count).Count(i => list.ItemContainerGenerator.ContainerFromIndex(i) is not null);
            Check(generated < vm.Messages.Count, "virtualization disabled");
            vm.Messages[^1].Content = string.Join("\n", Enumerable.Repeat("long response", 100));
            await Pump(); await Pump();
            var scroller = FindScroll(list)!;
            Check(scroller.VerticalOffset >= scroller.ScrollableHeight - 4, "stream growth not followed");
            list.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, 120)
                { RoutedEvent = UIElement.PreviewMouseWheelEvent });
            scroller.ScrollToHome(); await Pump(); await Pump();
            vm.Messages[^1].Content += "\nextra line"; await Pump(); await Pump();
            Check(scroller.VerticalOffset < 4, "scroll stolen while reading history");
            vm.LoadEarlierHistoryCommand.Execute(null);
            Check(vm.Messages.Count == 160 && !vm.HasMoreHistory, "older history not loaded");
        }
        finally { window.Close(); }
        var observed = (IEnumerable)typeof(ChatWindow).GetField("_observed", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        Check(!observed.Cast<object>().Any(), "closed window retains message subscriptions");
        var reopened = Hide(new ChatWindow { DataContext = vm });
        reopened.Show(); await Pump(); reopened.Close();
        vm.Messages[^1].Content += "after close"; await Pump();
    }

    private static Window Hide(Window window)
    { window.Width = 460; window.Height = 640; window.Left = -10000; window.Top = -10000; window.Opacity = 0; window.ShowInTaskbar = false; window.ShowActivated = false; return window; }
    private static ScrollViewer? FindScroll(DependencyObject node)
    {
        if (node is ScrollViewer scroll) return scroll;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            if (FindScroll(VisualTreeHelper.GetChild(node, i)) is { } result) return result;
        return null;
    }
    private static IEnumerable<T> VisualChildren<T>(DependencyObject node) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i);
            if (child is T typed) yield return typed;
            foreach (var descendant in VisualChildren<T>(child)) yield return descendant;
        }
    }

    private static async Task PetModelFrames()
    {
        var modelDir = Path.Combine(AppContext.BaseDirectory, "Assets", "PetModel");
        Check(!File.Exists(Path.Combine(modelDir, "spritesheet.png")), "legacy spritesheet.png still present");
        Check(!File.Exists(Path.Combine(modelDir, "spritesheet.webp")), "legacy spritesheet.webp still present");
        foreach (PetAction action in Enum.GetValues<PetAction>())
        {
            var pose = PetChoreography.PoseAt(action, 350, 2000, 4, 1);
            Check(pose.FrameIndex is >= 0 and < PetChoreography.FrameCount, $"out-of-range frame for {action}");
        }
        Check(PetChoreography.PoseAt(PetAction.Think, 200, double.PositiveInfinity).Animation == PetAnimation.Thinking, "Think did not map to Thinking");
        Check(PetChoreography.PoseAt(PetAction.ReadBook, 200, 5000).Animation == PetAnimation.Reading, "ReadBook did not map to Reading");
        Check(PetChoreography.PoseAt(PetAction.TeaBreak, 200, 5000).Animation == PetAnimation.Resting, "TeaBreak did not map to Resting");
        Check(PetChoreography.PoseAt(PetAction.Sleepy, 200, 5000).Animation == PetAnimation.Resting, "Sleepy did not map to Resting");
        Check(PetChoreography.PoseAt(PetAction.Sigh, 400, 2400).Animation == PetAnimation.Thinking, "Sigh did not map to Thinking");
        Check(PetChoreography.PoseAt(PetAction.HairTuck, 600, 2600).Animation == PetAnimation.Idle, "HairTuck did not map to Idle");
        Check(PetChoreography.PoseAt(PetAction.TurnPage, 800, 3200).Animation == PetAnimation.Reading, "TurnPage did not map to Reading");
        Check(PetChoreography.PoseAt(PetAction.Pondering, 800, 3600).Animation == PetAnimation.Thinking, "Pondering early phase did not map to Thinking");
        Check(PetChoreography.PoseAt(PetAction.Pondering, 2100, 3600).Animation == PetAnimation.Idle, "Pondering nod phase did not map to Idle");
        Check(PetChoreography.PoseAt(PetAction.Dozing, 1200, 4200).Animation == PetAnimation.Resting, "Dozing early phase did not map to Resting");
        Check(PetChoreography.PoseAt(PetAction.Dozing, 2600, 4200).Animation == PetAnimation.Idle, "Dozing recovery did not map to Idle");
        var blend = PetChoreography.FrameBlendAt(85, 170);
        Check(blend.CurrentFrame == 0 && blend.NextFrame == 1 && blend.Mix is > 0 and < 1, "FrameBlendAt did not produce smooth mid-frame mix");
        Check(PetChoreography.PoseAt(PetAction.Greet, 500, 1800).Animation == PetAnimation.Greet, "Greet did not map to Greet animation");
        Check(PetChoreography.PoseAt(PetAction.HeadPat, 600, 2000).Animation == PetAnimation.HeadPat, "HeadPat did not map to HeadPat animation");
        Check(PetChoreography.PoseAt(PetAction.Happy, 300, 2000).Animation == PetAnimation.Happy, "Happy did not map to Happy animation");
        Check(PetChoreography.PoseAt(PetAction.WalkRight, 600, 2800).Animation == PetAnimation.Walk, "WalkRight did not map to Walk animation");
        Check(PetChoreography.PoseAt(PetAction.WalkLeft, 600, 2800).ScaleX < 0, "WalkLeft did not mirror horizontally");
        var window = Hide(new PetWindow());
        try
        {
            window.Show(); await Pump(); await Pump();
            var bubble = (Border)window.FindName("SpeechBubble");
            var text = (TextBlock)window.FindName("SpeechText");
            Check(bubble.Visibility != Visibility.Visible || !text.Text.Contains("无法加载"), "pet model load error: " + text.Text);
            var img = (System.Windows.Controls.Image)window.FindName("PetImage");
            var bmp = img.Source as System.Windows.Media.Imaging.BitmapSource;
            Check(bmp is not null && bmp.PixelWidth == 384 && bmp.PixelHeight == 416,
                $"unexpected pet frame size: {bmp?.PixelWidth}x{bmp?.PixelHeight}");
        }
        finally { if (window.IsVisible) window.Close(); }
    }
    private static async Task Pump() => await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task Throws<T>(Func<Task> run) where T : Exception
    { try { await run(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
    private static OpenAIChatClient.ChatMessage[] Request() => new[] { new OpenAIChatClient.ChatMessage("user", "test") };

    private sealed class InlineProgress : IProgress<string>
    {
        private readonly Action<string> _callback;
        public InlineProgress(Action<string> callback) => _callback = callback;
        public InlineProgress(Func<string, StringBuilder> callback) => _callback = text => callback(text);
        public void Report(string value) => _callback(value);
    }
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request, ct); }
    private sealed class SkippedException(string message) : Exception(message);
    private sealed class MemorySettings : ISettingsService
    {
        private AppSettings _value = new();
        public AppSettings Load() => JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(_value))!;
        public void Save(AppSettings settings) => _value = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(settings))!;
    }
    private sealed class FakeChat(Func<CancellationToken, IProgress<string>?, Task<ChatResult>> send) : IChatService
    {
        public Task<ChatResult> SendAsync(string input, CancellationToken ct, IProgress<string>? progress = null) => send(ct, progress);
        public HistoryPage LoadHistory(long? beforeId = null, int count = 100) => new(Array.Empty<ChatMessage>(), false);
        public void ClearHistory() { }
    }
    private sealed class Fixture : IDisposable
    {
        public string Directory { get; } = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        public string SettingsPath => Path.Combine(Directory, "settings.dat");
        public ISettingsService Settings { get; }
        public SqliteDb Db { get; }
        public ChatRepository Repo { get; }
        public string LastRequest { get; private set; } = "";
        public string LastUrl { get; private set; } = "";
        private readonly List<HttpClient> _clients = new();
        public Fixture(bool streaming = true)
        {
            Settings = new MemorySettings();
            Settings.Save(new AppSettings { ApiKey = "synthetic-test-key", BaseUrl = "https://example.invalid/v1", Model = "test-model", EnableStreaming = streaming });
            Db = new SqliteDb(Directory); Repo = new ChatRepository(Db); Repo.EnsureDefaultSession();
        }
        public OpenAIChatClient Client(string body, string contentType = "text/event-stream", HttpStatusCode status = HttpStatusCode.OK)
        {
            var http = new HttpClient(new Handler(async (request, ct) =>
            {
                LastRequest = await request.Content!.ReadAsStringAsync(ct); LastUrl = request.RequestUri!.ToString();
                return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, contentType) };
            }));
            _clients.Add(http); return new OpenAIChatClient(http, Settings);
        }
        public OpenAIChatClient ClientSequence(params string[] bodies)
        {
            var index = 0;
            var http = new HttpClient(new Handler(async (request, ct) =>
            {
                LastRequest = await request.Content!.ReadAsStringAsync(ct); LastUrl = request.RequestUri!.ToString();
                var body = bodies[Math.Min(index++, bodies.Length - 1)];
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/event-stream") };
            }));
            _clients.Add(http); return new OpenAIChatClient(http, Settings);
        }
        public ChatService Service(OpenAIChatClient client) => new(Repo, new MemoryService(new MemoryRepository(Db)),
            new RelationshipService(new RelationshipRepository(Db)), new PromptBuilder(), client, Settings);
        public ChatViewModel ViewModel(IChatService service) => new(service, new RelationshipService(new RelationshipRepository(Db)), Settings, new SettingsViewModel(Settings), new Yukino.Infrastructure.Voice.VoiceSynthesisService(Settings));
        public void Dispose() { foreach (var client in _clients) client.Dispose(); }
    }
}
