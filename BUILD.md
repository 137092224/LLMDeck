# Qwen4Deploy — C# 原生程序构建说明

## 产物

- 程序：`../Qwen4Deploy-v3.0-Release/Qwen4-35B-一键部署.exe`（v3.0：122,368 字节 / 119.5 KB，PE32+ GUI AMD64，.NET Framework 4.8 程序集）
- 源码：本目录 `Qwen4DeployApp.csproj`、`Program.cs`、`MainForm.cs`、`SettingsForm.cs`、`Config.cs`
- 构建验证：2026-12-11，Windows 上便携版 .NET SDK 8.0.404 编译，`dotnet build -c Release`，**0 警告 0 错误**（AssemblyVersion 3.0.0.0）；此前 2026-12-10 曾在 Linux 上用 .NET 8 SDK 8.0.428 交叉编译 v2；二进制用字节搜索核对关键串全部在列（`--n-cpu-moe`、`draft-mtp`、`per_layer_token_embd`、`--cors-origins`、`--api-key`、`--metrics`、`llamacpp:tokens_predicted_total`、`NtSuspendProcess`/`NtResumeProcess`、`qwen4-35b-a3b`，以及中文串“控制面板/高级设置/服务与 API/模型与引擎/最小化到系统托盘/推测解码/专家放内存/首次配置向导/导出诊断信息”等）。注意：C# 字符串在 .NET 元数据里是 UTF-16LE，普通 `strings` 命令查不到，要用 UTF-16LE 方式核对。

## 目标框架

- **net48（.NET Framework 4.8），WinExe，x64**。Win10 / 11 自带 net48，**不用另装运行库**，单文件就能跑。
- 交叉编译靠 `Microsoft.NETFramework.ReferenceAssemblies.net48` 1.0.3（NuGet，构建时下载一次，运行不需要）。
- 没有用自包含发布（那种要 100MB+），也没有用 net8.0。

## 重新编译

Linux（本次环境，`$HOME/.dotnet/dotnet`，需能访问 `https://api.nuget.org`）：

```bash
export TMPDIR=$HOME/tmp DOTNET_CLI_TELEMETRY_OPTOUT=1
cd Qwen4DeployApp
$HOME/.dotnet/dotnet build -c Release
# 产物: bin/Release/net48/Qwen4Deploy.exe
```

Windows（已装 .NET SDK 或 Visual Studio）：

```bat
cd Qwen4DeployApp
dotnet build -c Release
```

改名后就是发布的 `Qwen4-35B-一键部署.exe`。构建时还会生成一个 `Qwen4Deploy.exe.config`（只声明 supportedRuntime v4.0 / .NETFramework v4.8），**可选**，不带它 exe 也能跑。

## v2 界面结构（对照用户给的 5 张 mockup）

- **主面板**（mockup 1）：标题 + 右上齿轮（打开设置）；左侧大按钮 启动（绿）/ 暂停-继续（金）/ 停止（红）/ 关闭（灰）；右侧状态卡：状态徽章（正在运行/已暂停/已停止/启动中）、模型名称、本地 URL、API 地址、当前速度、运行时间、GPU 使用率、内存使用、打开聊天、复制 API 地址；下方运行日志。
- **设置窗口**（mockup 2-5）：左侧导航 常规 / 模型与引擎 / 服务与 API / 高级设置；底部栏：重新运行首次配置向导（恢复全部默认、模型路径保留）/ 恢复默认 / 取消 / 保存并应用（保存后若服务在运行则自动重启，界面有“应用后将自动重启服务”提示）。
  - 常规：开机自启（写 HKCU Run 注册表，真实实现）、启动后自动启动模型服务、关闭主窗口时（最小化到托盘 / 关闭模型并退出 / 询问）、启动后最小化到托盘、状态变化通知（托盘气球）、错误弹出提醒、主题（跟随系统/浅色/深色——深色为简单深色配色，跟随系统读 `AppsUseLightTheme` 注册表）、界面缩放（100%/125%/150%，改窗口尺寸与基准字号）、语言（只有简体中文）。
  - 模型与引擎：主模型（浏览/自动查找/文件有效校验）、启用视觉模型复选框（关时不传 `--mmproj`）、视觉模型、推理引擎（浏览/自动下载/查版本、CUDA 可用徽章、版本号）、运行预设（调优模式/保守模式，点选后同步改高级设置里的值）、查看高级参数链接。
  - 服务与 API：监听地址 + 端口（端口可用检测）、允许局域网访问（开 → 监听 0.0.0.0）、模型名称、API 地址/聊天地址（带复制按钮）、启用 API 密钥验证（密钥框 + 生成按钮，启用且填了密钥时才传 `--api-key`）、请求超时（客户端超时 120 秒，不是服务端参数）、允许跨域请求（CORS）、测试端口与连接（查 /health，通则显示检查通过）。
  - 高级设置：上下文长度下拉（4096/8192/16384/32768/65536/131072）、GPU 卸载层数（自动 999 / 99 / 40 / 20 / 10 / 0）、启用 MoE 优化 + 专家放内存层数（0-40）、启用 MTP 推测解码 + 推测深度（1/2/3）、CPU 线程数滑块（1-32，16 显示“自动 (16)”）、批处理大小 `-b` 2048、最大并发 `-np` 2、微批 `-ub` 128、内存不足自动降低配置、日志级别（信息/警告/错误，过滤日志框显示）、日志保存位置（默认 `%APPDATA%\Qwen4Deploy\logs`，mockup 里的 `C:\QwenTool\logs` 需管理员权限写 C 盘根目录，故改用 AppData）、打开文件夹、保存运行日志、导出诊断信息（配置 + 最近 200 行日志 + llama-server 日志尾部 + 版本号，写 .txt）、清除日志。

## v2 参数修正（对照旧版 PS1，都有实测证据）

| 项目 | 旧版 | v2 | 原因 |
|---|---|---|---|
| MoE 卸载 | `-cmoe`（专家全放内存） | `--n-cpu-moe 20`（前 20 层专家放内存，其余放显卡） | 同一张 3070 上部分卸载比全放内存快约 60%；显存不足 +2、有余 -1、不看图可再 -2。高级设置里可改 0-40，开关可关（关时不传任何 MoE flag） |
| 上下文 | 调优 32768 / 保守 16384 | 调优 4096 / 保守 4096（下拉可改到 131072） | 8GB 卡上 32K/262K 上下文只会更慢；3070 实测用 4096 |
| MTP | 固定深度 1 | 开关 + 深度下拉 1/2/3，默认 1 | 3070 Ti 实测：基线 26.46，深度 1 是 28.30，深度 2 是 28.02，深度 4 掉到 20.59；另一组 3070 实测深度 2 最好。绝不默认 4 |
| PLE 表 | `-ot per_layer_token_embd=CPU` + mmap + lazy | 不变，永远传 | 20B n-gram 表必须留在内存/SSD，不能占显存 |
| 视觉模型 | 只要文件存在就加载 | 启用复选框，默认不加载（老配置迁移时按 mmproj 是否存在沿用一次） | 不看图就去掉，能省显存给专家 |
| 新增参数 | 无 | `-ub 128`、`-b 2048`、`-np 2`、`-t`（滑块）、`--metrics` | `--metrics` 必须加，否则 `/metrics` 返回 501，主面板 tok/s 取不到数 |
| API 密钥 | 无 | `--api-key`（启用且填了密钥时才传） | llama.cpp 正式 flag；本程序自己的 /health、/metrics、/v1/models 调用会自动带 Authorization |
| CORS | 无 | `--cors-origins *`（开）/ `localhost`（关） | 查实：llama.cpp 的正式 flag 是 `--cors-origins`（默认 `*`，PR #25655 引入，另有 `--cors-methods`/`--cors-headers`/`--cors-credentials`），2026-07 已合并，b13132（2026-12）包含它；没有叫 `--cors` 的 flag，所以没用那个 |

