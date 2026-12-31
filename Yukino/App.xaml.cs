using Microsoft.Extensions.DependencyInjection;
using System.Net.Http;
using System.Windows;
using Yukino.Core;
using Yukino.Core.ChatService;
using Yukino.Infrastructure.AI;
using Yukino.Infrastructure.Configuration;
using Yukino.Infrastructure.Database;
using Yukino.Infrastructure.Voice;
using Yukino.Presentation.ViewModels;
using Yukino.Presentation.Views;

namespace Yukino;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : System.Windows.Application
{
    public IServiceProvider Services { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // 设置对话框可能是第一个、也是暂时唯一的窗口。
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        var services = new ServiceCollection();

        // Infrastructure
        services.AddSingleton<SqliteDb>();
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<ChatRepository>();
        services.AddSingleton<MemoryRepository>();
        services.AddSingleton<RelationshipRepository>();
        services.AddSingleton<HttpClient>();
        services.AddSingleton<OpenAIChatClient>();

        // Application
        services.AddSingleton<PromptBuilder>();
        services.AddSingleton<MemoryService>();
        services.AddSingleton<RelationshipService>();
        services.AddSingleton<IChatService, ChatService>();

        // Presentation (singletons so chat state survives window reopen)
        services.AddSingleton<ChatViewModel>();
        services.AddSingleton<SettingsViewModel>();

        // 本地语音合成（GPT-SoVITS）：只负责朗读译文，翻译一律走云端 API
        services.AddSingleton<VoiceServerLauncher>();
        services.AddSingleton<VoiceSynthesisService>();

        Services = services.BuildServiceProvider();

        // 初始化数据库与关系初值（Id=1）
        _ = Services.GetRequiredService<SqliteDb>();
        Services.GetRequiredService<RelationshipRepository>().EnsureInitial();

        // 云端 API 必须填合法 Key；缺失或误填中文时先弹设置窗口。
        var settingsService = Services.GetRequiredService<ISettingsService>();
        if (!settingsService.Load().IsApiKeyValid())
        {
            var setup = new SettingsWindow
            {
                DataContext = Services.GetRequiredService<SettingsViewModel>(),
                Owner = null
            };
            setup.ShowDialog();
        }

        // 重新读取一次，避免设置窗口刚保存的内容被启动时的旧值覆盖。
        var settings = settingsService.Load();
        // 本地雪乃语音服务：若未运行则拉起（后台进行，就绪前 TTS 会静默降级为仅文字）。
        if (settings.EnableVoice)
            _ = Services.GetRequiredService<VoiceServerLauncher>().EnsureRunningAsync();

        // 云端模型冷启动很慢（实测首次 36.7s，预热后 1.9s）：后台静默唤醒一次，
        // 等用户真正输入时就不用干等半分钟。
        if (settings.IsApiKeyValid())
            _ = Services.GetRequiredService<OpenAIChatClient>().WarmUpAsync();
        // 主界面：桌面宠物为主窗口（关闭聊天窗时程序不退出，桌宠继续留在桌面）
        var chat = new ChatWindow
        {
            DataContext = Services.GetRequiredService<ChatViewModel>()
        };
        var pet = new PetWindow { ShowActivated = false };
        MainWindow = pet;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        pet.Show();
        chat.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { Services?.GetRequiredService<ChatViewModel>()?.CleanupVoice(); } catch { }
        try { Services?.GetRequiredService<VoiceServerLauncher>()?.Shutdown(); } catch { }
        (Services as IDisposable)?.Dispose();
        base.OnExit(e);
    }
}
