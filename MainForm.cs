using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Management;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Qwen4Deploy
{
    /// <summary>
    /// 主控制面板。v3 布局: 左边状态卡, 右边操作卡, 下面运行日志。
    ///
    /// v3 改动:
    ///   - 状态与按钮左右对调; 删掉"暂停/继续"和"关闭"两个按钮, 只留一个"启动 / 停止"切换按钮。
    ///   - 头部加 logo; 托盘图标也换成 logo。
    ///   - 修掉几个高危问题: 密钥写进日志、启动失败不杀进程、无差别杀光所有 llama-server、
    ///     输出流与文件释放的竞态、每次请求 new HttpClient、外部进程探测无超时。
    /// </summary>
    public partial class MainForm : Form
    {
        // ---------- 状态 ----------
        private AppConfig cfg;
        private IInferenceEngine engine;           // 当前选中的推理引擎 (llama.cpp / ollama / vLLM)
        private Process serverProc;
        private bool allowClose = false;
        private NotifyIcon trayIcon;
        private ContextMenuStrip trayMenu;
        private ToolStripMenuItem miTrayToggle;
        private System.Windows.Forms.Timer statsTimer;
        private Icon appIcon;

        private string serverStatus = "stopped";   // stopped | starting | running
        private DateTime? serverStartTime;
        private bool statsBusy = false;
        private bool busy = false;                 // 启动流程进行中, 防重入
        private bool abortStart = false;           // 启动过程中用户点了取消
        private long lastTokensTotal = -1;
        private DateTime lastMetricsTime = DateTime.MinValue;
        private double speedSmoothed = 0;
        private double totalRamGb = 128;
        private int logWriteCount = 0;
        private bool? apiKeyFileSupported = null;  // 引擎是否支持 --api-key-file, 探测一次后缓存

        // 复用同一个 HttpClient, 每 2 秒新建一个会耗连接和句柄; 单次超时用 CancellationToken 控制
        private static readonly HttpClient SharedHttp = CreateSharedHttp();

        private static HttpClient CreateSharedHttp()
        {
            // 请求的都是本机/局域网里的模型服务, 不走系统代理 (装了代理的机器上会被劫持到代理去)
            var h = new HttpClient(new HttpClientHandler { UseProxy = false });
            h.Timeout = System.Threading.Timeout.InfiniteTimeSpan;
            return h;
        }

        // ---------- 控件 ----------
        private PictureBox picLogo;
        private Label lblTitle, lblSubtitle;
        private Button btnSettings;
        private Panel statusCard, actionCard;
        private Label lblStatusBadge, lblModelName, lblLocalUrl, lblApiAddr,
            lblSpeed, lblRuntime, lblGpu, lblMem;
        private Button btnToggle, btnOpenChat, btnCopyApi, btnOpenLog, btnPreset;
        private Label lblActionHint, lblProfile, lblProfileDesc;
        private Label lblLogTitle;
        private RichTextBox logBox;

        private readonly Size baseSize = new Size(900, 664);

        public MainForm()
        {
            Text = "LLMDeck";
            ClientSize = baseSize;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei", 9);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            BackColor = Color.FromArgb(233, 238, 243);
            try { appIcon = Logo.GetIcon(); Icon = appIcon; } catch { }

            // v3.5: 启动就同步查一次显存 (nvidia-smi 很快), 用于"按显存自适应默认值"。
            // 必须在 Load 之前判断配置文件是否存在: 全新配置才能安全地重置三档默认值。
            bool freshInstall = !File.Exists(AppConfig.ConfigFile);
            double vramGb = DetectVramGb();
            cfg = AppConfig.Load();
            cfg.RuntimeVramGb = vramGb;
            if (freshInstall && vramGb > 0)
            {
                cfg.ResetAllProfilesToDefaults();
                try { cfg.Save(); } catch { }
            }
            engine = Engines.Create(cfg.Engine);
            // 建目录失败绝不能导致启动失败 (v2.2 的教训): 失败就回退到 AppData 默认目录
            TryCreateDir(AppConfig.ConfigDir);
            if (!TryCreateDir(cfg.LogDir))
            {
                cfg.LogDir = Path.Combine(AppConfig.ConfigDir, "logs");
                TryCreateDir(cfg.LogDir);
            }
            // 单盘用户纠正: 配置里还是 D: 但本机没有 D 盘时, 自动改到 C:
            if (!Directory.Exists("D:\\"))
            {
                cfg.LlamaDir = FixDrive(cfg.LlamaDir);
                cfg.ModelFile = FixDrive(cfg.ModelFile);
                cfg.MmprojFile = FixDrive(cfg.MmprojFile);
            }

            BuildUi();
            BuildTray();
            FormClosing += OnFormClosing;
            FormClosed += OnFormClosed;
            Shown += async (s, e) => await OnShownAsync();

            ApplyTheme();
            SetUiScale(cfg.UiScale);
            WriteLog("工具已打开。配置: " + AppConfig.ConfigFile);
            UpdateStatusPanel();
        }

        private static bool TryCreateDir(string dir)
        {
            try { if (!string.IsNullOrWhiteSpace(dir)) { Directory.CreateDirectory(dir); return true; } }
            catch { }
            return false;
        }

        private static string FixDrive(string p)
        {
            if (!string.IsNullOrEmpty(p) && p.StartsWith("D:", StringComparison.OrdinalIgnoreCase))
                return "C:" + p.Substring(2);
            return p;
        }

        // ---------- 主面板 UI ----------
        private void BuildUi()
        {
            // ---- 顶栏: logo + 标题 + 设置 ----
            picLogo = new PictureBox
            {
                Location = new Point(20, 12), Size = new Size(46, 46),
                SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Transparent
            };
            try { picLogo.Image = Logo.GetBitmap(96); } catch { }
            Controls.Add(picLogo);

            lblTitle = new Label
            {
                Text = "LLMDeck", Location = new Point(78, 10),
                Size = new Size(520, 30), Font = UiKit.H1, ForeColor = UiKit.Text, Tag = UiKit.RText
            };
            lblSubtitle = new Label
            {
                Text = "llama.cpp 本地部署", Location = new Point(80, 42),
                Size = new Size(620, 20), Font = UiKit.Small, ForeColor = UiKit.SubText, Tag = UiKit.RSub
            };
            Controls.Add(lblTitle); Controls.Add(lblSubtitle);

            btnSettings = UiKit.Btn(null, "⚙  设置", 0, 0, 104, 38);
            btnSettings.Location = new Point(baseSize.Width - 104 - 20, 16);
            btnSettings.Font = new Font(UiKit.Family, 10F);
            btnSettings.Click += (s, e) => OpenSettings(null);
            Controls.Add(btnSettings);

            // ---- 左: 状态卡 ----
            statusCard = UiKit.Card(this, 16, 74, 540, 338, "服务状态");
            lblStatusBadge = UiKit.Badge(statusCard, "● 已停止", 408, 12, 116, 28,
                Color.FromArgb(228, 231, 236), Color.FromArgb(92, 100, 112));

            lblModelName = StatusRow("模型", 56, Path.GetFileName(cfg.ModelFile));
            lblLocalUrl = StatusRow("聊天地址", 88, GetChatUrl());
            lblApiAddr = StatusRow("API 地址", 120, GetApiUrl());
            lblSpeed = StatusRow("当前速度", 152, "0 tok/s");
            lblRuntime = StatusRow("运行时间", 184, "0h 0m 0s");
            lblGpu = StatusRow("显卡", 216, "—");
            lblMem = StatusRow("内存", 248, "—");

            btnOpenChat = UiKit.Btn(statusCard, "打开聊天", 16, 286, 158, 36);
            btnCopyApi = UiKit.Btn(statusCard, "复制 API 地址", 186, 286, 168, 36);
            btnOpenLog = UiKit.Btn(statusCard, "打开日志", 366, 286, 158, 36);
            btnOpenChat.Click += (s, e) => OpenUrl(GetChatUrl());
            btnCopyApi.Click += (s, e) => CopyToClipboard(GetApiUrl(), "API 地址");
            btnOpenLog.Click += (s, e) => OpenLogFolder();

            // ---- 右: 操作卡 ----
            actionCard = UiKit.Card(this, 572, 74, 312, 338, "操作");
            btnToggle = new Button
            {
                Text = "▶  启动", Location = new Point(16, 46), Size = new Size(280, 96),
                BackColor = UiKit.Success, ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat, Font = new Font(UiKit.Family, 17F, FontStyle.Bold),
                Cursor = Cursors.Hand, UseVisualStyleBackColor = false
            };
            btnToggle.FlatAppearance.BorderSize = 0;
            btnToggle.FlatAppearance.MouseOverBackColor = Color.FromArgb(34, 110, 68);
            UiKit.Round(btnToggle, 10);
            btnToggle.Resize += (s, e) => UiKit.Round(btnToggle, 10);
            btnToggle.Click += async (s, e) => await OnToggleAsync();
            actionCard.Controls.Add(btnToggle);

            lblActionHint = UiKit.Note(actionCard, "", 16, 150, 280, 38);

            actionCard.Controls.Add(new Panel
            {
                Location = new Point(16, 196), Size = new Size(280, 1),
                BackColor = UiKit.Border, Tag = UiKit.RCard
            });

            lblProfile = UiKit.Title(actionCard, "", 16, 206, 280);
            lblProfileDesc = UiKit.Note(actionCard, "", 16, 232, 280, 44);

            btnPreset = UiKit.Btn(actionCard, "更改运行预设…", 16, 290, 280, 32);
            btnPreset.Click += (s, e) => OpenSettings("advanced");

            // ---- 下方: 运行日志 ----
            lblLogTitle = UiKit.Title(this, "运行日志", 18, 424, 200);
            logBox = new RichTextBox
            {
                Location = new Point(16, 452), Size = new Size(baseSize.Width - 32, 196),
                ReadOnly = true, Font = UiKit.Mono, BorderStyle = BorderStyle.None,
                BackColor = UiKit.LogBg, ForeColor = UiKit.LogText
            };
            Controls.Add(logBox);

            statsTimer = new System.Windows.Forms.Timer { Interval = 2000 };
            statsTimer.Tick += async (s, e) => await OnStatsTickAsync();
            statsTimer.Start();

            UiKit.CaptureScale(this);
        }

        private Label StatusRow(string name, int y, string value)
        {
            var l1 = new Label
            {
                Text = name, Location = new Point(16, y), Size = new Size(120, 22),
                ForeColor = UiKit.SubText, Tag = UiKit.RSub
            };
            var l2 = new Label
            {
                Text = value, Location = new Point(140, y), Size = new Size(384, 22),
                TextAlign = ContentAlignment.MiddleRight, Font = UiKit.H3,
                ForeColor = UiKit.Text, Tag = UiKit.RText
            };
            l2.Name = "val_" + name;
            statusCard.Controls.Add(l1);
            statusCard.Controls.Add(l2);
            return l2;
        }

        private void SetStatusValue(Label l, string v)
        {
            if (InvokeRequired) { BeginInvoke(new Action(() => l.Text = v)); return; }
            l.Text = v;
        }

        // ---------- 状态面板 ----------
        private void UpdateStatusPanel()
        {
            SetStatusValue(lblModelName, Path.GetFileName(cfg.ModelFile));
            SetStatusValue(lblLocalUrl, GetChatUrl());
            SetStatusValue(lblApiAddr, GetApiUrl());
            if (InvokeRequired) { BeginInvoke(new Action(UpdateStatusPanelInner)); return; }
            UpdateStatusPanelInner();
        }

        private void UpdateStatusPanelInner()
        {
            switch (serverStatus)
            {
                case "running":
                    lblStatusBadge.Text = "● 正在运行";
                    lblStatusBadge.BackColor = UiKit.SuccessSoft;
                    lblStatusBadge.ForeColor = UiKit.Success;
                    btnToggle.Text = "■  停止";
                    btnToggle.BackColor = UiKit.Danger;
                    btnToggle.FlatAppearance.MouseOverBackColor = Color.FromArgb(168, 42, 42);
                    lblActionHint.Text = "服务正在运行。点上面的按钮停止, 停止后显存和内存会释放。";
                    break;
                case "starting":
                    lblStatusBadge.Text = "● 启动中...";
                    lblStatusBadge.BackColor = UiKit.AccentSoft;
                    lblStatusBadge.ForeColor = UiKit.Accent;
                    btnToggle.Text = "✕  取消启动";
                    btnToggle.BackColor = Color.FromArgb(120, 128, 138);
                    btnToggle.FlatAppearance.MouseOverBackColor = Color.FromArgb(100, 108, 118);
                    lblActionHint.Text = "正在加载模型 (约 10-30 秒), 加载完按钮会自动变成「停止」。";
                    break;
                default:
                    lblStatusBadge.Text = "● 已停止";
                    lblStatusBadge.BackColor = UiKit.Dark ? Color.FromArgb(52, 57, 66) : Color.FromArgb(228, 231, 236);
                    lblStatusBadge.ForeColor = UiKit.Dark ? Color.FromArgb(170, 178, 190) : Color.FromArgb(92, 100, 112);
                    btnToggle.Text = "▶  启动";
                    btnToggle.BackColor = UiKit.Success;
                    btnToggle.FlatAppearance.MouseOverBackColor = Color.FromArgb(34, 110, 68);
                    lblActionHint.Text = "服务未运行。点上面的按钮启动模型服务。";
                    break;
            }

            lblProfile.Text = "当前预设：" + AppConfig.ProfileName(cfg.Profile);
            lblProfileDesc.Text = ProfileDescription(cfg.Profile);
            lblSubtitle.Text = engine.DisplayName + " · 预设：" + AppConfig.ProfileName(cfg.Profile)
                + " · " + cfg.EffectiveHost + ":" + cfg.Port;

            if (miTrayToggle != null)
                miTrayToggle.Text = serverStatus == "stopped" ? "启动服务" : "停止服务";
        }

        private static string ProfileDescription(string profile)
        {
            if (profile == "performance")
                return "高: 吞吐优先。小显存用 MoE 分流 + 单并发; 大显存 (5090 等) 专家全放显卡 + 双并发 + 大上下文。";
            if (profile == "efficiency")
                return "低: 只卸载少量层, 关掉 MoE 与 MTP。最省显存与内存。";
            return "中: 兼顾速度与多会话, 多并发。";
        }

        private void SetStatus(string status, string logMsg = null)
        {
            serverStatus = status;
            UpdateStatusPanel();
            if (logMsg != null) WriteLog(logMsg);
            if (cfg.NotifyOnStatus && (status == "running" || status == "stopped"))
                ShowTrayBalloon(status == "running" ? "模型服务已启动" : "模型服务已停止",
                    status == "running" ? "服务就绪: " + GetChatUrl() : "模型服务已停止。");
        }

        private void ShowTrayBalloon(string title, string text)
        {
            if (trayIcon == null || !trayIcon.Visible) return;
            try { trayIcon.ShowBalloonTip(3000, title, text, ToolTipIcon.Info); } catch { }
        }

        // ---------- 托盘 ----------
        private void BuildTray()
        {
            trayIcon = new NotifyIcon { Text = "LLMDeck", Visible = false };
            try { trayIcon.Icon = appIcon ?? Logo.GetIcon(); } catch { trayIcon.Icon = SystemIcons.Application; }
            trayMenu = new ContextMenuStrip();
            var miShow = trayMenu.Items.Add("显示主窗口");
            miShow.Click += (s, e) => RestoreFromTray();
            miTrayToggle = new ToolStripMenuItem("启动服务");
            trayMenu.Items.Add(miTrayToggle);
            miTrayToggle.Click += async (s, e) => await OnToggleAsync();
            var miChat = trayMenu.Items.Add("打开聊天网页");
            miChat.Click += (s, e) => OpenUrl(GetChatUrl());
            var miCopy = trayMenu.Items.Add("复制 API 地址");
            miCopy.Click += (s, e) => CopyToClipboard(GetApiUrl(), "API 地址");
            var miShortcut = trayMenu.Items.Add("创建桌面快捷方式");
            miShortcut.Click += (s, e) => CreateDesktopShortcut();
            trayMenu.Items.Add("-");
            var miStopExit = trayMenu.Items.Add("停止服务并退出");
            miStopExit.Click += (s, e) =>
            {
                allowClose = true;
                StopServer();
                try { cfg.Save(); } catch { }
                trayIcon.Visible = false;
                Close();
            };
            trayIcon.ContextMenuStrip = trayMenu;
            trayIcon.DoubleClick += (s, e) => RestoreFromTray();
        }

        private void RestoreFromTray()
        {
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
            trayIcon.Visible = false;
        }

        private void HideToTray()
        {
            Hide();
            trayIcon.Visible = true;
            // 只有服务真的在跑 (或正在启动) 才说"模型继续跑", 否则是假提示, 会让人以为停不掉
            bool running = serverStatus == "running" || serverStatus == "starting";
            try
            {
                if (running)
                    trayIcon.ShowBalloonTip(3000, "模型服务还在跑",
                        "已隐藏到托盘, 模型仍在运行。双击图标恢复窗口, 右键可停止服务并退出。", ToolTipIcon.Info);
                else
                    trayIcon.ShowBalloonTip(3000, "LLMDeck 已最小化到托盘",
                        "当前没有运行中的模型服务。双击图标恢复窗口, 右键可退出。", ToolTipIcon.Info);
            }
            catch { }
            WriteLog(running
                ? "已隐藏到托盘, 模型继续跑 (端口 " + cfg.Port + ")。双击托盘图标恢复。"
                : "已隐藏到托盘 (当前无运行中的服务)。双击托盘图标恢复。");
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (allowClose) return;
            switch (cfg.CloseBehaviour)
            {
                case "tray":
                    e.Cancel = true;
                    HideToTray();
                    break;
                case "exit":
                    allowClose = true;
                    StopServer();
                    try { cfg.Save(); } catch { }
                    trayIcon.Visible = false;
                    break;
                default: // ask
                    e.Cancel = true;
                    bool runningNow = serverStatus == "running" || serverStatus == "starting";
                    var choice = MessageBox.Show(
                        "关掉窗口, 要怎么处理?\n\n[是] " + (runningNow ? "停止模型并" : "") + "退出程序\n"
                        + "[否] 隐藏到右下角托盘" + (runningNow ? ", 模型继续跑" : "") + "\n"
                        + "[取消] 不关, 回到窗口",
                        "关闭窗口", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                    if (choice == DialogResult.Yes)
                    {
                        allowClose = true;
                        StopServer();
                        try { cfg.Save(); } catch { }
                        trayIcon.Visible = false;
                        Close();
                    }
                    else if (choice == DialogResult.No) HideToTray();
                    else WriteLog("已取消关闭, 回到窗口。");
                    break;
            }
        }

        private void OnFormClosed(object sender, FormClosedEventArgs e)
        {
            try
            {
                if (trayIcon != null) { trayIcon.Visible = false; trayIcon.Dispose(); }
            }
            catch { }
        }

        private static void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show("打不开浏览器: " + ex.Message, "失败"); }
        }

        private void CopyToClipboard(string text, string what)
        {
            try
            {
                Clipboard.SetText(text ?? "");
                WriteLog("已复制" + what + ": " + text);
            }
            catch (Exception ex)
            {
                // 剪贴板被别的程序占用时 SetText 会抛异常, 这里必须自己吃掉, 否则会弹"程序运行出错"
                WriteLog("复制" + what + "失败: " + ex.Message, "WARN");
                MessageBox.Show("复制失败, 请手动选中复制。\n\n" + text, "复制失败");
            }
        }

        private void OpenLogFolder()
        {
            try
            {
                Directory.CreateDirectory(cfg.LogDir);
                Process.Start(new ProcessStartInfo(cfg.LogDir) { UseShellExecute = true });
            }
            catch (Exception ex) { WriteLog("打不开日志文件夹: " + ex.Message, "WARN"); }
        }

        // ---------- 设置 ----------
        public void OpenSettings(string page)
        {
            using (var dlg = new SettingsForm(cfg.Clone(), this))
            {
                if (!string.IsNullOrEmpty(page)) dlg.ShowPageByName(page);
                dlg.ShowDialog(this);
            }
            UpdateStatusPanel();
        }

        /// <summary>设置窗口点 [保存并应用] 后调用: 换配置、应用主题/缩放/开机启动, 运行中则重启服务。</summary>
        public async void ApplySettings(AppConfig newCfg)
        {
            var wasRunning = serverStatus == "running";
            cfg = newCfg;
            engine = Engines.Create(cfg.Engine);   // 引擎可能换了
            apiKeyFileSupported = null;   // 引擎目录可能换了, 重新探测
            try { cfg.Save(); }
            catch (Exception ex) { WriteLog("保存配置失败: " + ex.Message, "ERROR"); }
            ApplyTheme();
            SetUiScale(cfg.UiScale);
            ApplyAutoStartBoot();
            UpdateStatusPanel();
            WriteLog("配置已保存。");
            if (wasRunning)
            {
                WriteLog("配置已改, 正在重启服务...");
                await OnStartAsync(true);
            }
        }

        /// <summary>服务当前是否在跑 (设置窗口用它决定要不要提示"重启后生效")。</summary>
        public bool IsServiceRunning { get { return serverStatus == "running" || serverStatus == "starting"; } }

        /// <summary>
        /// 设置窗口里增删改/勾选密钥时立刻落盘: 只动密钥和"是否启用密钥验证", 不碰其它还没保存的设置。
        /// 密钥文件同步重写 (没有可用密钥就删掉, 免得旧密钥留在磁盘上)。
        /// 服务正在跑的话, 密钥要重启才生效 —— 这里不自动重启, 只写日志提示。
        /// </summary>
        public bool SaveApiKeysNow(List<ApiKeyEntry> keys, bool apiKeyEnabled)
        {
            try
            {
                var list = new List<ApiKeyEntry>();
                if (keys != null)
                    foreach (var k in keys) if (k != null) list.Add(k.Clone());
                cfg.ApiKeys = list;
                cfg.ApiKeyEnabled = apiKeyEnabled;

                var enabled = cfg.EnabledKeyValues();
                if (enabled.Count > 0) WriteApiKeyFile(enabled);
                else
                {
                    try { if (File.Exists(AppConfig.ApiKeyFile)) File.Delete(AppConfig.ApiKeyFile); } catch { }
                }

                cfg.Save();
                var running = serverStatus == "running";
                WriteLog("API 密钥已自动保存: " + enabled.Count + " 个可用"
                    + (apiKeyEnabled ? "" : " (密钥验证未启用)") + (running ? ", 重启服务后生效。" : "。"));
                UpdateStatusPanel();
                return true;
            }
            catch (Exception ex)
            {
                WriteLog("自动保存 API 密钥失败: " + ex.Message, "ERROR");
                return false;
            }
        }

        private void ApplyAutoStartBoot()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (key == null) return;
                    if (cfg.AutoStartBoot)
                        key.SetValue("LLMDeck", "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\"");
                    else if (key.GetValue("LLMDeck") != null)
                        key.DeleteValue("LLMDeck");
                    // 改名后把旧启动项清掉, 免得开机去拉已经不存在的老 exe
                    try { if (key.GetValue("Qwen4Deploy") != null) key.DeleteValue("Qwen4Deploy"); } catch { }
                }
            }
            catch (Exception ex) { WriteLog("设置开机启动失败: " + ex.Message, "WARN"); }
        }

        // ---------- 主题与缩放 ----------
        public static bool IsSystemDark()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key != null && key.GetValue("AppsUseLightTheme") is int v) return v == 0;
                }
            }
            catch { }
            return false;
        }

        private void ApplyTheme()
        {
            UiKit.Dark = cfg.Theme == "dark" || (cfg.Theme == "system" && IsSystemDark());
            BackColor = UiKit.AppBg;
            UiKit.ApplyTheme(this);
            if (lblStatusBadge != null) UpdateStatusPanelInner();
        }

        private void SetUiScale(double f)
        {
            if (f < 1.0 || f > 1.5) f = 1.0;
            Font = new Font(UiKit.Family, (float)(9 * f));
            ClientSize = new Size((int)(baseSize.Width * f), (int)(baseSize.Height * f));
            UiKit.ApplyScale(this, f);
        }

        // ---------- 日志 ----------
        public void WriteLog(string msg, string level = "INFO")
        {
            if (cfg != null)
            {
                if (cfg.KeepLog)
                {
                    try
                    {
                        var path = Path.Combine(cfg.LogDir, "deploy.log");
                        Directory.CreateDirectory(cfg.LogDir);
                        RotateLogIfNeeded(path);
                        File.AppendAllText(path,
                            "[" + DateTime.Now.ToString("HH:mm:ss") + "] [" + level + "] " + msg + "\r\n", Encoding.UTF8);
                    }
                    catch { }
                }
                if (cfg.LogLevel == "error" && level != "ERROR") return;
                if (cfg.LogLevel == "warn" && level == "INFO") return;
            }
            var line = "[" + DateTime.Now.ToString("HH:mm:ss") + "] [" + level + "] " + msg;
            if (logBox == null) return;
            if (logBox.InvokeRequired) logBox.BeginInvoke(new Action(() => AppendLog(line)));
            else AppendLog(line);
        }

        /// <summary>日志超过 8MB 就轮转一次, 避免跑久了把磁盘撑爆。</summary>
        private void RotateLogIfNeeded(string path)
        {
            try
            {
                if (++logWriteCount % 200 != 0) return;
                var fi = new FileInfo(path);
                if (!fi.Exists || fi.Length < 8L * 1024 * 1024) return;
                var bak = path + ".1";
                if (File.Exists(bak)) File.Delete(bak);
                File.Move(path, bak);
            }
            catch { }
        }

        private void AppendLog(string line)
        {
            try
            {
                logBox.AppendText(line + "\r\n");
                logBox.SelectionStart = logBox.Text.Length;
                logBox.ScrollToCaret();
            }
            catch { }
        }

        public void ClearLog()
        {
            if (logBox != null) logBox.Clear();
            try
            {
                var f = Path.Combine(cfg.LogDir, "deploy.log");
                if (File.Exists(f)) File.WriteAllText(f, "", Encoding.UTF8);
            }
            catch { }
            WriteLog("日志已清除。");
        }

        public string GetDiagnosticsText()
        {
            var sb = new StringBuilder();
            sb.AppendLine("LLMDeck 诊断信息 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("程序版本: " + System.Reflection.Assembly.GetExecutingAssembly().GetName().Version);
            sb.AppendLine("== 配置 ==");
            sb.AppendLine("引擎: " + engine.DisplayName + " (" + cfg.Engine + ") | 目录: " + cfg.LlamaDir
                + " | 版本: " + (GetEngineVersion(cfg.LlamaDir, cfg.Engine) ?? "未找到"));
            sb.AppendLine("模型: " + (engine.NeedsModelFile ? cfg.ModelFile : cfg.ModelAlias));
            sb.AppendLine("视觉模型: " + (cfg.VisionEnabled && engine.SupportsVision ? cfg.MmprojFile : "(未启用)"));
            sb.AppendLine("当前预设: " + AppConfig.ProfileName(cfg.Profile) + " (" + cfg.Profile + ")");
            sb.AppendLine("  上下文 " + cfg.Context + " | -ngl " + cfg.Ngl
                + " | MoE " + (cfg.MoeEnabled ? "--n-cpu-moe " + cfg.NCpuMoe : "关闭")
                + " | MTP " + (cfg.MtpEnabled ? "开, 深度 " + cfg.MtpNMax : "关闭")
                + " | PLE " + (cfg.PleEnabled ? "开" : "关"));
            sb.AppendLine("  线程 " + cfg.Threads + " | -b " + cfg.BatchSize + " | -ub " + cfg.UBatch + " | 并发 " + cfg.MaxConcurrent);
            sb.AppendLine("  采样 temp " + cfg.Temp + " | top-p " + cfg.TopP + " | top-k " + cfg.TopK + " | min-p " + cfg.MinP);
            if (!string.IsNullOrWhiteSpace(cfg.ExtraArgs)) sb.AppendLine("  附加参数: " + cfg.ExtraArgs);
            if (cfg.Engine == "vllm")
                sb.AppendLine("  vLLM 显存占用 " + cfg.VllmGpuMemUtil + " | 张量并行 " + cfg.VllmTpSize);
            sb.AppendLine("地址: " + GetChatUrl() + " | API: " + GetApiUrl() + " | 模型名: " + cfg.ModelAlias);
            sb.AppendLine("API 密钥: " + (cfg.ApiKeyEnabled
                ? "已启用, " + cfg.EnabledKeyValues().Count + " 个可用 (密钥内容不导出)" : "(未启用)"));
            sb.AppendLine("状态: " + serverStatus);
            sb.AppendLine("== 最近 200 行日志 ==");
            try
            {
                foreach (var l in ReadTail(Path.Combine(cfg.LogDir, "deploy.log"), 200)) sb.AppendLine(l);
            }
            catch (Exception ex) { sb.AppendLine("(读日志失败: " + ex.Message + ")"); }
            sb.AppendLine("== llama-server 日志尾部 50 行 ==");
            try
            {
                foreach (var l in ReadTail(AppConfig.ServerErrLog, 50)) sb.AppendLine(l);
            }
            catch (Exception ex) { sb.AppendLine("(读日志失败: " + ex.Message + ")"); }
            return sb.ToString();
        }

        /// <summary>只读文件尾部 N 行, 内存占用恒定 (大日志不会把内存撑爆)。</summary>
        private static List<string> ReadTail(string path, int n)
        {
            var q = new Queue<string>(n + 1);
            if (!File.Exists(path)) return q.ToList();
            using (var sr = new StreamReader(path, Encoding.UTF8, true))
            {
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    q.Enqueue(line);
                    if (q.Count > n) q.Dequeue();
                }
            }
            return q.ToList();
        }

        private string HealthHost() { return cfg.EffectiveHost == "0.0.0.0" ? "127.0.0.1" : cfg.EffectiveHost; }
        private string GetChatUrl() { return "http://" + HealthHost() + ":" + cfg.Port; }
        private string GetApiUrl() { return GetChatUrl() + "/v1"; }

        // ---------- HTTP ----------
        private async Task<HttpResponseMessage> SendAsync(string url, int timeoutSec, string bearer)
        {
            using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec)))
            {
                var req = new HttpRequestMessage(HttpMethod.Get, url);
                if (!string.IsNullOrWhiteSpace(bearer))
                    req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + bearer);
                return await SharedHttp.SendAsync(req, cts.Token);
            }
        }

        private async Task<string> GetTextAsync(string url, int timeoutSec, string bearer)
        {
            using (var r = await SendAsync(url, timeoutSec, bearer))
            {
                r.EnsureSuccessStatusCode();
                return await r.Content.ReadAsStringAsync();
            }
        }

        private async Task<bool> TestServerHealthAsync(int timeoutSec)
        {
            try
            {
                using (var r = await SendAsync(GetChatUrl() + engine.HealthPath, timeoutSec, cfg.FirstEnabledKey()))
                    return r.IsSuccessStatusCode;
            }
            catch { return false; }
        }

        public bool IsServerRunningOnPort(int port)
        {
            return serverProc != null && !serverProc.HasExited && cfg.Port == port &&
                (serverStatus == "running" || serverStatus == "starting");
        }

        /// <summary>测试端口与连接: 服务通则查 /health, 否则查端口是否空闲。</summary>
        public async Task<bool> TestConnectionAsync(string host, int port, string apiKey, bool keyEnabled, int timeoutSec)
        {
            var baseUrl = "http://" + (host == "0.0.0.0" ? "127.0.0.1" : host) + ":" + port;
            try
            {
                using (var r = await SendAsync(baseUrl + engine.HealthPath, timeoutSec,
                    keyEnabled ? apiKey : null))
                {
                    if (r.IsSuccessStatusCode) { WriteLog("连接测试: 服务正常 " + baseUrl); return true; }
                }
            }
            catch { }
            try
            {
                var l = new TcpListener(IPAddress.Loopback, port);
                l.Start(); l.Stop();
                WriteLog("连接测试: 端口 " + port + " 空闲, 服务未启动。");
                return true;
            }
            catch
            {
                WriteLog("连接测试失败: 端口 " + port + " 被占用且服务无响应。", "ERROR");
                return false;
            }
        }

        // ---------- 启动时自检 + 自动启动 ----------
        private async Task OnShownAsync()
        {
            var hw = await Task.Run(() => GetHardwareInfo());
            totalRamGb = hw.RamGb > 0 ? hw.RamGb : 128;
            var diskTxt = string.Join(" | ", hw.Disks.Select(d => d.Item1 + ": 剩余 " + d.Item2 + "GB"));
            WriteLog("CPU: " + hw.Cpu + " | 内存: " + hw.RamGb + "GB | 显卡: " + hw.Gpu + " " + hw.VramGb + "GB | " + diskTxt);

            // v3.5: 构造函数已同步查过显存; 这里用完整自检结果校正 (通常一致)。
            if (hw.VramGb > 0) cfg.RuntimeVramGb = hw.VramGb;
            WriteLog("引擎: " + engine.DisplayName + " | " + (engine.NeedsModelFile ? "模型检查: " + TestModelFile(cfg.ModelFile) + " | 路径: " + cfg.ModelFile : "模型: " + cfg.ModelAlias));
            var ver = await Task.Run(() => GetEngineVersion(cfg.LlamaDir, cfg.Engine));
            WriteLog(ver != null ? engine.DisplayName + ": " + ver
                : engine.DisplayName + " 未找到 (" + engine.ExeName + "), 请在设置里填好引擎目录" + (engine.SupportsAutoDownload ? "或点 [自动下载]。" : "。"),
                ver != null ? "INFO" : "WARN");
            UpdateStatusPanel();
            if (cfg.MinimizeToTray) HideToTray();
            if (cfg.AutoStartService)
            {
                string why;
                if (IsEngineReady(out why))
                {
                    WriteLog("程序启动后自动启动模型服务...");
                    await OnStartAsync(true);
                }
                else WriteLog("自动启动跳过: " + why + ", 请打开设置检查。", "WARN");
            }
        }

        // ---------- 外部进程 (统一带超时, 不会把界面卡死) ----------
        private static bool RunProcess(string exe, string args, int timeoutMs, out string stdout, out string stderr)
        {
            stdout = "";
            stderr = "";
            try
            {
                var psi = new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                var wd = Path.GetDirectoryName(exe);
                if (!string.IsNullOrEmpty(wd)) psi.WorkingDirectory = wd;

                using (var p = new Process { StartInfo = psi })
                {
                    var so = new StringBuilder();
                    var se = new StringBuilder();
                    p.OutputDataReceived += (s, e) => { if (e.Data != null) { lock (so) so.AppendLine(e.Data); } };
                    p.ErrorDataReceived += (s, e) => { if (e.Data != null) { lock (se) se.AppendLine(e.Data); } };
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch { }
                        return false;
                    }
                    try { p.WaitForExit(); } catch { }   // 等异步读收尾
                    lock (so) stdout = so.ToString();
                    lock (se) stderr = se.ToString();
                    return true;
                }
            }
            catch { return false; }
        }

        // ---------- 硬件检测 ----------
        /// <summary>只查显存 GB (nvidia-smi), 失败回退 WMI; 查不到返回 0。构造函数里同步调用, 要快。</summary>
        private static double DetectVramGb()
        {
            try
            {
                string so, se;
                if (RunProcess("nvidia-smi", "--query-gpu=memory.total --format=csv,noheader,nounits", 6000, out so, out se))
                {
                    foreach (var line in so.Split('\n'))
                    {
                        var digits = Regex.Replace(line, @"[^\d.]", "");
                        double mb;
                        if (double.TryParse(digits, out mb) && mb > 0)
                            return Math.Round(mb / 1024, 1);
                    }
                }
            }
            catch { }
            try
            {
                using (var s = new ManagementObjectSearcher(
                    "SELECT AdapterRAM FROM Win32_VideoController WHERE Name LIKE '%NVIDIA%'"))
                    foreach (ManagementObject o in s.Get())
                    {
                        double ram = Convert.ToDouble(o["AdapterRAM"]);
                        if (ram > 0 && ram < 64L * 1024 * 1024 * 1024)
                            return Math.Round(ram / (1024.0 * 1024 * 1024), 1);
                        try { o.Dispose(); } catch { }
                    }
            }
            catch { }
            return 0;
        }

        private class HwInfo
        {
            public string Cpu = "未知", Gpu = "未知";
            public double RamGb, VramGb;
            public List<Tuple<string, double>> Disks = new List<Tuple<string, double>>();
        }

        private HwInfo GetHardwareInfo()
        {
            var info = new HwInfo();
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Name FROM Win32_Processor"))
                    foreach (ManagementObject o in s.Get())
                    { info.Cpu = (o["Name"] ?? "").ToString().Trim(); break; }
            }
            catch { }
            try
            {
                double total = 0;
                using (var s = new ManagementObjectSearcher("SELECT Capacity FROM Win32_PhysicalMemory"))
                    foreach (ManagementObject o in s.Get())
                        total += Convert.ToDouble(o["Capacity"]);
                info.RamGb = Math.Round(total / (1024.0 * 1024 * 1024), 1);
            }
            catch { }
            try
            {
                string so, se;
                if (RunProcess("nvidia-smi", "--query-gpu=name,memory.total --format=csv,noheader", 10000, out so, out se))
                {
                    var parts = so.Split(',');
                    if (parts.Length >= 2)
                    {
                        info.Gpu = parts[0].Trim();
                        var digits = Regex.Replace(parts[1], "[^0-9]", "");
                        double mb;
                        if (double.TryParse(digits, out mb)) info.VramGb = Math.Round(mb / 1024, 1);
                    }
                }
            }
            catch { }
            if (info.VramGb <= 0)
            {
                try
                {
                    using (var s = new ManagementObjectSearcher(
                        "SELECT Name, AdapterRAM FROM Win32_VideoController WHERE Name LIKE '%NVIDIA%'"))
                        foreach (ManagementObject o in s.Get())
                        {
                            info.Gpu = (o["Name"] ?? "").ToString().Trim();
                            var ram = Convert.ToDouble(o["AdapterRAM"]);
                            if (ram > 0 && ram < 64L * 1024 * 1024 * 1024)
                                info.VramGb = Math.Round(ram / (1024.0 * 1024 * 1024), 1);
                            break;
                        }
                }
                catch { }
            }
            try
            {
                using (var s = new ManagementObjectSearcher(
                    "SELECT DeviceID, FreeSpace FROM Win32_LogicalDisk WHERE DriveType=3"))
                    foreach (ManagementObject o in s.Get())
                    {
                        var letter = (o["DeviceID"] ?? "").ToString().TrimEnd(':');
                        var free = Math.Round(Convert.ToDouble(o["FreeSpace"]) / (1024.0 * 1024 * 1024), 1);
                        info.Disks.Add(Tuple.Create(letter, free));
                    }
            }
            catch { }
            return info;
        }

        private static List<string> GetLocalFixedDrives()
        {
            var drives = new List<string>();
            try
            {
                using (var s = new ManagementObjectSearcher(
                    "SELECT DeviceID FROM Win32_LogicalDisk WHERE DriveType=3"))
                    foreach (ManagementObject o in s.Get())
                        drives.Add((o["DeviceID"] ?? "").ToString());
            }
            catch
            {
                foreach (var d in DriveInfo.GetDrives())
                    if (d.DriveType == DriveType.Fixed) drives.Add(d.Name.TrimEnd('\\'));
            }
            return drives;
        }

        /// <summary>GPU 使用率 + 显存占用 (nvidia-smi, 失败返回 null)。</summary>
        private Tuple<double, double> GetGpuUsage()
        {
            try
            {
                string so, se;
                if (!RunProcess("nvidia-smi",
                    "--query-gpu=utilization.gpu,memory.used --format=csv,noheader,nounits", 5000, out so, out se))
                    return null;
                var parts = so.Split(',');
                double util, usedMb;
                if (parts.Length >= 2 && double.TryParse(parts[0].Trim(), out util)
                    && double.TryParse(parts[1].Trim(), out usedMb))
                    return Tuple.Create(util, Math.Round(usedMb / 1024, 1));
            }
            catch { }
            return null;
        }

        /// <summary>系统内存已用 GB / 总 GB。</summary>
        private Tuple<double, double> GetMemoryUsage()
        {
            try
            {
                using (var s = new ManagementObjectSearcher(
                    "SELECT TotalVisibleMemorySize, FreePhysicalMemory FROM Win32_OperatingSystem"))
                    foreach (ManagementObject o in s.Get())
                    {
                        var totalKb = Convert.ToDouble(o["TotalVisibleMemorySize"]);
                        var freeKb = Convert.ToDouble(o["FreePhysicalMemory"]);
                        return Tuple.Create(
                            Math.Round((totalKb - freeKb) / 1024.0 / 1024, 0),
                            Math.Round(totalKb / 1024.0 / 1024, 0));
                    }
            }
            catch { }
            return Tuple.Create(0.0, totalRamGb);
        }

        private static double FreeGbOf(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return -1;
                var root = Path.GetPathRoot(Path.GetFullPath(path));
                if (string.IsNullOrEmpty(root)) return -1;
                var di = new DriveInfo(root);
                return Math.Round(di.AvailableFreeSpace / (1024.0 * 1024 * 1024), 1);
            }
            catch { return -1; }
        }

        // ---------- 模型查找 ----------
        private static void CollectGguf(string dir, int depth, List<FileInfo> out_)
        {
            if (depth < 0 || !Directory.Exists(dir)) return;
            try
            {
                foreach (var f in new DirectoryInfo(dir).GetFiles("*.gguf"))
                    out_.Add(f);
                if (depth > 0)
                    foreach (var sub in Directory.GetDirectories(dir))
                        CollectGguf(sub, depth - 1, out_);
            }
            catch { }
        }

        /// <summary>
        /// 扫盘找模型, 同步版 (会卡界面, 设置窗口里请用 FindModelFileAsync)。
        /// 不再只认 Qwen4: 任何 .gguf 都算候选 (排除 mmproj / LoRA), 优先当前模型所在目录, 其次按体积从大到小。
        /// </summary>
        public string FindModelFile()
        {
            // 注意: 这里不能按"已保存的引擎"提前返回 —— 设置窗口里可能刚换成 llama.cpp 还没应用。
            // 按钮是否可用由设置窗口按界面上选中的引擎决定。
            var candidates = new List<string>();
            var searchDirs = new List<string>();
            try
            {
                if (!string.IsNullOrWhiteSpace(cfg.ModelFile))
                {
                    var cur = Path.GetDirectoryName(cfg.ModelFile);
                    if (!string.IsNullOrEmpty(cur)) searchDirs.Add(cur);
                }
            }
            catch { }
            searchDirs.AddRange(new[]
            {
                @"C:\models", @"D:\models", @"E:\models", @"C:\Qwen4", @"D:\Qwen4", @"E:\Qwen4",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Desktop"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents")
            });
            foreach (var d in searchDirs)
            {
                if (!Directory.Exists(d)) continue;
                WriteLog("查找模型: 正在扫 " + d + " ...");
                var found = new List<FileInfo>();
                CollectGguf(d, 2, found);
                foreach (var f in found
                    .Where(f => !IsMmprojOrLora(f.Name))
                    .OrderByDescending(f => f.Length))
                {
                    if (f.FullName.Contains("recompute")) candidates.Insert(0, f.FullName);
                    else candidates.Add(f.FullName);
                }
            }
            if (candidates.Count == 0)
            {
                foreach (var drv in GetLocalFixedDrives())
                {
                    WriteLog("查找模型: 正在扫 " + drv + @"\ (只扫根目录, 跳过网络盘)...");
                    try
                    {
                        foreach (var f in new DirectoryInfo(drv + "\\").GetFiles("*.gguf"))
                            if (!IsMmprojOrLora(f.Name)) candidates.Add(f.FullName);
                    }
                    catch { }
                    if (candidates.Count > 0) break;
                }
            }
            var uniq = candidates.Distinct().ToList();
            if (uniq.Count > 0)
            {
                WriteLog("查找模型: 找到 " + uniq.Count + " 个候选, 用第一个 (优先当前目录, 其次体积最大): " + uniq[0]);
                return uniq[0];
            }
            WriteLog("查找模型: 常见目录和各个盘根目录里都没有 .gguf, 请点 [浏览...] 手动选。", "WARN");
            return null;
        }

        private static bool IsMmprojOrLora(string name)
        {
            return name.StartsWith("mmproj", StringComparison.OrdinalIgnoreCase)
                || name.IndexOf("LoRA", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public Task<string> FindModelFileAsync()
        {
            return Task.Run(() => FindModelFile());
        }

        public string FindMmprojFile(string modelFile)
        {
            if (!string.IsNullOrEmpty(modelFile) && File.Exists(modelFile))
            {
                var dir = Path.GetDirectoryName(modelFile);
                foreach (var name in new[] { "mmproj-F16.gguf", "mmproj-BF16.gguf", "mmproj-F32.gguf" })
                {
                    var p = Path.Combine(dir, name);
                    if (File.Exists(p)) return p;
                }
                var found = new List<FileInfo>();
                CollectGguf(dir, 2, found);
                var f = found.FirstOrDefault(x => x.Name.StartsWith("mmproj", StringComparison.OrdinalIgnoreCase));
                if (f != null) return f.FullName;
            }
            if (File.Exists(cfg.MmprojFile)) return cfg.MmprojFile;
            return null;
        }

        private static string TestModelFile(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "未找到模型文件";
            var gb = Math.Round(new FileInfo(path).Length / (1024.0 * 1024 * 1024), 2);
            if (gb < 0.5) return "文件只有 " + gb + "GB, 疑似下载不完整";
            return "OK (" + gb + "GB)";
        }

        // ---------- 引擎版本 ----------
        /// <summary>
        /// 按引擎类型读版本号。目录留空时按 PATH / 常见安装位置找。
        /// ollama 的 --version 第一行常常是 "Warning: could not connect to a running Ollama instance",
        /// 所以跳过 Warning 开头的行, 优先取含 "version" 的那一行。
        /// </summary>
        public static string GetEngineVersion(string engineDir, string engineId)
        {
            try
            {
                var exeName = Engines.Create(engineId).ExeName;
                string exe = null;
                if (!string.IsNullOrWhiteSpace(engineDir))
                {
                    var p = Path.Combine(engineDir, exeName);
                    if (File.Exists(p)) exe = p;
                }
                if (exe == null && engineId == "ollama") exe = OllamaSetup.FindInstalledEngineExe();
                if (exe == null) exe = OllamaSetup.FindExeOnPath(exeName);
                if (exe == null) return null;
                string so, se;
                if (!RunProcess(exe, "--version", 15000, out so, out se)) return "已安装 (版本号读不到)";
                string fallback = null;
                foreach (var raw in (so + "\n" + se).Split('\n'))
                {
                    var t = raw.Trim();
                    if (t.Length == 0) continue;
                    if (t.StartsWith("Warning", StringComparison.OrdinalIgnoreCase)) continue;
                    if (t.IndexOf("version", StringComparison.OrdinalIgnoreCase) >= 0) return t;
                    if (fallback == null) fallback = t;
                }
                return fallback ?? "已安装 (版本号读不到)";
            }
            catch { return "已安装 (版本号读不到)"; }
        }

        /// <summary>旧接口: 只查 llama.cpp。</summary>
        public static string GetLlamaServerVersion(string llamaDir)
        {
            return GetEngineVersion(llamaDir, "llamacpp");
        }

        /// <summary>真的检查引擎目录里有没有 CUDA 运行库 (不是"exe 存在就算 CUDA 可用")。</summary>
        public static bool HasCudaDlls(string llamaDir)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(llamaDir) || !Directory.Exists(llamaDir)) return false;
                return Directory.GetFiles(llamaDir, "cudart64_*.dll").Length > 0
                    || Directory.GetFiles(llamaDir, "cublas64_*.dll").Length > 0;
            }
            catch { return false; }
        }

        /// <summary>引擎是否支持 --api-key-file (密钥不进命令行, 更安全)。探测一次后缓存。只对 llama.cpp 有意义。</summary>
        private bool SupportsApiKeyFile()
        {
            if (apiKeyFileSupported.HasValue) return apiKeyFileSupported.Value;
            apiKeyFileSupported = false;
            try
            {
                if (engine.Id != "llamacpp") return false;
                var exe = Path.Combine(cfg.LlamaDir, "llama-server.exe");
                if (!File.Exists(exe)) return false;
                string so, se;
                if (RunProcess(exe, "--help", 15000, out so, out se))
                {
                    var all = so + se;
                    apiKeyFileSupported = all.IndexOf("api-key-file", StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch { }
            return apiKeyFileSupported.Value;
        }

        /// <summary>引擎可执行文件的完整路径; 引擎目录留空或里面没有 exe 时, 退回到裸文件名 (交给 PATH 解析)。</summary>
        private string ResolveEngineExe()
        {
            var dir = cfg.LlamaDir;
            if (!string.IsNullOrWhiteSpace(dir))
            {
                var p = Path.Combine(dir, engine.ExeName);
                if (File.Exists(p)) return p;
            }
            return engine.ExeName;
        }

        /// <summary>引擎与模型是否就绪 (自动启动前判断用)。</summary>
        private bool IsEngineReady(out string why)
        {
            why = "";
            var exe = ResolveEngineExe();
            if (Path.IsPathRooted(exe) && !File.Exists(exe))
            {
                why = "找不到 " + exe;
                return false;
            }
            if (engine.NeedsModelFile && !File.Exists(cfg.ModelFile))
            {
                why = "找不到模型文件 " + cfg.ModelFile;
                return false;
            }
            return true;
        }

        private void WriteApiKeyFile(List<string> keys)
        {
            var sb = new StringBuilder();
            foreach (var k in keys) sb.AppendLine(k.Trim());
            Directory.CreateDirectory(AppConfig.ConfigDir);
            File.WriteAllText(AppConfig.ApiKeyFile, sb.ToString(), new UTF8Encoding(false));
        }

        private class Asset { public string Name, Url; public long Size; }

        public async Task InstallLlamaCppAsync(string destDir)
        {
            WriteLog("开始下载 llama.cpp CUDA 版, 目标: " + destDir);
            WriteLog("注意: CUDA 版要下两个 zip 才完整: 主程序 + cudart 运行库, 缺 cudart 会报缺 cudart64_12.dll / cublas64_12.dll。");
            Directory.CreateDirectory(destDir);
            var toDownload = new List<Asset>();
            try
            {
                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
                {
                    http.DefaultRequestHeaders.Add("User-Agent", "LLMDeck/3.4");
                    http.DefaultRequestHeaders.Add("Accept", "application/vnd.github+json");
                    var json = await http.GetStringAsync("https://api.github.com/repos/ggml-org/llama.cpp/releases?per_page=10");
                    var js = new JavaScriptSerializer();
                    var releases = js.DeserializeObject(json) as ArrayList;
                    foreach (Dictionary<string, object> rel in releases)
                    {
                        var assets = rel["assets"] as ArrayList;
                        if (assets == null) continue;
                        Dictionary<string, object> main = null, cudart = null;
                        string cudaVer = null;
                        foreach (Dictionary<string, object> a in assets)
                        {
                            var name = a["name"] as string;
                            if (name == null) continue;
                            if (Regex.IsMatch(name, @"^llama-.*-bin-win-cuda-.*-x64\.zip$"))
                            {
                                if (main == null || name.Contains("cuda-12.4")) main = a;
                            }
                            else if (Regex.IsMatch(name, @"^cudart-llama-bin-win-cuda-.*-x64\.zip$"))
                            {
                                if (cudart == null || name.Contains("cuda-12.4")) cudart = a;
                            }
                        }
                        if (main == null) continue;
                        var m = Regex.Match(main["name"] as string, @"cuda-(\d+\.\d+)");
                        if (m.Success) cudaVer = m.Groups[1].Value;
                        if (cudart != null && cudaVer != null && !(cudart["name"] as string).Contains("cuda-" + cudaVer))
                            cudart = null;
                        if (cudart == null)
                            foreach (Dictionary<string, object> a in assets)
                            {
                                var name = a["name"] as string;
                                if (name != null && Regex.IsMatch(name, @"^cudart-llama-bin-win-cuda-.*-x64\.zip$")
                                    && (cudaVer == null || name.Contains("cuda-" + cudaVer))) { cudart = a; break; }
                            }
                        WriteLog("GitHub 找到可用版: " + rel["tag_name"]);
                        toDownload.Add(new Asset { Name = main["name"] as string, Url = main["browser_download_url"] as string, Size = Convert.ToInt64(main["size"]) });
                        if (cudart != null)
                        {
                            toDownload.Add(new Asset { Name = cudart["name"] as string, Url = cudart["browser_download_url"] as string, Size = Convert.ToInt64(cudart["size"]) });
                            WriteLog("主程序: " + main["name"] + " | cudart: " + cudart["name"] + " (CUDA " + cudaVer + ")");
                        }
                        else WriteLog("只找到主程序, 没找到 cudart 包, 装完可能缺 DLL, 见手动办法。", "WARN");
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                WriteLog("查 GitHub API 失败: " + ex.Message, "WARN");
                WriteLog("API (api.github.com) 在国内常被墙, 下面改用固定已知好用的 b12977 直链重试。", "WARN");
            }
            if (toDownload.Count == 0)
            {
                WriteLog("改用 b12977 直链下载 (不走 API)...");
                toDownload.Add(new Asset { Name = "llama-b12977-bin-win-cuda-12.4-x64.zip", Url = "https://github.com/ggml-org/llama.cpp/releases/download/b12977/llama-b12977-bin-win-cuda-12.4-x64.zip", Size = 358L * 1024 * 1024 });
                toDownload.Add(new Asset { Name = "cudart-llama-bin-win-cuda-12.4-x64.zip", Url = "https://github.com/ggml-org/llama.cpp/releases/download/b12977/cudart-llama-bin-win-cuda-12.4-x64.zip", Size = 373L * 1024 * 1024 });
                WriteLog("兜底直链: b12977 两个 zip, 各约 360MB。");
            }
            foreach (var asset in toDownload)
            {
                var zip = Path.Combine(Path.GetTempPath(), asset.Name);
                WriteLog("下载: " + asset.Name + " (" + Math.Round(asset.Size / 1024.0 / 1024, 1) + "MB)");
                WriteLog("地址: " + asset.Url);
                using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) })
                {
                    http.DefaultRequestHeaders.Add("User-Agent", "LLMDeck/3.4");
                    using (var resp = await http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead))
                    {
                        resp.EnsureSuccessStatusCode();
                        var total = resp.Content.Headers.ContentLength ?? asset.Size;
                        using (var src = await resp.Content.ReadAsStreamAsync())
                        using (var dst = File.Create(zip))
                        {
                            var buf = new byte[81920];
                            long done = 0; int n, lastPct = -1;
                            while ((n = await src.ReadAsync(buf, 0, buf.Length)) > 0)
                            {
                                await dst.WriteAsync(buf, 0, n);
                                done += n;
                                if (total > 0)
                                {
                                    var pct = (int)(done * 100 / total);
                                    if (pct != lastPct && pct % 25 == 0) { lastPct = pct; WriteLog("下载进度 " + asset.Name + ": " + pct + "%"); }
                                }
                            }
                        }
                    }
                }
                if (!File.Exists(zip)) throw new IOException("下载后找不到文件: " + zip);
                var sizeMb = Math.Round(new FileInfo(zip).Length / 1024.0 / 1024, 1);
                WriteLog("下载完成: " + asset.Name + " " + sizeMb + "MB, 正在解压到 " + destDir + " ...");
                ExtractZipOverwrite(zip, destDir);
                try { File.Delete(zip); } catch { }
            }
            var exe = Path.Combine(destDir, "llama-server.exe");
            if (!File.Exists(exe))
            {
                var found = Directory.GetFiles(destDir, "llama-server.exe", SearchOption.AllDirectories).FirstOrDefault();
                if (found != null)
                {
                    foreach (var f in Directory.GetFiles(Path.GetDirectoryName(found)))
                        File.Copy(f, Path.Combine(destDir, Path.GetFileName(f)), true);
                    WriteLog("已把 llama-server.exe 从子目录提到根目录");
                }
            }
            if (!File.Exists(Path.Combine(destDir, "llama-server.exe")))
                throw new IOException("解压后仍找不到 llama-server.exe, 请检查 zip 内容。");
            if (!HasCudaDlls(destDir))
                WriteLog("警告: 引擎目录里没有 cudart64_*.dll / cublas64_*.dll, 启动时会报缺 DLL, 请确认两个 zip 都解到同一目录。", "WARN");
            var ver = GetLlamaServerVersion(destDir);
            WriteLog("llama.cpp 安装完成: " + ver);
            apiKeyFileSupported = null;
        }

        private static void ExtractZipOverwrite(string zipPath, string destDir)
        {
            var root = Path.GetFullPath(destDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in archive.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    var dest = Path.Combine(destDir, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
                    // 防路径穿越: zip 里的 ../../ 绝不能写到目标目录外面去
                    var full = Path.GetFullPath(dest);
                    if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(full));
                    entry.ExtractToFile(full, true);
                }
            }
        }

        // ---------- ollama 一键部署 ----------
        /// <summary>本机已经装了哪些 ollama 模型 (读 manifest 目录, 不需要服务在跑)。</summary>
        public List<OllamaModelInfo> ListOllamaModels()
        {
            return OllamaSetup.ListInstalledModels();
        }

        /// <summary>找已经装好的 ollama 目录; 没装返回 null。</summary>
        public string DetectOllamaEngineDir()
        {
            return OllamaSetup.FindInstalledEngine();
        }

        public OllamaVariant RecommendOllamaVariant(out string reason)
        {
            return OllamaSetup.Recommend(out reason);
        }

        /// <summary>只下载引擎 (按方案只取 zip 里用得上的那部分)。</summary>
        public async Task InstallOllamaAsync(string destDir, OllamaVariant variant,
            Action<DownloadProgress> report, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(destDir)) destDir = OllamaSetup.DefaultInstallDir;
            WriteLog("开始下载 ollama: " + OllamaSetup.VariantTitle(OllamaSetup.Resolve(variant)) + " → " + destDir);
            var inst = new OllamaInstaller();
            await inst.InstallAsync(destDir, variant, report, ct);
            var ver = GetEngineVersion(destDir, "ollama");
            WriteLog("ollama 安装完成: " + (ver ?? "版本号读不到"));
        }

        /// <summary>找 ollama.exe: 优先设置里填的目录, 其次已装位置, 最后 PATH。</summary>
        private string ResolveOllamaExe(string dir)
        {
            if (!string.IsNullOrWhiteSpace(dir))
            {
                var p = Path.Combine(dir, "ollama.exe");
                if (File.Exists(p)) return p;
            }
            var installed = OllamaSetup.FindInstalledEngineExe();
            if (installed != null) return installed;
            return OllamaSetup.FindExeOnPath("ollama.exe");
        }

        /// <summary>
        /// v3.3: 设置页只做"配置", 不再启动主服务。
        /// 但下载 / 导入模型必须有 ollama 服务端在跑, 所以:
        ///   主服务已经在跑 (且引擎就是 ollama) → 直接用它;
        ///   否则临时拉一个随机端口的 serve, 用完立刻关掉, 主服务完全不受影响。
        /// </summary>
        private async Task<T> WithOllamaServerAsync<T>(string engineDir, Func<string, Task<T>> body, CancellationToken ct)
        {
            if (serverStatus == "running" && engine.Id == "ollama")
                return await body(GetChatUrl());
            var exe = ResolveOllamaExe(engineDir);
            using (var tmp = await OllamaTempServer.StartAsync(exe, ct))
            {
                WriteLog("设置页临时拉起 ollama 服务用于下载 (端口 " + tmp.BaseUrl + "), 完成后自动关闭。");
                return await body(tmp.BaseUrl);
            }
        }

        /// <summary>拉模型。engineDir 是设置里填的 ollama 目录 (可以为空)。</summary>
        public async Task PullOllamaModelAsync(string engineDir, string tag, Action<DownloadProgress> report, CancellationToken ct)
        {
            WriteLog("开始下载模型 " + tag + " (可随时取消)...");
            await WithOllamaServerAsync<object>(engineDir, async baseUrl =>
            {
                await OllamaSetup.PullModelAsync(baseUrl, tag, report, ct);
                return null;
            }, ct);
            WriteLog("模型 " + tag + " 下载完成。");
        }

        /// <summary>把本地 .gguf 导入成 ollama 模型。</summary>
        public async Task ImportOllamaGgufAsync(string engineDir, string ggufPath, string name,
            Action<DownloadProgress> report, CancellationToken ct)
        {
            var exe = ResolveOllamaExe(engineDir);
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
                throw new FileNotFoundException("找不到 ollama.exe, 请先在「引擎程序」里下载或指定目录。");
            WriteLog("导入 GGUF: " + ggufPath + " → " + name);
            await WithOllamaServerAsync<object>(engineDir, async baseUrl =>
            {
                var host = baseUrl.Replace("http://", "");
                await Task.Run(() => OllamaSetup.ImportGguf(exe, host, name, ggufPath, report), ct);
                return null;
            }, ct);
            cfg.ModelAlias = name;
            try { cfg.Save(); } catch { }
            WriteLog("导入完成, 模型名已设为 " + name);
            UpdateStatusPanel();
        }

        /// <summary>
        /// 一键配置 (v3.3: 只配置, 不启动): 引擎 (没有就按显卡下最优方案) → 模型 (没有就 pull)。
        /// 配置会顺手存盘, 之后回主界面点 [启动] 即可。
        /// </summary>
        public async Task<string> ConfigureOllamaAsync(string destDir, OllamaVariant variant, string tag,
            Action<DownloadProgress> report, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(tag))
                throw new InvalidOperationException("先填模型标签, 例如 qwen3:30b。");
            tag = tag.Trim();
            var dir = destDir == null ? "" : destDir.Trim();

            if (string.IsNullOrEmpty(dir) || !File.Exists(Path.Combine(dir, "ollama.exe")))
            {
                var found = OllamaSetup.FindInstalledEngine();
                if (found != null)
                {
                    dir = found;
                    WriteLog("一键配置: 发现已经装好的 ollama → " + dir);
                }
                else
                {
                    if (string.IsNullOrEmpty(dir)) dir = OllamaSetup.DefaultInstallDir;
                    WriteLog("一键配置: 本机没有 ollama, 开始下载到 " + dir);
                    await InstallOllamaAsync(dir, variant, report, ct);
                }
            }
            else WriteLog("一键配置: 使用「引擎程序」里已有的 ollama → " + dir);

            cfg.Engine = "ollama";
            cfg.LlamaDir = dir;
            cfg.ModelAlias = tag;
            engine = Engines.Create("ollama");
            apiKeyFileSupported = null;
            try { cfg.Save(); }
            catch (Exception ex) { WriteLog("保存配置失败: " + ex.Message, "ERROR"); }

            if (!OllamaSetup.IsModelInstalled(tag))
            {
                WriteLog("一键配置: 本机没有 " + tag + ", 开始下载 (大模型可能要几小时, 可以取消后重试续传)。");
                await PullOllamaModelAsync(dir, tag, report, ct);
            }
            else WriteLog("一键配置: 模型 " + tag + " 已经装好, 跳过下载。");

            UpdateStatusPanel();
            return dir;
        }

        // ---------- 服务启停 ----------
        /// <summary>
        /// 启动参数交给当前引擎拼 (见 Engines.cs)。这里只负责准备上下文:
        ///  - "内存不足自动降配" 先在这里算好, 引擎拿到的就是最终值
        ///  - 密钥: 有可用密钥就先写 api-keys.txt, 引擎自己决定用 --api-key-file 还是 --api-key
        ///  - 引擎塞进 ctx.Notes 的提示统一写日志
        /// </summary>
        private string BuildServerArgs()
        {
            var ctx = new EngineContext();
            ctx.Context = cfg.Context;
            ctx.Ngl = cfg.Ngl;
            ctx.NCpuMoe = cfg.NCpuMoe;
            if (cfg.AutoLowerConfig && totalRamGb > 0 && totalRamGb < 48)
            {
                ctx.Context = Math.Min(ctx.Context, 4096);
                ctx.Ngl = Math.Min(ctx.Ngl, 20);
                ctx.NCpuMoe = Math.Max(ctx.NCpuMoe, 30);
                ctx.Notes.Add("内存只有 " + totalRamGb + "GB, 已自动降低配置: 上下文 " + ctx.Context
                    + ", -ngl " + ctx.Ngl + ", --n-cpu-moe " + ctx.NCpuMoe + "。");
            }
            ctx.KeyFilePath = AppConfig.ApiKeyFile;
            ctx.KeyFileSupported = SupportsApiKeyFile();
            if (cfg.ApiKeyEnabled)
            {
                ctx.Keys = cfg.EnabledKeyValues();
                if (ctx.Keys.Count > 0) WriteApiKeyFile(ctx.Keys);
            }
            var args = engine.BuildArgs(cfg, ctx);
            foreach (var n in ctx.Notes) WriteLog(n, "WARN");
            return args;
        }

        /// <summary>写日志前把命令行里的密钥抹掉, 免得密钥落进 deploy.log 和导出的诊断信息。</summary>
        private static string RedactArgs(string args)
        {
            if (string.IsNullOrEmpty(args)) return args;
            // --api-key "xxx" / --api-key xxx 都抹掉; --api-key-file 只是个路径, 保留
            return Regex.Replace(args, "--api-key(?!-file)\\s+(?:\"[^\"]*\"|\\S+)", "--api-key \"***\"");
        }

        private void StartServer()
        {
            var exe = ResolveEngineExe();
            if (Path.IsPathRooted(exe) && !File.Exists(exe))
                throw new FileNotFoundException("找不到 " + exe
                    + (engine.SupportsAutoDownload ? ", 先打开设置点 [自动下载]。" : ", 请先安装 " + engine.DisplayName + " 并把目录填到设置里。"));
            if (engine.NeedsModelFile && !File.Exists(cfg.ModelFile))
                throw new FileNotFoundException("找不到模型文件: " + cfg.ModelFile + "。");
            var args = BuildServerArgs();
            WriteLog("引擎: " + engine.DisplayName + " | 启动命令: \"" + exe + "\" " + RedactArgs(args));
            WriteLog("预设: " + AppConfig.ProfileName(cfg.Profile) + " | 端口: " + cfg.Port + " | 日志: " + AppConfig.ServerLog);
            try
            {
                if (File.Exists(AppConfig.ServerLog)) File.Delete(AppConfig.ServerLog);
                if (File.Exists(AppConfig.ServerErrLog)) File.Delete(AppConfig.ServerErrLog);
            }
            catch { }

            var psi = new ProcessStartInfo(exe, args)
            {
                WorkingDirectory = Path.IsPathRooted(exe) ? Path.GetDirectoryName(exe) : (string.IsNullOrWhiteSpace(cfg.LlamaDir) ? Environment.CurrentDirectory : cfg.LlamaDir),
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            var envRestore = new List<KeyValuePair<string, string>>();
            engine.ApplyEnvironment(psi, cfg, envRestore);
            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            var outFile = File.CreateText(AppConfig.ServerLog);
            var errFile = File.CreateText(AppConfig.ServerErrLog);
            // 只有收到 null 行 (流结束) 才释放文件, 避免和异步读回调抢; 写失败也吃掉, 不能抛在线程池线程上
            proc.OutputDataReceived += (s, e) => WriteStreamLine(outFile, e.Data);
            proc.ErrorDataReceived += (s, e) => WriteStreamLine(errFile, e.Data);
            try
            {
                proc.Start();
            }
            catch
            {
                try { outFile.Dispose(); } catch { }
                try { errFile.Dispose(); } catch { }
                throw;
            }
            finally
            {
                // 子进程已经拿到自己的环境块, 这里把本进程临时改过的环境变量还原
                ProcEnv.Restore(envRestore);
            }
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            serverProc = proc;
            lastTokensTotal = -1;
            lastMetricsTime = DateTime.MinValue;
            speedSmoothed = 0;
            WriteLog("服务已启动, PID=" + proc.Id + ", 等 10-20 秒加载模型...");
            WriteLog("日志: " + AppConfig.ServerLog + " (stdout) / " + AppConfig.ServerErrLog + " (stderr)");
        }

        private static void WriteStreamLine(StreamWriter w, string line)
        {
            if (line == null)
            {
                lock (w) { try { w.Dispose(); } catch { } }
                return;
            }
            lock (w)
            {
                try { w.WriteLine(line); w.Flush(); } catch { }
            }
        }

        /// <summary>
        /// 停止服务: 先杀本程序记录的进程及其整棵进程树, 再按端口反查当前引擎的残留进程兜底。
        /// 只处理"当前配置端口 + 当前引擎进程名"的进程, 不碰用户其它项目里的同名引擎。
        /// </summary>
        private void StopServer()
        {
            var p = serverProc;
            serverProc = null;
            serverStartTime = null;
            int ownPid = -1;
            if (p != null)
            {
                try
                {
                    if (!p.HasExited)
                    {
                        ownPid = p.Id;
                        // 用 taskkill /T 连同子进程一起杀, 避免只杀了壳/父进程, 真正的 server 还活着
                        KillProcessTree(ownPid);
                        try { p.WaitForExit(5000); } catch { }
                        WriteLog("已停止服务 (PID=" + ownPid + ")");
                    }
                }
                catch (Exception ex) { WriteLog("停止服务失败: " + ex.Message, "ERROR"); }
                finally { try { p.Dispose(); } catch { } }
            }

            // 兜底: 若 PID 记录丢失 (程序重启过 / 服务是上次或手动启动的), 按端口反查同名引擎进程清掉。
            // 这正是"点了停止、界面显示已停止、但服务还在跑"的根因。
            KillStaleEngineOnPort(ownPid);
        }

        /// <summary>用 taskkill /T /F 杀掉进程及其所有子进程。</summary>
        private static void KillProcessTree(int pid)
        {
            try
            {
                var psi = new ProcessStartInfo("taskkill", "/PID " + pid + " /T /F")
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                using (var k = Process.Start(psi))
                {
                    k.WaitForExit(5000);
                }
            }
            catch
            {
                // taskkill 不可用时退回直接 Kill
                try { var proc = Process.GetProcessById(pid); if (!proc.HasExited) proc.Kill(); }
                catch { }
            }
        }

        /// <summary>
        /// 按配置端口反查仍在监听的进程, 只杀掉映像名等于当前引擎 exe 的那些。
        /// 局限在"我的端口 + 我的引擎名", 不会误伤用户其它项目里用不同端口的引擎。
        /// </summary>
        private void KillStaleEngineOnPort(int skipPid)
        {
            try
            {
                string target = Path.GetFileName(engine.ExeName).ToLowerInvariant();
                // ollama 实际监听进程的映像名是 ollama.exe
                var entries = new ManagementObjectSearcher(
                    "SELECT ProcessId, Name FROM Win32_Process")
                    .Get();
                var byPid = new Dictionary<int, string>();
                foreach (ManagementObject mo in entries)
                {
                    try
                    {
                        int pid = Convert.ToInt32(mo["ProcessId"]);
                        byPid[pid] = Convert.ToString(mo["Name"]);
                    }
                    catch { }
                    finally { try { mo.Dispose(); } catch { } }
                }

                // 找出监听本端口的 PID
                var listeners = GetListeningPids(cfg.Port);
                foreach (var pid in listeners)
                {
                    if (pid == skipPid) continue;
                    string name;
                    if (!byPid.TryGetValue(pid, out name)) continue;
                    if (string.IsNullOrEmpty(name)) continue;
                    // 只杀当前引擎的进程; vLLM 实际是 python.exe, 单独匹配
                    bool isEngine = name.ToLowerInvariant() == target
                        || (engine.Id == "vllm" && name.ToLowerInvariant().StartsWith("python"));
                    if (!isEngine) continue;
                    WriteLog("清理残留引擎进程: " + name + " (PID=" + pid + ", 端口 " + cfg.Port + ")");
                    KillProcessTree(pid);
                }
            }
            catch (Exception ex) { WriteLog("按端口清理失败: " + ex.Message, "WARN"); }
        }

        /// <summary>返回正在监听指定 TCP 端口的进程 PID 集合。</summary>
        private static List<int> GetListeningPids(int port)
        {
            var result = new List<int>();
            // 用 netstat -ano 精确拿 PID
            try
            {
                var psi = new ProcessStartInfo("netstat", "-ano -p TCP")
                {
                    UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
                };
                using (var proc = Process.Start(psi))
                {
                    string line;
                    string needle = ":" + port + " ";
                    while ((line = proc.StandardOutput.ReadLine()) != null)
                    {
                        if (line.IndexOf("LISTENING", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        if (line.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        int pid;
                        if (parts.Length >= 5 && int.TryParse(parts[parts.Length - 1], out pid) && pid > 0)
                            result.Add(pid);
                    }
                    proc.WaitForExit(3000);
                }
            }
            catch { }
            return result.Distinct().ToList();
        }

        // ---------- 启动 / 停止 ----------
        private async Task OnToggleAsync()
        {
            if (serverStatus == "stopped") { await OnStartAsync(false); return; }
            if (serverStatus == "starting")
            {
                // 启动中不直接杀进程 (会和 StartServer 抢), 只打标记让轮询循环自己收尾
                abortStart = true;
                WriteLog("正在取消启动...");
                return;
            }
            StopServer();
            SetStatus("stopped", "服务已停止。");
        }

        private async Task OnStartAsync(bool quiet)
        {
            if (busy) { WriteLog("启动流程已在进行中, 忽略重复点击。", "WARN"); return; }
            busy = true;
            abortStart = false;
            var startedAt = DateTime.Now;
            try
            {
                SetStatus("starting", "服务启动中, 等 10-30 秒加载模型, 不要关窗口...");
                StopServer();
                await Task.Run(() => StartServer());
                bool ok = false;
                for (int i = 0; i < 45; i++)
                {
                    await Task.Delay(2000);
                    if (abortStart) throw new OperationCanceledException("已取消启动。");
                    if (serverProc == null || serverProc.HasExited)
                        throw new InvalidOperationException(engine.ExeName + " 已退出, 看日志文件: " + AppConfig.ServerLog
                            + " (常见原因: 参数旧版不支持 / 显存不足 / 模型路径有中文空格)");
                    if (await TestServerHealthAsync(3)) { ok = true; break; }
                    if (i % 5 == 0) WriteLog("等待服务就绪... (" + (i * 2) + "s)");
                }
                if (!ok)
                    throw new TimeoutException("等了 " + (int)(DateTime.Now - startedAt).TotalSeconds
                        + " 秒服务仍未就绪, 看日志: " + AppConfig.ServerLog + " 和 " + Path.Combine(cfg.LogDir, "deploy.log"));

                serverStartTime = DateTime.Now;
                SetStatus("running", "服务就绪! 聊天: " + GetChatUrl() + "  API: " + GetApiUrl() + "  模型: " + cfg.ModelAlias);
                // ollama 是懒加载的: 服务起来 ≠ 模型在内存里。这里后台预热一次, 第一次聊天就不用等。
                if (engine.Id == "ollama" && !string.IsNullOrWhiteSpace(cfg.ModelAlias))
                    PreloadOllamaInBackground(cfg.ModelAlias);
                if (!quiet) OpenUrl(GetChatUrl());
            }
            catch (OperationCanceledException)
            {
                StopServer();
                SetStatus("stopped", "已取消启动。");
            }
            catch (Exception ex)
            {
                // 失败必须收尸: 否则进程还占着 20GB+ 内存和端口, 界面却显示"已停止"
                StopServer();
                SetStatus("stopped");
                WriteLog("启动失败: " + ex.Message, "ERROR");
                if (cfg.PopupOnError && !quiet) MessageBox.Show("启动失败:\n" + ex.Message, "失败");
            }
            finally
            {
                busy = false;
                UpdateStatusPanel();
            }
        }

        /// <summary>后台预热 ollama 模型 (失败只写日志, 不影响服务状态)。</summary>
        private async void PreloadOllamaInBackground(string tag)
        {
            WriteLog("正在把模型加载进内存: " + tag + " ...");
            try
            {
                var err = await OllamaSetup.PreloadModelAsync(GetChatUrl(), tag, 1800, CancellationToken.None);
                if (err != null) WriteLog("预加载失败: " + err, "ERROR");
                else WriteLog("模型已加载, 可以开始聊天: " + GetChatUrl() + "  (模型名: " + tag + ")");
            }
            catch (Exception ex) { WriteLog("预加载失败: " + ex.Message, "ERROR"); }
        }

        // ---------- 实时状态 (每 2 秒) ----------
        private async Task OnStatsTickAsync()
        {
            if (statsBusy) return;
            statsBusy = true;
            try
            {
                if (serverStatus == "running" && serverStartTime.HasValue)
                {
                    var elapsed = DateTime.Now - serverStartTime.Value;
                    SetStatusValue(lblRuntime, string.Format("{0}h {1}m {2}s",
                        (int)elapsed.TotalHours, elapsed.Minutes, elapsed.Seconds));
                }

                // 服务进程意外退出 (崩溃 / 被别的程序杀掉)
                if (serverStatus == "running" && (serverProc == null || serverProc.HasExited))
                {
                    StopServer();
                    SetStatus("stopped", "服务进程已退出, 请看日志: " + AppConfig.ServerLog);
                }

                var gpu = await Task.Run(() => GetGpuUsage());
                if (gpu != null) SetStatusValue(lblGpu, gpu.Item1 + "% · 显存 " + gpu.Item2 + " GB");
                var mem = await Task.Run(() => GetMemoryUsage());
                SetStatusValue(lblMem, mem.Item1 + "GB / " + mem.Item2 + "GB");

                if (serverStatus == "running")
                {
                    var speed = await GetCurrentSpeedAsync();
                    SetStatusValue(lblSpeed, speed < 0 ? "—" : Math.Round(speed) + " tok/s");
                }
                else SetStatusValue(lblSpeed, "0 tok/s");
            }
            catch { }
            finally { statsBusy = false; }
        }

        /// <summary>
        /// 当前速度: /metrics 的 llamacpp:tokens_predicted_total 在两次采样之间的增量。
        /// 空闲 (增量为 0) 返回 0, 不编造数字; /metrics 没开或读不到返回 -1, 界面显示 "—"。
        /// </summary>
        private async Task<double> GetCurrentSpeedAsync()
        {
            try
            {
                if (string.IsNullOrEmpty(engine.MetricsPath) || string.IsNullOrEmpty(engine.TokenMetric)) return -1;
                var text = await GetTextAsync(GetChatUrl() + engine.MetricsPath, 3, cfg.FirstEnabledKey());
                long total = -1;
                foreach (var line in text.Split('\n'))
                {
                    if (!line.StartsWith(engine.TokenMetric)) continue;
                    var idx = line.LastIndexOf(' ');
                    long t;
                    // 解析失败保持 -1 (显示 "—"), 绝不能让它变成 0 冒充"0 tok/s"
                    if (idx > 0 && long.TryParse(line.Substring(idx + 1).Trim(), out t)) { total = t; break; }
                }
                if (total < 0) return -1;

                var now = DateTime.Now;
                double speed = 0;
                if (lastTokensTotal >= 0 && lastMetricsTime != DateTime.MinValue)
                {
                    var dt = (now - lastMetricsTime).TotalSeconds;
                    if (dt > 0.5) speed = (total - lastTokensTotal) / dt;
                }
                lastTokensTotal = total;
                lastMetricsTime = now;
                if (speed <= 0) { speedSmoothed = 0; return 0; }
                speedSmoothed = speedSmoothed <= 0 ? speed : speedSmoothed * 0.6 + speed * 0.4;
                return speedSmoothed;
            }
            catch { return -1; }
        }

        // ---------- 一键检查 ----------
        /// <summary>模型与引擎页的"一键检查": 逐项返回结果, 全部通过时界面显示绿色 √。</summary>
        public async Task<List<CheckItem>> RunChecksAsync(AppConfig c)
        {
            var items = new List<CheckItem>();
            var eng = Engines.Create(c.Engine);   // 检查的是界面上的当前值, 不是已保存的配置
            var modelPath = c.ModelFile;
            var llamaDir = c.LlamaDir;
            var mmproj = c.MmprojFile;
            var vision = c.VisionEnabled && eng.SupportsVision;
            var port = c.Port;
            var keyEnabled = c.ApiKeyEnabled;
            var keyCount = c.EnabledKeyValues().Count;

            if (eng.NeedsModelFile)
            {
                items.Add(await Task.Run<CheckItem>(() =>
                {
                    if (string.IsNullOrWhiteSpace(modelPath) || !File.Exists(modelPath))
                        return new CheckItem("主模型文件", false, "找不到: " + modelPath);
                    var gb = Math.Round(new FileInfo(modelPath).Length / (1024.0 * 1024 * 1024), 2);
                    if (gb < 0.5) return new CheckItem("主模型文件", false, "只有 " + gb + " GB, 疑似下载不完整");
                    return new CheckItem("主模型文件", true, gb + " GB");
                }));
            }
            else if (eng.Id == "ollama")
            {
                // 真的查本机有没有这个模型, 不再是"填了就算过"
                var tag = c.ModelAlias;
                if (string.IsNullOrWhiteSpace(tag))
                    items.Add(new CheckItem(eng.ModelLabel, false, "没填模型标签"));
                else if (OllamaSetup.IsModelInstalled(tag))
                    items.Add(new CheckItem(eng.ModelLabel, true, tag + " 已安装"));
                else
                    items.Add(new CheckItem(eng.ModelLabel, false, tag + " 本机没有 → 用下面的 [下载模型] 或 [一键部署]"));
            }
            else
            {
                items.Add(string.IsNullOrWhiteSpace(c.ModelAlias)
                    ? new CheckItem(eng.ModelLabel, false, "没填模型名/标签")
                    : new CheckItem(eng.ModelLabel, true, c.ModelAlias));
            }

            if (vision)
                items.Add(await Task.Run<CheckItem>(() =>
                    !string.IsNullOrWhiteSpace(mmproj) && File.Exists(mmproj)
                        ? new CheckItem("视觉模型 (mmproj)", true, Path.GetFileName(mmproj))
                        : new CheckItem("视觉模型 (mmproj)", false, "已启用但找不到文件: " + mmproj)));

            items.Add(await Task.Run<CheckItem>(() =>
            {
                var exe = string.IsNullOrWhiteSpace(llamaDir) ? null : Path.Combine(llamaDir, eng.ExeName);
                if (exe != null && File.Exists(exe))
                    return new CheckItem("推理引擎", true, eng.DisplayName + " 就位 (" + exe + ")");
                if (eng.Id == "ollama")
                {
                    var found = OllamaSetup.FindInstalledEngine();
                    if (found != null)
                        return new CheckItem("推理引擎", true, "已装在 " + found + " (点 [检测已装] 填进引擎目录)");
                }
                if (OllamaSetup.FindExeOnPath(eng.ExeName) != null)
                    return new CheckItem("推理引擎", true, "在 PATH 里找到 " + eng.ExeName);
                return new CheckItem("推理引擎", false, "找不到 " + (exe ?? eng.ExeName)
                    + (eng.SupportsAutoDownload ? ", 点 [自动下载] 或 [一键部署]" : ", 请先安装并填好引擎目录"));
            }));

            items.Add(await Task.Run<CheckItem>(() =>
            {
                var ver = GetEngineVersion(llamaDir, c.Engine);
                if (ver == null) return new CheckItem("引擎版本", false, "读不到版本号");
                return new CheckItem("引擎版本", true, ver);
            }));

            if (eng.Id == "llamacpp")
                items.Add(await Task.Run<CheckItem>(() =>
                    HasCudaDlls(llamaDir)
                        ? new CheckItem("CUDA 运行库", true, "cudart / cublas 已就位")
                        : new CheckItem("CUDA 运行库", false, "引擎目录里没有 cudart64_*.dll / cublas64_*.dll, 只能 CPU 推理")));
            else if (eng.Id == "ollama")
                items.Add(await Task.Run<CheckItem>(() =>
                {
                    var dir = llamaDir;
                    if (string.IsNullOrWhiteSpace(dir)) dir = OllamaSetup.FindInstalledEngine();
                    if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                        return new CheckItem("GPU 运行库", true, "还没装引擎, 下载时会按显卡自动选方案");
                    if (Directory.Exists(Path.Combine(dir, "lib", "ollama", "cuda_v12")))
                        return new CheckItem("GPU 运行库", true, "CUDA v12 已就位");
                    if (Directory.Exists(Path.Combine(dir, "lib", "ollama", "cuda_v13")))
                        return new CheckItem("GPU 运行库", true, "CUDA v13 已就位");
                    if (Directory.Exists(Path.Combine(dir, "lib", "ollama", "vulkan")))
                        return new CheckItem("GPU 运行库", true, "Vulkan 已就位");
                    return new CheckItem("GPU 运行库", false, "这份 ollama 只有 CPU 库, 推理会很慢 → 重新下载时选 CUDA 方案");
                }));
            else
                items.Add(new CheckItem("CUDA 运行库", true, eng.DisplayName + " 自带 GPU 运行库, 不需要引擎目录里有 cudart"));

            var hw = await Task.Run(() => GetHardwareInfo());
            items.Add(hw.VramGb > 0
                ? new CheckItem("显卡", true, hw.Gpu + " · " + hw.VramGb + " GB 显存")
                : new CheckItem("显卡", false, "没读到 NVIDIA 显卡 (nvidia-smi 不可用)"));
            items.Add(hw.RamGb > 0
                ? new CheckItem("系统内存", true, hw.RamGb + " GB" + (hw.RamGb < 48 ? " (低于 48 GB, 启动时会自动降低配置)" : ""))
                : new CheckItem("系统内存", false, "读不到内存信息"));

            if (eng.NeedsModelFile)
                items.Add(await Task.Run<CheckItem>(() =>
                {
                    var free = FreeGbOf(modelPath);
                    if (free < 0) return new CheckItem("模型所在磁盘", true, "读不到剩余空间");
                    if (free < 5) return new CheckItem("模型所在磁盘", false, "只剩 " + free + " GB, 加载模型可能失败");
                    return new CheckItem("模型所在磁盘", true, "剩余 " + free + " GB");
                }));

            items.Add(await Task.Run<CheckItem>(() =>
            {
                try
                {
                    var l = new TcpListener(IPAddress.Loopback, port);
                    l.Start(); l.Stop();
                    return new CheckItem("端口 " + port, true, "可用");
                }
                catch
                {
                    if (IsServerRunningOnPort(port)) return new CheckItem("端口 " + port, true, "本服务正在使用");
                    return new CheckItem("端口 " + port, false, "被别的程序占用");
                }
            }));

            if (keyEnabled)
            {
                if (!eng.SupportsApiKey)
                    items.Add(new CheckItem("API 密钥", false, eng.DisplayName + " 没有内置鉴权, 已配置的密钥不会生效"));
                else if (eng.Id == "vllm" && keyCount > 1)
                    items.Add(new CheckItem("API 密钥", true, keyCount + " 个可用 (vLLM 只会用第 1 个)"));
                else
                    items.Add(keyCount > 0
                        ? new CheckItem("API 密钥", true, keyCount + " 个可用密钥")
                        : new CheckItem("API 密钥", false, "已启用验证, 但没有一个可用密钥"));
            }

            return items;
        }

        // ---------- 杂项 ----------
        public string CreateDesktopShortcut()
        {
            try
            {
                var desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                var lnk = Path.Combine(desktop, "LLMDeck.lnk");
                var target = System.Reflection.Assembly.GetExecutingAssembly().Location;
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                dynamic sc = shell.CreateShortcut(lnk);
                sc.TargetPath = target;
                sc.WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory;
                sc.Description = "LLMDeck — 本地模型部署控制面板";
                sc.Save();
                WriteLog("桌面快捷方式已创建: " + lnk);
                return lnk;
            }
            catch (Exception ex)
            {
                WriteLog("创建桌面快捷方式失败: " + ex.Message, "WARN");
                return null;
            }
        }
    }
}