## 主面板实时数据（怎么来的，不编数字）

- **当前速度**：启动参数里加了 `--metrics`，每 2 秒取 `/metrics` 的 `llamacpp:tokens_predicted_total` 增量 ÷ 时间；空闲增量为 0 就显示 0 tok/s；`/metrics` 未开启（501）显示 “—”。不编造。
- **运行时间**：健康检查通过那一刻起计时，暂停期间不计。
- **GPU 使用率**：每 2 秒跑 `nvidia-smi --query-gpu=utilization.gpu,memory.used`。
- **内存使用**：WMI `Win32_OperatingSystem` 的总内存 − 空闲内存，显示 “已用 GB / 总 GB”。
- **暂停/继续**：用 `NtSuspendProcess` / `NtResumeProcess`（P/Invoke）挂起/恢复 llama-server.exe 进程；暂停时状态显示“已暂停”，显存/内存保持占用。
- **内存不足自动降低配置**：启动时若总内存 < 48GB，自动把上下文压到 4096、`-ngl` 压到 20、`--n-cpu-moe` 提到 30，并写日志；用户 128GB 机器上不会触发。

## 配置兼容

- `%APPDATA%\Qwen4Deploy\config.json` 新增全部 v2 字段；旧版文件（只有 LlamaDir/ModelFile/MmprojFile/Host/Port/ModelAlias/Profile/Threads）能照常读，缺失字段按新默认值补齐（旧调优版的 32768 上下文和 `-cmoe` 一律按新证据降到 4096 / `--n-cpu-moe 20`）。
- 日志默认位置改为 `%APPDATA%\Qwen4Deploy\logs\deploy.log`（旧版在 `%APPDATA%\Qwen4Deploy\deploy.log`）；llama-server 日志仍在 `%APPDATA%\Qwen4Deploy\llama-server.log`。

## 与 mockup 的差异（诚实说明）

- Mockup 里的 iOS 风格开关，在 WinForms 里用 CheckBox 实现（功能相同，外观是标准复选框）。
- 界面缩放改的是窗口尺寸与基准字号，个别固定尺寸的控件不会等比放大。
- 深色主题是简单的深色配色，不是逐控件的完整换肤。
- 语言只有简体中文，下拉里也只有这一项。
- 除此之外 mockup 里的功能都已实现，没有为省事删掉任何一项。

## v2.1 更新日志（2026-12-10，修复两个用户上报的 bug）

程序：`../Qwen4-35B-一键部署.exe`（v2.1：89,088 字节 / 87 KB，PE32+ GUI x86-64），构建 `dotnet build -c Release` **0 警告 0 错误**。只改了 `Config.cs`、`MainForm.cs`（`WriteLog` 改 public，供设置窗口记自动填充日志）、`SettingsForm.cs`；服务端参数、预设、其他功能一律没动。

**Bug 1：设置模型名称后也保存不了，一直报“模型名称不能为空”**
- 根因：旧配置/损坏配置里的 `ModelAlias` 可能是空串，`Load` 只在“键缺失”时给默认值，空串会原样读进来；设置窗口读到空就显示空，保存时又被 `ReadDraftFromControls` 里的硬报错挡住，死循环。
- 修复（三层兜底，模型名称再也不会挡保存）：
  1. `Config.Load` 合理性钳制里加：`ModelAlias` 为空/空白时填 `qwen4-35b-a3b`。
  2. `SettingsForm.LoadFromDraft` 里：`draft.ModelAlias` 为空时先填默认值再显示到输入框。
  3. `ReadDraftFromControls` 里：原来的硬报错 `MessageBox("模型名称不能为空") + return false` 改成自动填 `qwen4-35b-a3b`、写一行 WARN 日志（“模型名称为空, 已自动填为 qwen4-35b-a3b。”）、继续保存。其他校验保留：主模型文件不存在、启用 API 密钥但密钥为空、启用视觉模型但 mmproj 不存在，仍会挡保存并提示。

**Bug 2：高级参数显示错值——CPU 线程 1、批处理 4、最大并发 3、微批 1（正确默认应为 16 / 2048 / 2 / 128）**
- 根因有两条：
  1. **加载时序 bug**：`LoadFromDraft` 里设置调优/保守单选框会触发 `CheckedChanged` → `ApplyPresetToDraft` → `ReadDraftFromControls`，在高级页控件还没从配置加载时就把界面上的初始值（TrackBar/NumericUpDown 默认 1 左右）又读回 `draft`，把正确配置覆盖掉；“恢复默认”也是同样路径被抵消——`CopyDraft` 刚把默认值写进 `draft`，`LoadFromDraft` 的单选框事件又把界面旧值读回来。
  2. **滚轮误触**：高级页在可滚动面板里，滚轮滑过 NumericUpDown / TrackBar 会直接改值（1/4/3/1 就是这么来的），改完一点保存就写进了 `config.json`，下次打开还是错的。
- 修复：
  1. `CopyDraft` 不再用 `JavaScriptSerializer` 序列化往返，改成逐字段直接赋值（全部 36 个字段，见 `SettingsForm.CopyDraft`），恢复默认与首次配置向导都经这条路。
  2. 加 `loading` 标记：`LoadFromDraft` 期间忽略预设单选框与局域网复选框的事件，加载完再恢复，根治加载时序覆盖。
  3. `Config.Load` 加钳制，损坏/过期配置再也产生不出错值：线程数 <1 或 >32 → 16；批处理 <1 或 >8192 → 2048；微批 <1 或 >4096 → 128；最大并发 <1 或 >16 → 2；上下文不在 4096/8192/16384/32768/65536/131072 中 → 4096；`--n-cpu-moe` 0-40、MTP 深度 1-3、端口、模型名称的旧钳制保留；请求超时另加 >3600 → 120（防设置窗口打开时越界崩溃）。
  4. 滚轮拦截：`numBatch`、`numUBatch`、`numMaxConc`、`numNCpuMoe`、`numPort`、`numTimeout`、`trkThreads` 都加 `MouseWheel` 处理（`HandledMouseEventArgs.Handled = true`），滚动页面不再改值，键盘输入与微调按钮仍可用。
  5. 线程数标签：保持原有行为不变——值是 16 时显示“自动 (16)”，其他值显示“N 线程”，16 的含义没有改。
- **高级参数正确默认值（没变过，一直在 `Config.cs` 里）**：上下文 4096、GPU 卸载层数 999（自动）、MoE 开 + 前 20 层放内存、MTP 开 + 深度 1、CPU 线程 16、批处理 `-b` 2048、最大并发 `-np` 2、微批 `-ub` 128、内存不足自动降低配置开。调优预设：4K 上下文、`-ngl 999`、`--n-cpu-moe 20`、MTP 深度 1；保守预设：4K 上下文、`-ngl 20`、不用 MoE、不用 MTP。上下文 4096 是因为 8GB 卡上 32K 只会更慢；`--n-cpu-moe 20` 是因为部分卸载比 `-cmoe`（全放内存）快约 60%。

