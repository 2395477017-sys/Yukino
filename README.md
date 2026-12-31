# Yukino

.NET 8 / WPF 桌面陪伴应用：桌面宠物、角色提示词、AI 对话、本地聊天历史、预录语音。

## 运行

双击根目录 `run_verified.bat` 启动 `Yukino\bin\Debug\net8.0-windows\Yukino.exe`（最近一次编译结果）。改过源码后先运行 `dotnet build Yukino.sln -c Debug`，或直接双击 `build_run.bat`（先编译再启动）。

`dist/Yukino-stability-20261113/` 及随附 ZIP 是 11/13 的旧快照，仍带「本地离线」按钮与 Ollama 启动器，不要再直接使用。

继续开发需要 Windows 和 .NET 8 SDK。双击根目录 `build_run.bat`，或在根目录运行：

```powershell
dotnet run --project Yukino\Yukino.csproj
```

首次运行必须填写 API Key（未填或误填中文会自动弹出设置窗口）。翻译固定走云端 API，默认 OpenRouter：API 地址 `https://openrouter.ai/api/v1`、模型 `baidu/ernie-5.5-flash-preview:free`（免费额度，未充值账户 50 次/天），Key 在 openrouter.ai/settings/keys 创建。程序会在地址后追加 `/chat/completions`。从宠物右键菜单“聊一句”打开对话。

本地只保留 GPT-SoVITS 语音合成（`voice/`，端口 9880），负责把译文读成雪乃的声音；项目已不含任何本地大模型 / Ollama 组件。

## 数据与回复状态

聊天数据库位于 `%LOCALAPPDATA%\YukinoAI\yukino.db`，配置位于同目录的 `settings.dat`，使用当前 Windows 用户的 DPAPI 加密。

停止或失败后保留已收到的文字，并显示对应状态。成功、停止、失败的每一轮对话都会原子保存；仅成功的对话进入后续模型上下文。当前生成的这一轮在结束、停止或捕获到错误时落库，进程被强制终止前尚未落库的这一轮不会恢复。

启动恢复最近 100 条消息，可点击“以前の履歴を読み込む”分批加载更早记录。已有数据库自动增加状态字段，原有聊天记录保留。

## 当前进度

- 已实现：桌面宠物、流式和非流式 AI 对话、提示词拆分、单会话历史、加密设置、宠物生成状态联动。
- 尚未实现：长期记忆提取/确认/检索、关系评分和阶段成长、多会话管理、AI 回复实时语音合成。
- `voice/` 是离线语音合成环境；桌面程序只播放 `Assets/Voice` 下已有的 WAV。缺失录音不会再参与有录音台词的随机选择。

原来的 `Docs/实现方案_v1.md` 是早期蓝图，当前实现以源码和 `Docs/稳定性修复_2026-11-13.md` 为准。

## 回归验证

```powershell
dotnet run --project Tests\Yukino.RegressionTests.csproj
```

测试使用模拟 HTTP 响应、独立临时 SQLite 数据库和合成 Key，不调用真实模型，不读取实际应用设置。测试窗口透明且位于屏幕外。DPAPI 测试在缺少正常 Windows 用户资料的受限执行环境中显示 SKIP，需要在正常用户会话补测。


