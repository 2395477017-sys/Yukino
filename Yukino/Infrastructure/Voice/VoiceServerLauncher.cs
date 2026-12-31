using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Yukino.Infrastructure.Configuration;

namespace Yukino.Infrastructure.Voice;

/// <summary>
/// 本地语音服务（GPT-SoVITS api_v2.py）生命周期管理。
/// 若 127.0.0.1:&lt;port&gt; 未在监听，则在本机拉起 api_v2.py；已在运行则直接复用。
/// 仅在「自己拉起」的情况下，退出时负责关闭，避免留下孤儿进程。
/// </summary>
public class VoiceServerLauncher
{
    private readonly ISettingsService _settings;
    private readonly SemaphoreSlim _startLock = new(1, 1);
    private Process? _process;
    private bool _launchedByUs;

    public VoiceServerLauncher(ISettingsService settings)
    {
        _settings = settings;
    }

    private int Port
    {
        get
        {
            try { return new System.Uri(Settings().VoiceBaseUrl).Port; }
            catch { return 9880; }
        }
    }

    private bool IsLocal => IsLoopback(Settings().VoiceBaseUrl);

    private AppSettings Settings() => _settings.Load();

    public bool IsRunning()
    {
        var port = Port;
        return IsPortOpen("127.0.0.1", port);
    }
    public async Task<bool> EnsureRunningAsync(CancellationToken ct = default)
    {
        if (!await _startLock.WaitAsync(0, ct))
            return IsRunning();
        try
        {
            var port = Port;
            if (IsPortOpen("127.0.0.1", port))
                return true;

            // 指向外部已运行的服务（非本机）时不自行拉起。
            if (!IsLocal)
                return false;

            var serverDir = ResolveServerDir();
            if (string.IsNullOrEmpty(serverDir) || !File.Exists(Path.Combine(serverDir, "api_v2.py")))
                return false;

            var python = ResolvePython();
            var psi = new ProcessStartInfo
            {
                FileName = python,
                Arguments = $"\"api_v2.py\" -a 127.0.0.1 -p {port} -c GPT_SoVITS/configs/tts_infer.yaml",
                WorkingDirectory = serverDir,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            try
            {
                _process = Process.Start(psi);
            }
            catch
            {
                return false;
            }
            if (_process == null) return false;
            _launchedByUs = true;

            // 轮询端口，直到模型加载完成（最多约 90 秒）。
            for (var i = 0; i < 180; i++)
            {
                if (ct.IsCancellationRequested) return false;
                if (IsPortOpen("127.0.0.1", port)) return true;
                await Task.Delay(500, ct);
            }
            return IsPortOpen("127.0.0.1", port);
        }
        finally
        {
            _startLock.Release();
        }
    }

    public void Shutdown()
    {
        if (!_launchedByUs || _process == null) return;
        try
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);
        }
        catch { /* 忽略关闭异常 */ }
        finally
        {
            try { _process.Dispose(); } catch { }
            _process = null;
            _launchedByUs = false;
        }
    }

    private static bool IsLoopback(string baseUrl)
    {
        try
        {
            var host = new System.Uri(baseUrl).Host;
            return host is "127.0.0.1" or "localhost" or "::1" or "";
        }
        catch { return true; }
    }

    private static bool IsPortOpen(string host, int port)
    {
        try
        {
            using var client = new TcpClient();
            var ar = client.BeginConnect(host, port, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(300))
                return false;
            client.EndConnect(ar);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private string ResolvePython()
    {
        var configured = Settings().VoicePythonPath;
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
            return configured;
        // 兼容本机用户目录下安装的 Python 环境（不写死用户名）。
        var envPython = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".workbuddy", "binaries", "python", "envs", "default", "Scripts", "python.exe");
        if (File.Exists(envPython)) return envPython;
        foreach (var candidate in new[] { "python", "python3" })
        {
            try
            {
                var psi = new ProcessStartInfo(candidate, "--version")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                };
                using var p = Process.Start(psi);
                if (p != null)
                {
                    p.WaitForExit(2000);
                    if (!p.HasExited || p.ExitCode == 0)
                        return candidate;
                }
            }
            catch { /* 继续尝试下一个 */ }
        }
        return envPython;
    }

    private string? ResolveServerDir()
    {
        var configured = Settings().VoiceServerDir;
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(Path.Combine(configured, "api_v2.py")))
            return Path.GetFullPath(configured);
        // 从应用目录向上搜索 voice/GPT-SoVITS-20240821v2/api_v2.py，兼容不同发布布局。
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir != null; i++)
        {
            var candidate = Path.Combine(dir.FullName, "voice", "GPT-SoVITS-20240821v2", "api_v2.py");
            if (File.Exists(candidate))
                return Path.GetFullPath(Path.Combine(dir.FullName, "voice", "GPT-SoVITS-20240821v2"));
            dir = dir.Parent;
        }
        return null;
    }
}