## 重要说明：未在 Windows 上实跑

- 本机是 Linux，**WinForms 界面无法运行验证**，只做了编译通过 + 二进制字符串核对。UI 布局、设置窗口、托盘、暂停/继续、实时数据轮询在真机上是首次跑。
- 第一次在用户 Windows 上双击前，先停掉旧 PowerShell 工具跑着的服务（占着 8080 端口），再跑新 exe。
- 如遇问题，把 `%APPDATA%\Qwen4Deploy\logs\deploy.log` 和 `%APPDATA%\Qwen4Deploy\llama-server.log` 发回定位。

## v2.2 更新日志（2026-12-10，启动失败：双击 exe 没反应、无窗口、无进程）

程序：`../Qwen4-35B-一键部署.exe`（v2.2：91,136 字节 / 89 KB，PE32+ GUI x86-64），构建 `dotnet build -c Release` **0 警告 0 错误**。只改了 `Program.cs`、`MainForm.cs`（构造函数建目录容错）；服务端参数、预设、其他功能一律没动。另附 `../Qwen4-35B-一键部署.exe.config`（构建输出自带的 supportedRuntime 声明，exe 本身不依赖它也能启动，随包附带只是保险）和 `../启动诊断.bat`。

**交付文件核查（先排除文件损坏）**：v2.1 交付的 exe 经核查是完好的——89,088 字节，SHA-256 与构建输出 `bin/Release/net48/Qwen4Deploy.exe` 完全一致，`file` 确认 PE32+ GUI .NET 程序集。`Qwen4Deploy.exe.config` 构建输出里一直有，但 v2 也没随包发、照样能跑，所以缺 config 不是启动失败的原因。

**代码审查结论：没有找到 v2.1 改动里必然导致启动失败的缺陷。** v2→v2.1 的改动中，启动路径上只涉及 `Config.Load` 的钳制（全部在原有的 try/catch 内，不可能向外抛异常）和 `WriteLog` 由 private 改 public（无行为变化）；`SettingsForm` 的改动（`CopyDraft`、`loading` 标记、滚轮拦截）只在打开设置窗口时才执行，启动时根本不跑。

**真正的启动缺陷（v2 就存在，v2.1 只是第一次撞上）**：`Program.Main` 原来没有任何 try/catch，也没有 `AppDomain.UnhandledException` / `Application.ThreadException` 处理。WinExe 程序没有控制台，`new MainForm()` 构造函数里任何异常都会直接杀掉进程——没有窗口、没有报错、任务管理器里也没有进程，和用户描述的现象完全一致。构造函数里唯一没被包住的抛点是 `Directory.CreateDirectory(cfg.LogDir)`：如果配置里存的日志目录建不出来（例如 mockup 里的 `C:\QwenTool\logs`，写 C 盘根目录要管理员权限；或该路径已被占用成文件），就会抛 `UnauthorizedAccessException`/`IOException` → 构造函数抛 → 进程静默退出。其他启动步骤都已核查过是安全的：`AppConfig.Load` 全程 try/catch；`IsSystemDark` 的注册表读有 try/catch；`WriteLog` 的文件写有 try/catch；字体缺失时 .NET 会自动替换不会抛；`GetChatUrl`/`GetApiUrl` 只是字符串拼接；`BuildUi`/`BuildTray` 只建控件；统计定时器只在窗口显示后才触发。

**v2.2 修复**：
1. `Program.cs` 重写：整个启动过程包 try/catch；安装 `AppDomain.CurrentDomain.UnhandledException` 和 `Application.ThreadException` 处理；致命异常先写 `%APPDATA%\Qwen4Deploy\startup-error.log`（类型 + 消息 + 完整堆栈），再弹框“启动失败”显示错误和日志路径，绝不静默退出。
2. 启动跟踪：每步写 `%APPDATA%\Qwen4Deploy\startup.log`（带时间戳：Main 进入 → 正在创建主窗口 → 主窗口已创建 → 进入消息循环 → 正常关闭；失败时记一行原因）。写日志的辅助方法自身绝不抛异常。
3. `MainForm` 构造函数：建目录改成容错版 `TryCreateDir`，`cfg.LogDir` 建不出来就回退到 `%APPDATA%\Qwen4Deploy\logs` 再试一次，建目录失败不再能杀掉启动。
4. `启动诊断.bat`（UTF-8 BOM + `chcp 65001`）：显示 exe 路径和大小、从命令行启动 exe、退出后显示 ERRORLEVEL、自动打出 `startup-error.log` 内容，最后 pause 等用户看完。

**用户操作（新版）**：先停掉旧程序占着 8080 的服务；把 `Qwen4-35B-一键部署.exe`、`Qwen4-35B-一键部署.exe.config`、`启动诊断.bat` 放在同一个文件夹；双击 `启动诊断.bat` 跑一次——如果还是没窗口，把窗口里显示的错误码和 `%APPDATA%\Qwen4Deploy\startup-error.log` 的内容发回，就能定位到具体是哪一行抛的异常。如果怀疑是配置文件坏了，可先删除 `%APPDATA%\Qwen4Deploy\config.json` 再启动（程序会用默认值重建）。

## v2.4 更新日志（2026-12-10，设置窗口“← 设置”返回键没作用）

程序：`../Qwen4-35B-一键部署.exe`（v2.4：92,160 字节 / 90 KB，PE32+ GUI x86-64），构建 `dotnet build -c Release` **0 警告 0 错误**。只改了 `SettingsForm.cs`；服务端参数、预设、默认值、其他功能一律没动。

**问题**：设置窗口左上角的“← 设置”只是两个普通 Label（标题 + 副标题“修改配置后需重新启动服务”），没有挂 Click 处理，点上去什么都不做。

**修复**：
1. 标题和副标题都挂上 Click 处理，点它们和点 [取消] 一样：丢弃未保存的改动并关闭设置窗口（`DialogResult.Cancel` + `Close()`，不保存）。
2. 标题鼠标悬停时变手型光标，文字加下划线，明确表示可点；副标题也是手型光标。
3. 顺带核查了设置窗口其他可点控件：左侧四个导航按钮（常规/模型与引擎/服务与 API/高级设置）、“查看高级参数”链接、“导出诊断信息”“清除日志”链接、重新运行首次配置向导链接、复制/生成/显示密钥、测试连接等按钮，全部都已接好处理，没有其他死控件。

## v2.3 更新日志（2026-12-10，API 密钥看不见、没法复制）

程序：`../Qwen4-35B-一键部署.exe`（v2.3：91,648 字节 / 89.5 KB，PE32+ GUI x86-64），构建 `dotnet build -c Release` **0 警告 0 错误**。只改了 `SettingsForm.cs`；服务端参数、预设、默认值、其他功能一律没动。

**问题**：设置 → 服务与 API 里，API 密钥框是 `UseSystemPasswordChar = true` 的密码框，点 [生成] 后只显示一串圆点，没有显示/隐藏开关，也没有复制按钮，用户拿不到刚生成的密钥。

**修复**：
1. 密钥行新增 [显示]/[隐藏] 切换按钮：点一下在明文和圆点之间切换，按钮文字同步变“显示”/“隐藏”。默认遮住。
2. 新增 [复制密钥] 按钮：点一下把密钥复制到剪贴板，弹窗只确认“API 密钥已复制。”，不把密钥写进弹窗；密钥框为空时提示先点 [生成]。
3. 点 [生成] 后自动明文显示新密钥（按钮文字变“隐藏”），并全选文本，Ctrl+C 也能直接复制。
4. 布局：密钥框宽度 280→200，同一行依次是 [生成][显示][复制密钥]，不超出 API 配置卡片（640 宽）。“启用 API 密钥验证”取消勾选时，密钥框和三个按钮一起禁用（原来只禁密钥框和 [生成]）。
5. 打开设置窗口时密钥默认恢复遮住状态。密钥不写入任何日志、诊断导出或主日志框，只在点 [保存并应用] 时照常存进 config.json。

## v2.5 更新日志（2026-12-10，高级设置新增“每会话有效上下文”提示）

程序：`../Qwen4-35B-一键部署.exe`（v2.5：93,696 字节 / 91.5 KB，PE32+ GUI x86-64），构建 `dotnet build -c Release` **0 警告 0 错误**。只改了 `SettingsForm.cs`；默认值、服务端参数、其他功能一律没动。

**问题**：用户一次请求 17000 tokens，llama-server 报错 `request (17000 tokens) exceeds the available context size (2048 tokens)`。原因是上下文 4096 会被最大并发 2 平分，每会话实际只有 2048 tokens，而程序里从不显示这个数，报错看起来莫名其妙。

**修复**：高级设置 → 资源限制卡片底部新增一只读提示标签，实时显示“每会话有效上下文 = 上下文 ÷ 最大并发 = X tokens（约 Y 汉字）”，Y ≈ X × 1.5（≥1 万时按“万汉字”显示）。上下文下拉或最大并发改变时立即更新；打开设置、切换调优/保守预设、点恢复默认时也会重新计算。最大并发 > 1 时标签变琥珀色并追加警告：“N 个并发平分上下文，每会话只有 X tokens，超长提示词会报 exceed_context_size 错误；只用一个会话时把最大并发改成 1。”标签只显示，不参与保存。

## v2.6 更新日志（2026-12-10，每会话上下文估算改按 KB 显示）

程序：`../Qwen4-35B-一键部署.exe`（v2.6：93,184 字节 / 91 KB，PE32+ GUI x86-64），构建 `dotnet build -c Release` **0 警告 0 错误**。只改了 `SettingsForm.cs` 的 `UpdateCtxPerSlotLabel`；默认值、服务端参数、其他数字、其他功能一律没动。

**问题**：用户要求 v2.5 新增的“每会话有效上下文”提示里，括号内的估算改按 KB 显示，不再按汉字数。

**修复**：主数字仍是 tokens（llama-server 实际用的单位，报错信息里也是它）。括号内改成 UTF-8 体积估算：tokens × 1.5 汉字/token × 3 字节/汉字 ÷ 1024，即 tokens × 4.5 ÷ 1024 KB；100 KB 以下保留 1 位小数，100 KB 以上取整。例：2048 tokens → 约 9.0 KB；32768 tokens → 约 144 KB。琥珀色警告文字其他部分不变。

## v2.7 更新日志（2026-12-10，上下文长度下拉改按 KB 显示）

程序：`../Qwen4-35B-一键部署.exe`（v2.7：94,208 字节 / 92 KB，PE32+ GUI x86-64），构建 `dotnet build -c Release` **0 警告 0 错误**。只改了 `SettingsForm.cs`；内部存储、服务端参数、预设、默认值、其他功能一律没动。

**问题**：用户继 v2.6 之后再次要求按 KB 显示，这次是上下文长度下拉本身（原来只显示 4096 / 8192 / 16384 / 32768 / 65536 / 131072 tokens）。

**修复**：
1. 下拉选项改成 KB 为主、tokens 在括号里：`18 KB (4096 tokens)`、`36 KB (8192 tokens)`、`72 KB (16384 tokens)`、`144 KB (32768 tokens)`、`288 KB (65536 tokens)`、`576 KB (131072 tokens)`（换算：KB = tokens × 1.5 汉字 × 3 字节 ÷ 1024）。下拉框加宽到 180（下拉列表宽 210），长标签不被截断。
2. 下标就是真值来源：新增 `ContextTokens` / `ContextLabels` 映射数组和 `SelectedContextTokens()`，加载、保存、每会话提示全部走下标映射，绝不解析标签文字（旧的 `int.TryParse(cmbContext.Text)` 已删除——它会把 KB 数误当成 tokens）。
3. 加载时按最接近的一档选中，非标准值自动回写成该档，保证显示与存值一致。
4. v2.6 的每会话提示同步翻转成 KB 优先：`每会话有效上下文 = X KB（Y tokens）`，琥珀色并发警告其他文字不变。
5. 内部仍存 tokens：`Config.Context` 不变，调优/保守预设仍是 4096 tokens，传给 llama-server 的 `-c` 参数也不变。诊断信息里的上下文仍显示 tokens（服务端实际单位）。

## v3.0 更新日志（2026-12-11，界面重排 + 三档预设 + 多密钥 + 一键检查）

改了 `Config.cs`、`MainForm.cs`、`SettingsForm.cs`、`Program.cs`，新增 `Models.cs`、`Logo.cs`。`csproj` 不用改（SDK 风格自动收录新文件）。

**1. 主界面重新设计**
- 头部加 logo（`Logo.cs` 用 GDI+ 现画：圆角方块 + 白色 Q 字环 + 琥珀色圆点），窗口图标和托盘图标都用它，不依赖任何外部图片资源。
- **状态和按钮左右对调**：左边"服务状态"卡，右边"操作"卡。
- **删掉"暂停/继续"和"关闭"两个按钮**，只留一个大按钮：停止时显示"▶ 启动"（绿），运行中显示"■ 停止"（红），启动过程中显示"✕ 取消启动"（灰）。暂停/继续用 `NtSuspendProcess` 挂起进程，本身是冷门功能，删掉后状态机从 4 态简化成 3 态（stopped / starting / running），也顺手消掉了"暂停时进程还在占显存"这类困惑。
- 操作卡显示当前预设和说明，点"更改运行预设…"直接跳到设置的高级设置页。
- 布局改用 `ClientSize` 计算（原来用 `Size` 含标题栏，底栏会被裁掉）。

**2. 多个 API 密钥**
- 密钥从单个字符串改成列表：每个密钥有**名称**、密钥值、启用勾选框。名称只给用户认人用，不传给服务端。
- 传给 llama-server 时优先用 `--api-key-file`（写 `%APPDATA%\Qwen4Deploy\api-keys.txt`，**密钥不进命令行**，任务管理器和日志里都看不到）；启动时用 `--help` 探测引擎是否支持这个 flag，不支持就退回逗号分隔的 `--api-key k1,k2`。
- 密钥不允许含逗号、空格、引号（多个密钥靠逗号分隔）。生成密钥改用 `RandomNumberGenerator`（原来是 `Random`）。
- 旧配置的单个 `ApiKey` 字符串会自动迁移成一条名为"默认密钥"的记录。

**3. 运行预设移进高级设置，改成 性能 / 标准 / 效率**
- 三档各存一份自己的参数（`Perf` / `Std` / `Eco`），在某一档改的参数只属于那一档，切走再切回来还在。
- 出厂默认：
  | | 上下文 | -ngl | MoE | MTP | 线程 | -b | -ub | 并发 | 自动降配 |
  |---|---|---|---|---|---|---|---|---|---|
  | 性能 | 4096 | 999 | 开, 前 20 层放内存 | 开, 深度 2 | 16 | 2048 | 256 | 1 | 关 |
  | 标准 | 4096 | 999 | 开, 前 20 层放内存 | 开, 深度 1 | 16 | 2048 | 128 | 2 | 开 |
  | 效率 | 4096 | 20 | 关 | 关 | 8 | 1024 | 128 | 1 | 开 |
- **"恢复默认"只恢复当前选中的那一档**，另外两档不动。底部另一个入口改名叫"恢复全部出厂设置"，那个才是全量重置（保留模型路径）。
- 旧配置的 `tuned` 映射成"标准"、`conservative` 映射成"效率"，扁平参数写进当前那一档。
- `cfg.Context` / `cfg.Ngl` 等访问器指向当前预设，其余代码不用改。

**4. 模型与引擎页新增"一键检查"**
- 点一下逐项检查：主模型文件大小、视觉模型、推理引擎、引擎版本、**CUDA 运行库（真的查 cudart64_*.dll / cublas64_*.dll，不再是"exe 存在就算 CUDA 可用"）**、显卡、内存、模型所在磁盘剩余空间、端口、密钥。
- 全部通过显示绿色"✓ 检查通过"，否则显示红色"✗ N 项未通过"，每项单独一行带 ✓/✗ 和原因。检查用的是界面上的当前值，不用已保存的配置。

**5. 顺手修掉的高危缺陷（评审发现）**
- **密钥不再写进日志**：启动命令写日志前会把 `--api-key "..."` 抹成 `***`。
- **启动失败/超时后会杀掉进程**（原来界面显示"已停止"，进程却还占着内存和端口）。
- **只杀自己启动的那个 PID**（原来会把机器上所有 `llama-server.exe` 一起杀掉）。
- **去掉输出流与文件释放的竞态**（原来在 `Exited` 里 Dispose 写文件对象，异步读回调可能正在写，会抛在线程池线程上导致崩溃）。
- **单实例互斥**（原来双开两个窗口会互相抢端口、互相杀进程）。
- **删掉托盘"退出（服务继续跑）"**：父进程退出后管道读端关闭，子进程写日志会失败，这个菜单项的承诺站不住。
- **HttpClient 改静态复用**（原来每 2 秒新建一个），单次超时用 `CancellationToken` 控制。
- **外部进程探测统一带超时**（原来 `ReadToEnd` 在 `WaitForExit` 之前阻塞，nvidia-smi 挂住会让状态面板永久冻结）。
- **tok/s 解析失败时保持 -1 显示"—"**（原来会变成 0 冒充"0 tok/s"），去掉"上一轮均速"回退，加了平滑。
- **zip 解压加路径穿越校验**；配置保存改成"写临时文件再替换"；日志超过 8MB 自动轮转；读日志尾部不再整文件进内存；运行期异常不再弹"启动失败"误导用户删配置。
- 设置窗口里"请求超时"改名"连接测试超时"（它本来就只作用于本程序自己的连接测试，不是服务端参数）。

**构建状态（2026-12-11 更新）**：已用便携版 .NET SDK 8.0.404 实际编译通过，`dotnet build -c Release` 为 **0 警告 0 错误**，产物是 PE32+ / AMD64 的 .NET Framework 4.8 程序集（AssemblyVersion 3.0.0.0），无需安装 .NET 运行时即可在 Win10/11 上双击运行。**但图形界面尚未在真机点击验证**，建议首次运行时按上面第 4 项做一遍一键检查。

## v3.0.1 更新日志（2026-12-11，API 密钥即时自动保存）

- 设置窗口"服务与 API → API 密钥"里，**添加 / 更新选中 / 删除选中 / 勾选启用 / 开关"启用 API 密钥验证"** 都会立刻落盘，不再需要点 [保存并应用]。
- 实现方式：`SettingsForm.AutoSaveKeys()` → `MainForm.SaveApiKeysNow(keys, apiKeyEnabled)`。后者只改 `cfg.ApiKeys` 与 `cfg.ApiKeyEnabled` 两项并 `cfg.Save()`，**不碰设置窗口里其它还没保存的草稿**，所以点 [取消] 不会把未保存的改动一起写进去，也不会丢掉已添加的密钥。
- 密钥文件 `api-keys.txt` 同步重写；没有任何可用密钥时删除该文件，不留旧密钥在磁盘上。
- 加载配置 / 重建列表期间用 `loading` + `suppressKeySave` 两个标记屏蔽自动保存，避免一打开设置窗口就写一次配置。
- 按钮右侧新增状态标签：绿色"✓ 已保存 (N 个)"、橙色"⚠ 已保存, 无可用密钥"、红色"✗ 保存失败"；服务在跑时追加"重启生效"（**不自动重启**，避免打断正在用的会话）。
- 编译：.NET SDK 8.0.404 / net48 / Release，0 警告 0 错误，AssemblyVersion 3.0.1.0，123,904 字节。

## v3.1 更新日志（2026-12-11，模型通用化 + 多引擎）

**新增 `Engines.cs`：把"引擎相关的东西"抽成一层 `IInferenceEngine`**

| 抽象点 | llama.cpp | ollama | vLLM |
|---|---|---|---|
| 可执行文件 | `llama-server.exe` | `ollama.exe` | `vllm.exe` |
| 模型形态 | 单个 `.gguf` 文件 | 模型标签 (需 `ollama pull`) | HF 目录或 HF 模型名 |
| 健康检查 | `/health` | `/` | `/health` |
| tok/s 指标 | `llamacpp:tokens_predicted_total` | 无 (显示 "—") | `vllm:generation_tokens_total` |
| 密钥 | `--api-key-file` / `--api-key` | 无内置鉴权 (会警告) | `--api-key` (只接受一个) |
| 视觉模型 | `--mmproj` | 不适用 | 不适用 |
| 自动下载 | 支持 | 不支持 | 不支持 |
| 额外 | — | 监听地址走环境变量 `OLLAMA_HOST` | `--gpu-memory-utilization` / `--tensor-parallel-size` |

主窗口只保留与引擎无关的部分（进程启停、硬件探测、日志、托盘、端口检测、密钥管理）。
引擎目录留空或里面没有 exe 时，会按 PATH 找可执行文件。

**模型通用化**

- 新增 `AppConfig.Engine`（llamacpp / ollama / vllm），设置页"模型与引擎"顶部可选。
- PLE 表放内存 (`-ot per_layer_token_embd=CPU`) 从"恒定传入"改成开关 `PleEnabled`，默认开（Qwen4 需要），换别的模型可关。
- 采样参数 `--temp / --top-p / --top-k / --min-p` 从写死改成可配置（高级设置 → 模型能力与采样）。
- 新增"附加命令行参数" `ExtraArgs`，原样拼到命令行末尾，给换模型/换引擎留出口。
- "自动查找"不再只认文件名含 `Qwen4-35B-A3B`：任何 `.gguf` 都算候选（排除 mmproj / LoRA），优先当前模型所在目录，其次按体积从大到小。
- 模型名校验不再回落到写死的 `qwen4-35b-a3b`，改为 `AppConfig.DeriveAlias(模型路径)`。
- 窗口标题、托盘提示、桌面快捷方式名、诊断信息头去掉 Qwen4 字样，改成通用文案。
- "一键检查"按引擎类型检查：ollama 查标签而不是文件、vLLM 查目录/模型名、非 llama.cpp 不再要求引擎目录里有 cudart、ollama 启用密钥会直接判为不通过。
- `TestModelFile` 不再假设"Q4_K_M 应约 38.6GB"。

**其余**：`RedactArgs` 的正则放宽到 `--api-key xxx`（不带引号）也能脱敏；启动日志多打一行引擎名。
编译：.NET SDK 8.0.404 / net48 / Release，0 警告 0 错误，AssemblyVersion 3.1.0.0。

**未实跑**：ollama 与 vLLM 的参数只按官方文档拼装，没有在真机上验证过；首次切换引擎请先点"一键检查"并看启动日志里的命令。

## v3.2 更新日志（2026-12-11，ollama 一键部署）

**新增 `OllamaSetup.cs`：按需下载 + 进度 + 一键部署**

官方 `ollama-windows-amd64.zip` 有 1.74 GB，但里面 CUDA v12 / CUDA v13 / Vulkan 是三个**互相独立**的目录。
下载器先只读 zip 末尾 9 KB 的中央目录，再用 HTTP Range 逐个文件取用得上的那部分：

| 方案 | 实际下载量 | 适用 |
|---|---|---|
| 仅 CPU | 约 31 MB | 没有独立显卡 |
| Vulkan | 约 43 MB | A 卡 / 核显 |
| CUDA v12 | 约 1.06 GB | GTX/RTX 10~40 系（CUDA 13 已不支持 Maxwell/Pascal/Volta，老卡必须用 v12） |
| CUDA v13 | 约 0.70 GB | RTX 50 系 / Blackwell |

- **自动推荐**：先 `nvidia-smi` 读显卡型号，再按上表选方案；非 NVIDIA 显卡走 Vulkan；也可以在下拉里手动指定。
- **断点续传**：每个文件先下成 `.part`，中断后重跑会接着下；已经下好且大小对得上的文件直接跳过。
- **逐块重试 + 多源轮换**：4 MB 一块，同一源失败两次就换下一个源（直连 GitHub → gh-proxy.com → ghfast.top）。GitHub 在国内经常 502，镜像又不稳，所以必须能轮换。
- **CRC32 校验**：每个文件解出来后对一遍校验和，不匹配就删掉重下。
- **界面实时显示**：百分比、已下/总量、**当前速度**（最近 6 秒滑动窗口）、**预计剩余时间**；随时可以取消。

**一键部署**（设置 → 模型与引擎 → 选 ollama → 「ollama 一键部署」卡片）

`引擎 (没有就按显卡下最优方案)` → `启动 ollama serve 并等健康检查` → `模型 (本机没有就 /api/pull，带进度)` → `空 prompt 预加载进内存`。

- 「模型标签」下拉框列出**本机已经装好的模型**（直接读 `%USERPROFILE%\.ollama\models\manifests` 目录树，**不调用 `ollama list`** —— 它连不上服务时会自己偷偷拉起一个 server）。
- 「检测已装」会去找已经装好的 ollama（`%LOCALAPPDATA%\Programs\Ollama`、Program Files、PATH），找到就填进引擎目录，不会重新下载。
- 「导入GGUF」把本地 `.gguf` 用 `ollama create` 导入成 ollama 模型（只在本程序的服务已经跑着时调用 CLI，避免拉起野生进程）。
- 模型下载走 `POST /api/pull` 的 NDJSON 流，按层累加 `total`/`completed` 算进度与速度。

**其它修复**

- 「一键检查」里 ollama 的模型项从"填了就算过"改成**真的查本机有没有这个模型**；引擎项支持"目录留空走 PATH / 已装在别处"。
- 引擎版本解析跳过 `Warning:` 开头的行，取含 `version` 的那一行（ollama 第一行总是"连不上服务"的警告）。
- ollama 的 GPU 运行库检查改为看 `lib/ollama/cuda_v12|cuda_v13|vulkan` 目录是否存在。

编译：.NET SDK 8.0.404 / net48 / Release，0 警告 0 错误，AssemblyVersion 3.2.0.0。

**未实跑**：设置窗口的新卡片没有在真机上点击验证；下载器逻辑用独立的测试程序跑过一遍（见下）。

### v3.2 补充：实测结果与一个环境变量坑

用独立测试程序（`.build-tools/olltest`，直接编译 `OllamaSetup.cs` + `Engines.cs` + `Config.cs` + `Models.cs`）在本机实测：

| 环节 | 结果 |
|---|---|
| 推荐方案 | 检测到 `NVIDIA GeForce RTX 3050 Laptop GPU` → CUDA v12 ✔ |
| 列已装模型 | 3 个（deepseek-r1:1.5b / 7b、nomic-embed-text:latest），带体积 ✔ |
| 按需下载 CPU 版 | 32 个文件 / 29.9 MB，66 秒，CRC32 全部通过，**没有下整个 1.74 GB** ✔ |
| 下到的 `ollama.exe --version` | `client version is 0.40.21` ✔ |
| `ollama serve` + `GET /` | 200 就绪 ✔ |
| `POST /api/pull`（已装模型） | NDJSON 解析正常 ✔ |
| 空 prompt 预加载 + `/api/ps` | 模型已加载 ✔ |
| 预加载不存在的标签 | 返回 `model 'qwen4-35b-a3b' not found`，界面可直接显示 ✔ |

**踩到的坑（已修）**：本机环境变量里同时有 `HTTPS_PROXY` 和 `https_proxy`（只差大小写）。
.NET 的 `ProcessStartInfo.EnvironmentVariables` 取值时会抛 `ArgumentException`，更糟的是它内部会把建了一半的字典留在
`StartInfo` 里，`Process.Start` 随后把这个**残缺的环境块**当成子进程的完整环境传下去 —— 实测 ollama 既拿不到
`OLLAMA_HOST`（去监听默认的 11434），又因为缺 `SystemRoot` 报
`socket: The requested service provider could not be loaded or initialized`。
修法：新增 `ProcEnv`（Engines.cs），检测到大小写重复的键就**完全不碰** `psi.EnvironmentVariables`，
改成临时改本进程环境变量、启动完立刻还原。

同时把所有访问本机模型服务的 `HttpClient` 改成 `UseProxy = false`（装了系统代理的机器上会被劫持）；
下载类的 `HttpClient` 仍然走系统代理。

---

## v3.3 — 界面重做 + "选哪个引擎就显示哪个引擎的配置页"

### 架构改动

| 改动 | 之前 | 现在 |
|---|---|---|
| 样式 | 每个窗口各写各的颜色 / 坐标 | 新增 `UiKit.cs`: 统一配色、字体、圆角卡片、按钮工厂、主题、缩放 |
| 引擎配置 | 一个"模型与引擎"页塞全部控件, 靠禁用按钮表达差异 | 三个引擎各一块面板 (`pnlLlama` / `pnlOllama` / `pnlVllm`), 点哪张引擎卡片就只显示哪块 |
| 启动 | 设置页的"一键部署"会顺手启动服务 | 设置页**只配置**, 启动 / 停止只在主界面那一个按钮 |
| 缩放 | 只放大窗口, 控件不动 (1.5 倍时布局全乱) | `UiKit.CaptureScale` / `ApplyScale` 按原始值等比缩放位置、大小、字体、圆角 |

新增 `UiKit.cs`:
- `CardPanel` — 自绘圆角矩形 + 细边框, 主题切换时自动换色。
- `EngineTile` — 引擎选择卡片 (名称 + 一句话说明, 选中时主题色描边)。
- `UiKit.ApplyTheme` — 只给 Tag 里标了角色的控件上色, 状态徽章 / 彩色按钮不会被主题冲掉。
- `UiKit.CaptureScale` / `ApplyScale` / `ReleaseScale` — 永远基于 100% 时记录的原值缩放, 反复调用不会累积误差。

### 设置页不再启动服务

ollama 的 `/api/pull` 和 `ollama create` 必须有服务端在跑, 但设置页不该启动主服务。新增
`OllamaTempServer` (OllamaSetup.cs):

- 随机空闲端口起一个 `ollama serve`, 等 `GET /` 通了再用, 用完 `Dispose` 立刻杀掉。
- 主服务已经在跑且引擎就是 ollama 时直接复用主服务, 不重复起进程。
- 出口全部走 `ProcEnv.Set` (沿用 v3.2 修好的大小写重复环境变量方案)。

`MainForm` 的三个方法随之改签名:
`PullOllamaModelAsync(dir, tag, …)` / `ImportOllamaGgufAsync(dir, gguf, name, …)` /
`OneClickOllamaAsync` → `ConfigureOllamaAsync` (去掉启动服务与预加载两步)。

预加载挪到主界面: `OnStartAsync` 成功后, 引擎是 ollama 就后台 `PreloadOllamaInBackground`,
第一次聊天不用等模型加载。

### 其它

- 三个引擎在本窗口里各记一份模型 / 引擎目录 (`modelCache` / `dirCache`), 切换引擎不丢值;
  保存时只写当前选中的那个引擎。
- vLLM 面板不会把 llama.cpp 的 `.gguf` 路径带过去; ollama 面板在配置目录里没有
  `ollama.exe` 时自动换成实际装了的那份。
- API 地址 / 聊天地址从 Label 改成只读 TextBox (可以直接选中复制)。
- CPU 线程数从 TrackBar 换成 NumericUpDown, 和其它参数风格统一。
- 设置窗口主题即时预览, 关窗口时还原 `UiKit.Dark`, 点 [取消] 不会把主界面染色。
- 一键检查跑完自动滚到结果卡片。

### 实测 (`.build-tools/uishot` 外壳, 引用全部源文件编译)

| 项 | 结果 |
|---|---|
| 编译 | Release / net48, 0 警告 0 错误, AssemblyVersion 3.3.0.0 |
| 主界面 / 设置四页 / 三个引擎面板 | 截图逐张看过, 无错位、无截断 |
| 深色主题 + 125% / 浅色 + 150% | 控件等比缩放正确 |
| 设置页「一键检查」 | 正常出结果 (本机无模型文件 → 4 项未通过, 符合预期) |
| `OllamaTempServer` | 用已装的 ollama 0.5.7 起在随机端口, `/api/tags` 正常返回; 关闭后主服务状态仍是 `stopped` ✔ |

**未实跑**: 设置页的下载 / 导入按钮没有点 (会真的下模型); 引擎卡片点击是用反射触发事件验证的。

---

## v3.3.1 — 修复"打开设置就丢 API 密钥" + 删掉重复按钮

### Bug: 启用密钥验证时, 打开设置窗口会把已保存的密钥清空

根因是 `loading` 标志被中途冲掉:

`LoadFromDraft()` 开头 `loading = true`, 中间调用 `LoadPanelFromCache()` 和 `UpdatePresetUi()`,
这两个方法各自 `loading = true; ... finally { loading = false; }` —— **把外层的 loading 提前置回了 false**。
于是后面 `chkApiKey.Checked = draft.ApiKeyEnabled` 触发的 `CheckedChanged → AutoSaveKeys()` 不再被拦截,
而此时 `lvKeys` 还没执行 `RebuildKeyList()` (列表是空的), `SyncKeysFromList()` 就把空列表写回了
`owner.SaveApiKeysNow()` → 主配置和磁盘上的密钥被清空。

只在"已启用密钥验证"时触发 (未启用时 Checked 赋值不产生事件), 与用户反馈完全吻合。

修法:
- `LoadPanelFromCache` / `UpdatePresetUi` 改为保存并还原外层的 `loading` 值。
- `LoadFromDraft` 全程加 `suppressKeySave = true` 作双保险。

### 其它

- 删除底部按钮栏里的「恢复当前预设默认」——与高级设置页「运行预设」卡片里的
  「恢复此预设默认值」功能完全重复, 保留页面内那个 (挨着三个预设单选, 语境更清楚)。
- 新增 `TryAdoptPendingKey()`: 点 [保存并应用] 时, 密钥框里若有没加进列表的内容会自动补上,
  避免"填了却忘了点 [添加]"导致密钥丢失。

### 实测 (`.build-tools/uishot` 外壳)

| 项 | 结果 |
|---|---|
| 编译 | Release / net48, 0 警告 0 错误, 3.3.1 |
| 复现脚本 (修复前) | 第 1 次打开加 1 个密钥并落盘 → 第 2 次打开列表 0 项, 关闭后主配置密钥数归 0 ✗ |
| 同一脚本 (修复后) | 第 2 次打开列表 1 项, 关闭后主配置密钥数仍为 1 ✔ |
| 底部按钮栏 | 截图确认只剩「恢复全部出厂设置 / 取消 / 保存并应用」, 无重叠 |

测试期间写入的测试密钥已清除, 用户原 `config.json` 已从备份还原, `api-keys.txt` 已删除。

---

## v3.4.0 — 产品改名 Qwen4Deploy → LLMDeck

为了让项目能发到 GitHub（名字不带具体模型/引擎），正式改名 **LLMDeck**。
**代码命名空间仍是 `Qwen4Deploy`**（按用户选择，只改产品名与仓库名，不动命名空间，减少风险）。

| 位置 | 改动 |
|---|---|
| `Qwen4DeployApp.csproj` | `AssemblyName` → `LLMDeck`（产物 `LLMDeck.exe` / `LLMDeck.exe.config`），`Description` 改为 "LLMDeck — 本地大模型部署控制台 (llama.cpp / ollama / vLLM)"，版本 3.4.0 |
| `Config.cs` | 配置目录 `%APPDATA%\Qwen4Deploy` → `%APPDATA%\LLMDeck`；新增 `LegacyConfigDir` 与 `MigrateLegacyDir()` |
| `Program.cs` | 启动第一步调用 `AppConfig.MigrateLegacyDir()`；`DiagDir` 改为复用 `AppConfig.ConfigDir`；单实例 Mutex → `LLMDeck_SingleInstance`；提示文案与 `%APPDATA%` 路径 |
| `MainForm.cs` | 窗口标题 / 头部大标题 / 托盘提示 → `LLMDeck`；诊断信息抬头；桌面快捷方式 → `LLMDeck.lnk`；开机启动注册表项 → `LLMDeck`（并自动删除旧的 `Qwen4Deploy` 项）；User-Agent → `LLMDeck/3.4` |
| `OllamaSetup.cs` | 下载用 User-Agent → `LLMDeck/3.4` |
| `SettingsForm.cs` | 标题 → "LLMDeck 设置 — …" |

### 配置迁移（关键）

`AppConfig.MigrateLegacyDir()`：仅当新目录不存在、旧目录存在时执行；把旧目录的
`config.json` / `startup.log` / `api-keys.txt` 与 `logs\` 全部复制到新目录，已存在的同名文件不覆盖。
**旧目录原样保留**，出问题可以回退。

### 实测

| 项 | 结果 |
|---|---|
| 编译 | Release / net48，0 警告 0 错误，产物 `LLMDeck.exe`（203,776 字节） |
| 改名残留 | 除 `LegacyConfigDir` 与旧注册表项清理外，源码中已无用户可见的 `Qwen4Deploy` |
| 界面 | 截图确认窗口标题与头部大标题均为 LLMDeck，布局无异常 |
| 配置迁移 | 清空新目录后运行真实 exe：`%APPDATA%\LLMDeck\config.json` 生成且可正常解析，字段与原配置一致；旧目录完好保留 ✔ |

测试期间临时改过 `AutoStartService`，已从备份还原；`%APPDATA%\LLMDeck` 测试目录已删除，用户环境回到改动前状态。

### 发布

`LLMDeck-v3.4.0-Release/`（LLMDeck.exe + LLMDeck.exe.config + 使用说明.txt + 构建说明.md）+ 同名 zip。

---

## v3.4.1 — 修复"点了停止却提示模型还在跑"的假提示

`HideToTray()` 里 `ShowBalloonTip` 和 `WriteLog` 写死了"模型服务还在跑 / 模型继续跑",
不管 `serverStatus` 是什么。当用户从没成功启动过服务(模型文件/引擎 exe 缺失)时,
点关闭窗口缩到托盘仍弹"模型继续跑",让人误以为停止按钮失效。

修法: 用 `serverStatus == "running" || "starting"` 判断,只在真的在跑时才这么说;
否则显示"当前没有运行中的模型服务"。关闭确认框的 [否] 选项文案同步改为按状态生成。

实测: 编译 Release/net48, 0 警告 0 错误, 版本 3.4.1。

---

## v3.4.2 — 加固"停止" + exe 文件图标

### Bug: 点了停止, 界面显示已停止, 但服务还在跑

根因: `StopServer()` 只杀 `serverProc` 里记录的 PID, 且 `if (p == null) return;` —— 当服务不是"本次进程启动的"(比如程序重启过、服务是上次/手动启动的), `serverProc` 为 null, 停止什么都不做, 但界面照常显示"已停止"。另外 `p.Kill()` 只杀单进程, 若引擎派生了子进程会残留。

修法:
- `KillProcessTree(pid)` 用 `taskkill /PID x /T /F` 杀整棵进程树, 失败退回 `Process.Kill()`。
- `KillStaleEngineOnPort(skipPid)` 用 `netstat -ano -p TCP` 反查配置端口的监听 PID, 再用 WMI 拿映像名, 只杀映像名 == 当前引擎 exe (vLLM 是 python*) 的残留进程。局限在"我的端口 + 我的引擎名", 不误伤其它项目。
- 两步都做, PID 记录和端口兜底互为补充。netstat/taskkill 的输出格式已在本机确认。

### exe 图标

- 新增 `app.ico`: 用 `.build-tools/icogen` 引用 `Logo.cs`, 把现有 logo 导出成 16/24/32/48/64/128/256 七尺寸的 PNG-in-ICO (支持透明)。
- csproj 加 `<ApplicationIcon>app.ico</ApplicationIcon>` + `<None Include="app.ico" />`。
- 验证: 解析 exe 的 PE 资源目录, 含 RT_ICON(3) 与 RT_GROUP_ICON(14) ✔。窗口/托盘图标原本就有 (`Logo.GetIcon()`)。

### 实测

编译 Release/net48, 0 警告 0 错误, 版本 3.4.2, exe 204,800 字节, 内嵌图标确认。
停止加固逻辑未在本机真机跑服务验证(无模型文件), 但命令语法与解析格式已确认。

---

## v3.5.0 — 预设改名高/中/低 + 默认值随显存自适应

### 需求
用户要求: 把截图那套配置设为默认; 性能/标准/效率 → 高/中/低; 默认用"高"; 并思考 5090 是否满足。

### 分析: 5090 不满足旧默认
35B-A3B 是 MoE 模型, "MoE 专家放内存"(`--n-cpu-moe N`)是给小显存机器兜底的 —— 显存装不下才把专家分流到系统内存,
代价是每次推理都要走 PCIe 从内存读专家权重。RTX 5090 (32GB) 放得下整个模型, 再分流只会变慢。
用户选择方案: **默认值随显存自适应**。

### 改动
- `Models.ProfileParams`:
  - 字段初值改为截图那套 (小显存"高"档基准): Context 32768 / Ngl 999 / MoE on / NCpuMoe 40 / MTP on / 深度 1 / UBatch 256 / np 1 / autoLower false。
  - 工厂方法加显存参数 `ForProfile(profile, vramGb)` / `Performance(vramGb)` / `Standard(vramGb)` / `Efficiency(vramGb)`; `BigVramGb=20.0` 门槛。
  - 大显存高档: NCpuMoe=0, np=2, Context=65536, MTP 深度 2; 中档 NCpuMoe=0/np=3/Context=32768; 低档 Ngl=999/Context=16384。
- `Config`:
  - 默认档 `standard` → `performance`(高)。
  - 新增运行时字段 `RuntimeVramGb`(不进 ToDictionary, 不序列化)。
  - `ProfileName`: performance→高, standard→中, efficiency→低。
  - `ResetActiveProfile()` 传 RuntimeVramGb; 新增 `ResetAllProfilesToDefaults()`。
- `MainForm`:
  - 新增 `DetectVramGb()`(nvidia-smi + WMI 回退, 快速); 构造函数在 Load 前同步检测, 全新配置按显存重置三档并保存。
  - OnShown 用完整自检结果校正 RuntimeVramGb。
  - `ProfileDescription` 改高/中/低措辞。
- `SettingsForm`: radio 文字改高/中/低; 描述更新; 恢复默认确认框显示检测到的显存与将采用的档位。
- `README.md`: 中英双语预设说明改为 High/Balanced/Eco + 显存自适应卖点。

### 兼容性
内部 id (performance/standard/efficiency) 不变, 老配置照常加载; 老配置不会被自动覆盖, 需用户主动点"恢复此预设默认值"才套用新默认。

### 实测 (`.build-tools/uishot` 外壳, 引用全部源文件)
| 项 | 结果 |
|---|---|
| 编译 | Release/net48, 0 警告 0 错误, 3.5.0 |
| 小显存 4GB 高档 | ctx=32768 ngl=999 moe=T nCpuMoe=40 mtp=T 深度1 ub=256 np=1 autoLower=F — 与截图一致 ✔ |
| 大显存 32GB 高档 | ctx=65536 ngl=999 nCpuMoe=0 mtp 深度2 np=2 autoLower=F ✔ |
| 中/低档大小显存差异 | 均符合设计 ✔ |
| 显示名 / 默认档 | 高/中/低, 默认 performance ✔ |
| 界面截图 | radio 显示"高/中/低", 无错位无截断 ✔ |
