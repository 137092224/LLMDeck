using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Qwen4Deploy
{
    /// <summary>
    /// 设置窗口 (v3.3 重做)。
    ///
    /// 布局: 左侧导航 (常规 / 模型与引擎 / 服务与 API / 高级设置), 右侧内容区。
    ///
    /// v3.3 的两条原则:
    ///   1. 选哪个引擎, 就只显示那个引擎的配置页 —— 三个引擎各有一块自己的面板
    ///      (llama.cpp / ollama / vLLM), 互不干扰, 不用再靠"禁用按钮"来表达差异。
    ///   2. 这里只做配置, 不启动服务。启动 / 停止只在主界面那一个按钮上。
    ///      ollama 下载模型需要服务端时, 由主窗口临时拉一个随机端口的 serve, 用完即关。
    ///
    /// 三个引擎各自记住自己在本窗口里填的模型和引擎目录 (切换引擎不会把刚填的东西弄丢),
    /// 保存时只写当前选中的那个引擎的值。
    /// </summary>
    public class SettingsForm : Form
    {
        private readonly AppConfig draft;
        private readonly MainForm owner;
        // 加载中标记: 加载期间忽略会回写 draft 的事件, 否则界面初始值会把刚读出来的配置覆盖掉。
        private bool loading;
        private readonly bool prevDark;

        private Panel navPanel, contentPanel, pageGeneral, pageModel, pageService, pageAdvanced;
        private Button navGeneral, navModel, navService, navAdvanced;
        private Label lblWarn;

        // ---------- 常规页 ----------
        private CheckBox chkBoot, chkAutoStart, chkMinimize, chkNotify, chkPopup;
        private ComboBox cmbClose, cmbTheme, cmbScale, cmbLang;

        // ---------- 模型与引擎页 ----------
        private EngineTile tileLlama, tileOllama, tileVllm;
        private Panel pnlLlama, pnlOllama, pnlVllm;     // 三个引擎各自的配置面板
        private Panel cardCheck;                        // 一键检查 (位置随面板高度变化)
        private string selEngine = "llamacpp";
        // 每个引擎在本窗口里各记一份模型 / 引擎目录, 切换引擎不丢值
        private readonly Dictionary<string, string> modelCache = new Dictionary<string, string>();
        private readonly Dictionary<string, string> dirCache = new Dictionary<string, string>();

        // llama.cpp 面板
        private TextBox txtLlamaModel, txtMmproj, txtLlamaDir;
        private CheckBox chkVision;
        private Label lblLlamaValid, lblCuda, lblLlamaVer, lblVisionHint;
        private Button btnBrowseModel, btnFindModel, btnBrowseMmproj,
            btnBrowseLlamaDir, btnDownloadLlama, btnCheckLlama;

        // ollama 面板
        private TextBox txtOllamaDir;
        private ComboBox cmbVariant, cmbOllamaModel;
        private Label lblGpuInfo, lblModelInfo, lblDlStatus, lblDeployHint, lblOllamaVer;
        private ProgressBar prgDownload;
        private Button btnBrowseOllamaDir, btnDetectOllama, btnDownloadOllama, btnCheckOllama,
            btnRefreshModels, btnPullModel, btnImportGguf, btnConfigure, btnCancelDl;
        private CancellationTokenSource dlCts;
        private bool deployBusy = false;

        // vLLM 面板
        private TextBox txtVllmModel, txtVllmDir;
        private Label lblVllmValid, lblVllmVer;
        private Button btnBrowseVllmModel, btnBrowseVllmDir, btnCheckVllm;

        // 一键检查
        private Button btnOneClick;
        private RichTextBox rtbCheck;
        private Label lblCheckBadge;

        // ---------- 服务与 API 页 ----------
        private TextBox txtListen, txtAlias;
        private NumericUpDown numPort, numTimeout;
        private CheckBox chkLan, chkApiKey, chkCors;
        private Label lblPortStatus, lblTestResult;
        private TextBox txtApiUrl, txtChatUrl;
        private Button btnCopyApi, btnCopyChat, btnTestConn;
        private ListView lvKeys;
        private TextBox txtKeyName, txtKeyValue;
        private Button btnGenKey, btnAddKey, btnUpdateKey, btnDelKey, btnShowKeys, btnCopyKey;
        private Label lblKeySaved;
        private bool showKeys = false;
        // 重建列表 / 加载配置期间不触发自动保存, 否则一打开设置就把配置写一遍。
        private bool suppressKeySave = false;

        // ---------- 高级设置页 ----------
        private RadioButton radioPerf, radioStd, radioEco;
        private Label lblPresetDesc;
        private Button btnResetPreset;
        private ComboBox cmbContext, cmbNgl, cmbMtpNMax, cmbLogLevel;
        private CheckBox chkMoe, chkMtp, chkAutoLower, chkKeepLog;
        private NumericUpDown numNCpuMoe, numBatch, numUBatch, numMaxConc;
        private NumericUpDown numThreads;
        private Label lblThreads, lblMoeHint, lblCtxPerSlot;
        private TextBox txtLogDir;

        // 模型能力与采样 (不属于任何预设, 对三档都生效)
        private CheckBox chkPle;
        private NumericUpDown numTemp, numTopP, numTopK, numMinP, numVllmMem, numVllmTp;
        private TextBox txtExtraArgs;

        // 上下文长度下拉只改显示单位 (KB), 内部仍存 tokens。
        // KB = tokens × 1.5 汉字/token × 3 字节/汉字 ÷ 1024, 即 tokens × 4.5 ÷ 1024。
        // 下拉下标就是真值来源, 绝不解析标签文字。
        private static readonly int[] ContextTokens = { 4096, 8192, 16384, 32768, 65536, 131072 };
        private static readonly string[] ContextLabels =
        {
            "18 KB (4096 tokens)", "36 KB (8192 tokens)", "72 KB (16384 tokens)",
            "144 KB (32768 tokens)", "288 KB (65536 tokens)", "576 KB (131072 tokens)"
        };

        private const int BarHeight = 56;
        private const int PageW = 720;
        private const int CardW = 696;
        private const int EngineTop = 204;   // 引擎面板的起始 y

        private int SelectedContextTokens()
        {
            int i = cmbContext.SelectedIndex;
            return (i >= 0 && i < ContextTokens.Length) ? ContextTokens[i] : 4096;
        }

        public SettingsForm(AppConfig draft, MainForm owner)
        {
            this.draft = draft;
            this.owner = owner;
            Text = "LLMDeck 设置 — 只做配置, 启动 / 停止在主界面";
            ClientSize = new Size(940, 700);
            StartPosition = FormStartPosition.CenterParent;
            Font = UiKit.Body;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;

            // 主题跟着草稿走; 关窗口时还原, 免得 [取消] 之后主界面颜色不对。
            prevDark = UiKit.Dark;
            UiKit.Dark = draft.Theme == "dark" || (draft.Theme == "system" && MainForm.IsSystemDark());
            BackColor = UiKit.AppBg;

            modelCache["llamacpp"] = draft.ModelFile ?? "";
            // vLLM 不吃 .gguf, 把 llama.cpp 的路径带过去只会误导人
            var vllmModel = draft.ModelFile ?? "";
            if (vllmModel.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)) vllmModel = "";
            modelCache["vllm"] = vllmModel;
            modelCache["ollama"] = draft.ModelAlias ?? "";
            dirCache["llamacpp"] = draft.LlamaDir ?? "";
            dirCache["vllm"] = draft.LlamaDir ?? "";
            // ollama 目录: 配置里的目录里没有 ollama.exe 就换成实际装了的那份
            var ollamaDir = draft.LlamaDir ?? "";
            if (string.IsNullOrWhiteSpace(ollamaDir) || !File.Exists(Path.Combine(ollamaDir, "ollama.exe")))
            {
                var found = OllamaSetup.FindInstalledEngine();
                if (found != null) ollamaDir = found;
            }
            dirCache["ollama"] = ollamaDir;

            BuildNav();
            BuildGeneralPage();
            BuildModelPage();
            BuildServicePage();
            BuildAdvancedPage();
            BuildBottomBar();

            // 滚动设置页时经过 NumericUpDown / TrackBar 会误改值, 拦截滚轮 (键盘与微调按钮仍可用)
            SuppressWheel(numPort); SuppressWheel(numTimeout);
            SuppressWheel(numNCpuMoe); SuppressWheel(numBatch); SuppressWheel(numUBatch); SuppressWheel(numMaxConc);
            SuppressWheel(numThreads);

            LoadFromDraft();
            ShowEngine(Engines.IndexOf(draft.Engine));
            ShowPage(pageGeneral, navGeneral);
            UiKit.CaptureScale(this);
            UiKit.ApplyTheme(this);
            FormClosed += (s, e) => { UiKit.Dark = prevDark; UiKit.ReleaseScale(this); };

            // 读引擎版本要起一个子进程, 放后台跑, 不然打开设置会卡住
            Load += async (s, e) => await RefreshEngineInfoAsync();
        }

        /// <summary>外部可以指定先显示哪一页 (主面板的"更改运行预设…"用)。</summary>
        public void ShowPageByName(string name)
        {
            if (name == "model") ShowPage(pageModel, navModel);
            else if (name == "service") ShowPage(pageService, navService);
            else if (name == "advanced") ShowPage(pageAdvanced, navAdvanced);
            else ShowPage(pageGeneral, navGeneral);
        }

        // ================= 布局骨架 =================
        private void BuildNav()
        {
            int contentH = ClientSize.Height - BarHeight;
            navPanel = new Panel
            {
                Location = new Point(0, 0), Size = new Size(190, contentH),
                BackColor = UiKit.NavBg, Tag = UiKit.RNav
            };
            var lblTitle = new Label
            {
                Text = "←  设置", Location = new Point(18, 16), Size = new Size(150, 30),
                Font = UiKit.H1, ForeColor = UiKit.Text, Tag = UiKit.RText, Cursor = Cursors.Hand
            };
            var lblSub = new Label
            {
                Text = "只配置, 不启动服务", Location = new Point(20, 48), Size = new Size(160, 18),
                Font = UiKit.Small, ForeColor = UiKit.SubText, Tag = UiKit.RSub, Cursor = Cursors.Hand
            };
            // "← 设置" 是返回键: 点它和点 [取消] 一样, 丢弃未保存的改动并关闭窗口。
            EventHandler goBack = (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            lblTitle.Click += goBack;
            lblSub.Click += goBack;
            navPanel.Controls.Add(lblTitle); navPanel.Controls.Add(lblSub);

            navGeneral = NavButton("⚙  常规", 86);
            navModel = NavButton("◈  模型与引擎", 128);
            navService = NavButton("☁  服务与 API", 170);
            navAdvanced = NavButton("≡  高级设置", 212);
            navGeneral.Click += (s, e) => ShowPage(pageGeneral, navGeneral);
            navModel.Click += (s, e) => ShowPage(pageModel, navModel);
            navService.Click += (s, e) => ShowPage(pageService, navService);
            navAdvanced.Click += (s, e) => ShowPage(pageAdvanced, navAdvanced);
            Controls.Add(navPanel);

            contentPanel = new Panel
            {
                Location = new Point(190, 0), Size = new Size(ClientSize.Width - 190, contentH),
                BackColor = UiKit.AppBg, Tag = UiKit.RAppBg, AutoScroll = true
            };
            Controls.Add(contentPanel);
        }

        private Button NavButton(string text, int y)
        {
            var b = new Button
            {
                Text = text, Location = new Point(12, y), Size = new Size(166, 36),
                FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font(UiKit.Family, 10F), Cursor = Cursors.Hand,
                ForeColor = UiKit.Text, BackColor = UiKit.NavBg, Tag = UiKit.RNav,
                UseVisualStyleBackColor = false
            };
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = UiKit.Hover;
            UiKit.Round(b, 6);
            navPanel.Controls.Add(b);
            return b;
        }

        private void ShowPage(Panel page, Button nav)
        {
            foreach (Button b in new[] { navGeneral, navModel, navService, navAdvanced })
            {
                b.BackColor = UiKit.NavBg;
                b.ForeColor = UiKit.Text;
                b.Font = new Font(UiKit.Family, 10F);
                b.Tag = UiKit.RNav;
            }
            nav.BackColor = UiKit.AccentSoft;
            nav.ForeColor = UiKit.Accent;
            nav.Font = new Font(UiKit.Family, 10F, FontStyle.Bold);
            nav.Tag = UiKit.RNavActive;

            foreach (Panel p in new[] { pageGeneral, pageModel, pageService, pageAdvanced })
                p.Visible = false;
            page.Visible = true;
            contentPanel.AutoScrollPosition = new Point(0, 0);
        }

        private Panel NewPage(string title, string sub, int height)
        {
            var p = new Panel
            {
                Location = new Point(0, 0), Size = new Size(PageW, height), Visible = false,
                BackColor = UiKit.AppBg, Tag = UiKit.RAppBg
            };
            p.Controls.Add(new Label
            {
                Text = title, Location = new Point(16, 12), Size = new Size(420, 32),
                Font = UiKit.H1, ForeColor = UiKit.Text, Tag = UiKit.RText
            });
            p.Controls.Add(new Label
            {
                Text = sub, Location = new Point(18, 46), Size = new Size(PageW - 36, 18),
                Font = UiKit.Small, ForeColor = UiKit.SubText, Tag = UiKit.RSub
            });
            contentPanel.Controls.Add(p);
            return p;
        }

        // ================= 常规页 =================
        private void BuildGeneralPage()
        {
            pageGeneral = NewPage("常规", "程序启动、窗口行为和显示方式", 500);
            int y = 76;

            var c1 = UiKit.Card(pageGeneral, 12, y, CardW, 136, "启动与退出");
            chkBoot = UiKit.Check(c1, "开机时自动启动程序", 16, 42, 400);
            chkAutoStart = UiKit.Check(c1, "程序启动后自动启动模型服务", 16, 72, 400);
            UiKit.Field(c1, "关闭主窗口时", 16, 104, 120);
            cmbClose = UiKit.Pick(c1, 420, 102, 260);
            cmbClose.Items.AddRange(new object[] { "最小化到系统托盘", "关闭模型并退出", "询问" });
            y += 148;

            var c2 = UiKit.Card(pageGeneral, 12, y, CardW, 136, "窗口与通知");
            chkMinimize = UiKit.Check(c2, "启动后最小化到托盘", 16, 42, 400);
            chkNotify = UiKit.Check(c2, "服务状态变化时显示通知", 16, 72, 400);
            chkPopup = UiKit.Check(c2, "发生错误时弹出提醒", 16, 102, 400);
            y += 148;

            var c3 = UiKit.Card(pageGeneral, 12, y, CardW, 136, "显示");
            UiKit.Field(c3, "界面主题", 16, 44, 120);
            cmbTheme = UiKit.Pick(c3, 420, 42, 260);
            cmbTheme.Items.AddRange(new object[] { "跟随系统", "浅色", "深色" });
            UiKit.Field(c3, "界面缩放", 16, 76, 120);
            cmbScale = UiKit.Pick(c3, 420, 74, 260);
            cmbScale.Items.AddRange(new object[] { "100%", "125%", "150%" });
            UiKit.Field(c3, "语言", 16, 108, 120);
            cmbLang = UiKit.Pick(c3, 420, 106, 260);
            cmbLang.Items.AddRange(new object[] { "简体中文" });

            cmbTheme.SelectedIndexChanged += (s, e) =>
            {
                if (loading) return;
                // 主题即时预览: 改的是全局 UiKit.Dark, 关窗口时还原
                UiKit.Dark = cmbTheme.SelectedIndex == 2
                    || (cmbTheme.SelectedIndex == 0 && MainForm.IsSystemDark());
                BackColor = UiKit.AppBg;
                UiKit.ApplyTheme(this);
                foreach (var t in new[] { tileLlama, tileOllama, tileVllm }) if (t != null) t.RefreshTheme();
            };
        }

        // ================= 模型与引擎页 =================
        private void BuildModelPage()
        {
            pageModel = NewPage("模型与引擎",
                "选一个推理引擎, 下面只显示它的配置。这里只做配置 —— 启动 / 停止在主界面。", 1000);

            var c0 = UiKit.Card(pageModel, 12, 76, CardW, 116, "推理引擎");
            tileLlama = new EngineTile("llamacpp", "llama.cpp", "llama-server · 加载 GGUF 文件");
            tileOllama = new EngineTile("ollama", "ollama", "标签式模型 · 自带下载器");
            tileVllm = new EngineTile("vllm", "vLLM", "HuggingFace 目录 · 需自行安装");
            tileLlama.Location = new Point(16, 42);
            tileOllama.Location = new Point(16 + 208 + 12, 42);
            tileVllm.Location = new Point(16 + (208 + 12) * 2, 42);
            tileLlama.Picked += (s, e) => ShowEngine(0);
            tileOllama.Picked += (s, e) => ShowEngine(1);
            tileVllm.Picked += (s, e) => ShowEngine(2);
            c0.Controls.Add(tileLlama); c0.Controls.Add(tileOllama); c0.Controls.Add(tileVllm);

            BuildLlamaPanel();
            BuildOllamaPanel();
            BuildVllmPanel();

            // ---- 一键检查 (放在引擎面板下面, y 随面板高度变化) ----
            cardCheck = UiKit.Card(pageModel, 12, 700, CardW, 250, "一键检查");
            btnOneClick = UiKit.PrimaryBtn(cardCheck, "一键检查", 16, 42, 116, 32);
            lblCheckBadge = new Label
            {
                Location = new Point(144, 42), Size = new Size(360, 32),
                Font = UiKit.H3, TextAlign = ContentAlignment.MiddleLeft
            };
            cardCheck.Controls.Add(lblCheckBadge);
            var lnkAdv = new LinkLabel
            {
                Text = "运行预设在「高级设置」里 →", Location = new Point(490, 48), Size = new Size(190, 20),
                LinkColor = UiKit.Accent, ActiveLinkColor = UiKit.AccentDark, Font = UiKit.Small
            };
            lnkAdv.LinkClicked += (s, e) => ShowPage(pageAdvanced, navAdvanced);
            cardCheck.Controls.Add(lnkAdv);
            rtbCheck = new RichTextBox
            {
                Location = new Point(16, 84), Size = new Size(CardW - 32, 150),
                ReadOnly = true, Font = UiKit.Mono, BorderStyle = BorderStyle.None,
                BackColor = UiKit.InputBg, ForeColor = UiKit.Text, Tag = UiKit.RInput
            };
            cardCheck.Controls.Add(rtbCheck);

            btnOneClick.Click += async (s, e) => await RunOneClickCheckAsync();
        }

        // ---------- llama.cpp 面板 ----------
        private void BuildLlamaPanel()
        {
            pnlLlama = new Panel { Location = new Point(0, EngineTop), Size = new Size(PageW, 336), Visible = false, BackColor = UiKit.AppBg, Tag = UiKit.RAppBg };
            pageModel.Controls.Add(pnlLlama);
            int y = 0;

            var c1 = UiKit.Card(pnlLlama, 12, y, CardW, 176, "模型文件 (GGUF)");
            UiKit.Field(c1, "主模型", 16, 40, 200);
            txtLlamaModel = UiKit.Input(c1, 16, 64, 500);
            btnBrowseModel = UiKit.Btn(c1, "浏览", 524, 62, 72, 28);
            btnFindModel = UiKit.Btn(c1, "自动查找", 602, 62, 78, 28);
            lblLlamaValid = new Label { Location = new Point(16, 94), Size = new Size(600, 20), Font = UiKit.Small };
            c1.Controls.Add(lblLlamaValid);
            chkVision = UiKit.Check(c1, "启用视觉模型 (看图用, 关掉可省显存给专家)", 16, 116, 500);
            txtMmproj = UiKit.Input(c1, 16, 142, 500);
            btnBrowseMmproj = UiKit.Btn(c1, "浏览", 524, 140, 72, 28);
            c1.Controls.Add(btnBrowseMmproj);
            y += 188;

            var c2 = UiKit.Card(pnlLlama, 12, y, CardW, 140, "引擎程序 (llama-server.exe)");
            UiKit.Field(c2, "引擎目录", 16, 40, 200);
            UiKit.Note(c2, "留空则按 PATH 找", 120, 41, 300);
            txtLlamaDir = UiKit.Input(c2, 16, 64, 400);
            btnBrowseLlamaDir = UiKit.Btn(c2, "浏览", 424, 62, 64, 28);
            btnDownloadLlama = UiKit.Btn(c2, "自动下载", 494, 62, 88, 28);
            btnCheckLlama = UiKit.Btn(c2, "查版本", 588, 62, 92, 28);
            lblCuda = UiKit.Badge(c2, "CUDA 可用", 16, 98, 96, 24,
                UiKit.SuccessSoft, UiKit.Success);
            lblCuda.Visible = false;
            lblLlamaVer = UiKit.Note(c2, "", 122, 100, 558);
            UiKit.Note(c2, "换模型 / 换引擎时缺的 flag 写在「高级设置 → 附加命令行参数」里。", 16, 122, 664);

            btnBrowseModel.Click += (s, e) => BrowseFile(txtLlamaModel, "选择 GGUF 模型文件");
            btnBrowseMmproj.Click += (s, e) => BrowseFile(txtMmproj, "选择 mmproj 文件");
            btnBrowseLlamaDir.Click += async (s, e) =>
            {
                using (var d = new FolderBrowserDialog { Description = "选择引擎目录 (里面要有 llama-server.exe); 留空则按 PATH 找" })
                    if (d.ShowDialog() == DialogResult.OK) { txtLlamaDir.Text = d.SelectedPath; await RefreshEngineInfoAsync(); }
            };
            btnFindModel.Click += async (s, e) =>
            {
                btnFindModel.Enabled = false;
                try
                {
                    var found = await owner.FindModelFileAsync();
                    if (found != null)
                    {
                        txtLlamaModel.Text = found;
                        var mm = owner.FindMmprojFile(found);
                        if (mm != null) txtMmproj.Text = mm;
                        RefreshModelValid();
                    }
                    else MessageBox.Show("没找到模型, 请点 [浏览] 手动选。", "未找到");
                }
                finally { btnFindModel.Enabled = true; }
            };
            btnDownloadLlama.Click += async (s, e) =>
            {
                var dir = txtLlamaDir.Text.Trim();
                if (string.IsNullOrEmpty(dir))
                {
                    MessageBox.Show("先填一个引擎目录 (模型和运行库会解到那里)。", "自动下载");
                    return;
                }
                btnDownloadLlama.Enabled = false;
                try
                {
                    await owner.InstallLlamaCppAsync(dir);
                    await RefreshEngineInfoAsync();
                    MessageBox.Show("llama.cpp 下载完成。", "完成");
                }
                catch (Exception ex) { MessageBox.Show("下载失败:\n" + ex.Message, "失败"); }
                finally { btnDownloadLlama.Enabled = true; }
            };
            btnCheckLlama.Click += async (s, e) => await RefreshEngineInfoAsync();
            txtLlamaModel.TextChanged += (s, e) => RefreshModelValid();
            chkVision.CheckedChanged += (s, e) =>
            {
                txtMmproj.Enabled = chkVision.Checked;
                btnBrowseMmproj.Enabled = chkVision.Checked;
                lblVisionHint.ForeColor = chkVision.Checked ? UiKit.SubText : UiKit.SubText;
            };
            lblVisionHint = UiKit.Note(c1, "关闭视觉模型可省出显存。", 300, 118, 380);
            lblVisionHint.Visible = false;
        }

        // ---------- ollama 面板 ----------
        private void BuildOllamaPanel()
        {
            pnlOllama = new Panel { Location = new Point(0, EngineTop), Size = new Size(PageW, 456), Visible = false, BackColor = UiKit.AppBg, Tag = UiKit.RAppBg };
            pageModel.Controls.Add(pnlOllama);
            int y = 0;

            var c1 = UiKit.Card(pnlOllama, 12, y, CardW, 176, "引擎程序 (ollama.exe)");
            UiKit.Field(c1, "引擎目录", 16, 40, 200);
            UiKit.Note(c1, "留空则按 PATH / 已装位置找", 120, 41, 300);
            txtOllamaDir = UiKit.Input(c1, 16, 64, 400);
            btnBrowseOllamaDir = UiKit.Btn(c1, "浏览", 424, 62, 64, 28);
            btnDetectOllama = UiKit.Btn(c1, "检测已装", 494, 62, 88, 28);
            btnCheckOllama = UiKit.Btn(c1, "查版本", 588, 62, 92, 28);
            UiKit.Field(c1, "下载方案", 16, 100, 90);
            cmbVariant = UiKit.Pick(c1, 110, 98, 320);
            cmbVariant.Items.AddRange(new object[]
            {
                "自动 (按显卡推荐)",
                "仅 CPU (约 31 MB, 没显卡时用)",
                "Vulkan (约 43 MB, A 卡 / 核显)",
                "CUDA v12 (约 1.06 GB, GTX/RTX 10~40 系)",
                "CUDA v13 (约 0.70 GB, RTX 50 系)"
            });
            cmbVariant.SelectedIndex = 0;
            btnDownloadOllama = UiKit.PrimaryBtn(c1, "下载引擎", 440, 96, 110, 28);
            lblGpuInfo = UiKit.Note(c1, "", 16, 128, 664);
            lblOllamaVer = UiKit.Note(c1, "", 16, 148, 664);
            y += 188;

            var c2 = UiKit.Card(pnlOllama, 12, y, CardW, 262, "模型 (按标签)");
            UiKit.Field(c2, "模型标签", 16, 40, 90);
            cmbOllamaModel = new ComboBox
            {
                Location = new Point(110, 38), Size = new Size(310, 24),
                FlatStyle = FlatStyle.Flat, BackColor = UiKit.InputBg, ForeColor = UiKit.Text, Tag = UiKit.RInput
            };
            c2.Controls.Add(cmbOllamaModel);
            btnRefreshModels = UiKit.Btn(c2, "刷新", 428, 36, 60, 28);
            btnPullModel = UiKit.Btn(c2, "下载模型", 494, 36, 88, 28);
            btnImportGguf = UiKit.Btn(c2, "导入 GGUF", 588, 36, 92, 28);
            lblModelInfo = UiKit.Note(c2, "", 16, 70, 664);

            prgDownload = new ProgressBar
            {
                Location = new Point(16, 96), Size = new Size(664, 10),
                Style = ProgressBarStyle.Continuous
            };
            c2.Controls.Add(prgDownload);
            lblDlStatus = UiKit.Note(c2, "点 [一键配置] 开始; 已下载的部分会自动续传。", 16, 112, 664);

            btnConfigure = UiKit.PrimaryBtn(c2, "一键配置 (引擎 → 模型)", 16, 140, 260, 34);
            btnCancelDl = UiKit.Btn(c2, "取消", 286, 140, 80, 34);
            btnCancelDl.Enabled = false;
            lblDeployHint = UiKit.Note(c2, "", 376, 148, 300);
            UiKit.Note(c2,
                "已经装好 ollama 或模型? 上面选目录、在下拉里选已装模型即可, 不会重新下载。\r\n"
                + "这里不会启动服务 —— 配置完回主界面点 [启动]。下载模型时会临时拉一个 ollama 服务, 下完自动关。",
                16, 186, 664, 40);

            btnBrowseOllamaDir.Click += async (s, e) =>
            {
                using (var d = new FolderBrowserDialog { Description = "选择 ollama 所在目录 (里面要有 ollama.exe)" })
                    if (d.ShowDialog() == DialogResult.OK) { txtOllamaDir.Text = d.SelectedPath; await RefreshEngineInfoAsync(); }
            };
            btnDetectOllama.Click += async (s, e) =>
            {
                var dir = owner.DetectOllamaEngineDir();
                if (dir == null)
                {
                    MessageBox.Show("本机没找到 ollama。\n可以点 [下载引擎] 自动下载, 或自己下载后把目录填到上面。", "检测已装");
                    return;
                }
                txtOllamaDir.Text = dir;
                await RefreshEngineInfoAsync();
                MessageBox.Show("已找到 ollama:\n" + dir, "检测已装");
            };
            btnCheckOllama.Click += async (s, e) => await RefreshEngineInfoAsync();
            btnDownloadOllama.Click += async (s, e) =>
            {
                var dir = txtOllamaDir.Text.Trim();
                if (string.IsNullOrEmpty(dir)) dir = OllamaSetup.DefaultInstallDir;
                SetDeployUi(true);
                dlCts = new CancellationTokenSource();
                try
                {
                    await owner.InstallOllamaAsync(dir, CurrentVariant(), ReportProgress, dlCts.Token);
                    txtOllamaDir.Text = dir;
                    await RefreshEngineInfoAsync();
                    MessageBox.Show("ollama 下载完成, 目录:\n" + dir, "完成");
                }
                catch (OperationCanceledException) { lblDlStatus.Text = "已取消下载。"; }
                catch (Exception ex) { MessageBox.Show("下载失败:\n" + ex.Message, "失败"); }
                finally { SetDeployUi(false); }
            };
            btnRefreshModels.Click += (s, e) => RefreshOllamaModels();
            btnPullModel.Click += async (s, e) => await RunPullModelAsync();
            btnImportGguf.Click += async (s, e) => await RunImportGgufAsync();
            btnConfigure.Click += async (s, e) => await RunConfigureAsync();
            btnCancelDl.Click += (s, e) => { if (dlCts != null) { try { dlCts.Cancel(); } catch { } } };
            cmbOllamaModel.TextChanged += (s, e) =>
            {
                if (loading) return;
                if (txtAlias != null) txtAlias.Text = cmbOllamaModel.Text.Trim();
                RefreshOllamaModelValid();
            };
        }

        // ---------- vLLM 面板 ----------
        private void BuildVllmPanel()
        {
            pnlVllm = new Panel { Location = new Point(0, EngineTop), Size = new Size(PageW, 296), Visible = false, BackColor = UiKit.AppBg, Tag = UiKit.RAppBg };
            pageModel.Controls.Add(pnlVllm);
            int y = 0;

            var c1 = UiKit.Card(pnlVllm, 12, y, CardW, 136, "模型 (HuggingFace 格式)");
            UiKit.Field(c1, "模型目录 / HF 名", 16, 40, 200);
            txtVllmModel = UiKit.Input(c1, 16, 64, 500);
            btnBrowseVllmModel = UiKit.Btn(c1, "浏览", 524, 62, 72, 28);
            lblVllmValid = new Label { Location = new Point(16, 94), Size = new Size(600, 20), Font = UiKit.Small };
            c1.Controls.Add(lblVllmValid);
            UiKit.Note(c1, "填目录或 HF 模型名 (如 Qwen/Qwen3-30B-A3B); 不要填 .gguf。首次启动会联网下载。", 16, 112, 664);
            y += 148;

            var c2 = UiKit.Card(pnlVllm, 12, y, CardW, 140, "引擎程序 (vllm.exe)");
            UiKit.Field(c2, "引擎目录", 16, 40, 200);
            UiKit.Note(c2, "留空则按 PATH 找", 120, 41, 300);
            txtVllmDir = UiKit.Input(c2, 16, 64, 400);
            btnBrowseVllmDir = UiKit.Btn(c2, "浏览", 424, 62, 64, 28);
            btnCheckVllm = UiKit.Btn(c2, "查版本", 588, 62, 92, 28);
            lblVllmVer = UiKit.Note(c2, "", 16, 98, 664);
            UiKit.Note(c2, "vLLM 需要自己安装 (pip install vllm), 本程序不支持自动下载。显存比例 / 张量并行在「高级设置」里。", 16, 118, 664);

            btnBrowseVllmModel.Click += (s, e) =>
            {
                using (var d = new FolderBrowserDialog { Description = "选择 HuggingFace 格式的模型目录 (也可以直接手填 HF 模型名)" })
                    if (d.ShowDialog() == DialogResult.OK) txtVllmModel.Text = d.SelectedPath;
            };
            btnBrowseVllmDir.Click += async (s, e) =>
            {
                using (var d = new FolderBrowserDialog { Description = "选择 vLLM 目录 (里面要有 vllm.exe); 留空则按 PATH 找" })
                    if (d.ShowDialog() == DialogResult.OK) { txtVllmDir.Text = d.SelectedPath; await RefreshEngineInfoAsync(); }
            };
            btnCheckVllm.Click += async (s, e) => await RefreshEngineInfoAsync();
            txtVllmModel.TextChanged += (s, e) => RefreshModelValid();
        }

        // ---------- 引擎切换 ----------
        /// <summary>选哪个引擎, 就只显示那个引擎的配置面板 (其余两块隐藏)。</summary>
        private void ShowEngine(int index)
        {
            if (index < 0 || index >= Engines.Ids.Length) index = 0;
            // 先把上一个面板里填的东西记下来, 切回来时还在
            SavePanelToCache(selEngine);
            selEngine = Engines.Ids[index];

            tileLlama.Selected = selEngine == "llamacpp";
            tileOllama.Selected = selEngine == "ollama";
            tileVllm.Selected = selEngine == "vllm";

            pnlLlama.Visible = selEngine == "llamacpp";
            pnlOllama.Visible = selEngine == "ollama";
            pnlVllm.Visible = selEngine == "vllm";

            LoadPanelFromCache(selEngine);

            // 一键检查卡片跟着当前面板的高度走
            int h = selEngine == "llamacpp" ? 336 : selEngine == "ollama" ? 456 : 296;
            cardCheck.Location = new Point(12, EngineTop + h + 12);
            pageModel.Height = EngineTop + h + 12 + 250 + 20;

            if (selEngine == "ollama")
            {
                string reason;
                owner.RecommendOllamaVariant(out reason);
                lblGpuInfo.Text = reason;
                RefreshOllamaModels();
            }
            RefreshModelValid();
        }

        private void SavePanelToCache(string engineId)
        {
            if (engineId == "llamacpp")
            {
                modelCache["llamacpp"] = txtLlamaModel.Text;
                dirCache["llamacpp"] = txtLlamaDir.Text;
            }
            else if (engineId == "ollama")
            {
                modelCache["ollama"] = cmbOllamaModel.Text;
                dirCache["ollama"] = txtOllamaDir.Text;
            }
            else if (engineId == "vllm")
            {
                modelCache["vllm"] = txtVllmModel.Text;
                dirCache["vllm"] = txtVllmDir.Text;
            }
        }

        private void LoadPanelFromCache(string engineId)
        {
            // 注意: 这里必须保留外层的 loading 值。LoadFromDraft 正在调用本方法时如果被置成 false,
            // 后面 chkApiKey.Checked 赋值会触发 AutoSaveKeys, 用还没填充的列表把已保存的密钥清空。
            var prevLoading = loading;
            loading = true;
            try
            {
                string m, d;
                modelCache.TryGetValue(engineId, out m);
                dirCache.TryGetValue(engineId, out d);
                if (engineId == "llamacpp")
                {
                    txtLlamaModel.Text = m ?? "";
                    txtLlamaDir.Text = d ?? "";
                }
                else if (engineId == "ollama")
                {
                    cmbOllamaModel.Text = m ?? "";
                    txtOllamaDir.Text = d ?? "";
                }
                else
                {
                    txtVllmModel.Text = m ?? "";
                    txtVllmDir.Text = d ?? "";
                }
            }
            finally { loading = prevLoading; }
        }

        /// <summary>界面上当前选中的引擎。</summary>
        private IInferenceEngine CurrentEngine() { return Engines.Create(selEngine); }

        private string CurrentModelText()
        {
            if (selEngine == "llamacpp") return txtLlamaModel.Text.Trim();
            if (selEngine == "ollama") return cmbOllamaModel.Text.Trim();
            return txtVllmModel.Text.Trim();
        }

        private string CurrentDirText()
        {
            if (selEngine == "llamacpp") return txtLlamaDir.Text.Trim();
            if (selEngine == "ollama") return txtOllamaDir.Text.Trim();
            return txtVllmDir.Text.Trim();
        }

        // ---------- ollama 下载 / 配置 ----------
        private OllamaVariant CurrentVariant()
        {
            var i = cmbVariant == null ? 0 : cmbVariant.SelectedIndex;
            if (i < 0 || i > 4) i = 0;
            return (OllamaVariant)i;
        }

        /// <summary>列出本机已经装好的 ollama 模型 (读 manifest 目录, 不需要服务在跑)。</summary>
        private void RefreshOllamaModels()
        {
            if (cmbOllamaModel == null) return;
            var models = owner.ListOllamaModels();
            var cur = cmbOllamaModel.Text;
            cmbOllamaModel.Items.Clear();
            foreach (var m in models) cmbOllamaModel.Items.Add(m.Tag);
            if (!string.IsNullOrWhiteSpace(cur)) cmbOllamaModel.Text = cur;
            else if (models.Count > 0) cmbOllamaModel.SelectedIndex = 0;

            if (models.Count == 0)
                lblModelInfo.Text = "本机还没有 ollama 模型。填好标签后点 [下载模型] 或 [一键配置]。";
            else
            {
                var names = new List<string>();
                foreach (var m in models) names.Add(m.SizeGb > 0 ? m.Tag + " (" + m.SizeGb.ToString("0.0") + "G)" : m.Tag);
                var joined = string.Join("、", names.ToArray());
                if (joined.Length > 86) joined = joined.Substring(0, 84) + "…";
                lblModelInfo.Text = "本机已装 " + models.Count + " 个: " + joined;
            }
            RefreshOllamaModelValid();
        }

        private void RefreshOllamaModelValid()
        {
            var tag = cmbOllamaModel.Text.Trim();
            if (string.IsNullOrEmpty(tag))
            {
                lblModelInfo.ForeColor = UiKit.SubText;
                return;
            }
            lblModelInfo.ForeColor = OllamaSetup.IsModelInstalled(tag) ? UiKit.Success : UiKit.Warn;
        }

        /// <summary>后台线程回调: 切回界面线程再更新。</summary>
        private void ReportProgress(DownloadProgress p)
        {
            if (p == null || IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke((Action)(() => ApplyProgress(p))); }
            catch { }
        }

        private void ApplyProgress(DownloadProgress p)
        {
            if (IsDisposed) return;
            try
            {
                if (p.Total > 0)
                {
                    prgDownload.Style = ProgressBarStyle.Continuous;
                    prgDownload.Maximum = 100;
                    prgDownload.Value = Math.Max(0, Math.Min(100, p.Percent));
                }
                else prgDownload.Style = ProgressBarStyle.Marquee;

                var s = p.Stage ?? "";
                if (!string.IsNullOrEmpty(p.Detail)) s += " · " + p.Detail;
                if (p.Done > 0 || p.Total > 0)
                    s += "   " + DownloadProgress.FormatSize(p.Done)
                        + (p.Total > 0 ? " / " + DownloadProgress.FormatSize(p.Total) + " (" + p.Percent + "%)" : "");
                if (p.SpeedBps > 0) s += "   速度 " + DownloadProgress.FormatSpeed(p.SpeedBps);
                if (p.EtaSeconds >= 0) s += "   预计剩余 " + DownloadProgress.FormatEta(p.EtaSeconds);
                lblDlStatus.Text = s;
            }
            catch { }
        }

        private void SetDeployUi(bool running)
        {
            deployBusy = running;
            foreach (var b in new[] { btnConfigure, btnPullModel, btnImportGguf, btnRefreshModels,
                                      btnDetectOllama, btnDownloadOllama })
                if (b != null) b.Enabled = !running;
            if (btnCancelDl != null) btnCancelDl.Enabled = running;
            if (lblDeployHint != null) lblDeployHint.Text = running ? "进行中, 可随时取消" : "";
        }

        /// <summary>一键配置: 引擎 (没有就下) → 模型 (没有就 pull)。只配置, 不启动服务。</summary>
        private async Task RunConfigureAsync()
        {
            if (deployBusy) return;
            var tag = cmbOllamaModel.Text.Trim();
            if (string.IsNullOrEmpty(tag))
            {
                MessageBox.Show("先填模型标签, 例如 qwen3:30b。", "一键配置");
                return;
            }
            SetDeployUi(true);
            dlCts = new CancellationTokenSource();
            try
            {
                var dir = await owner.ConfigureOllamaAsync(txtOllamaDir.Text.Trim(), CurrentVariant(), tag,
                    ReportProgress, dlCts.Token);
                txtOllamaDir.Text = dir;
                cmbOllamaModel.Text = tag;
                txtAlias.Text = tag;
                // 主窗口已经按新配置存盘了, 草稿要跟上, 否则 [保存并应用] 会把它覆盖回去
                draft.Engine = "ollama";
                draft.LlamaDir = dir;
                draft.ModelAlias = tag;
                dirCache["ollama"] = dir;
                modelCache["ollama"] = tag;
                ApplyProgress(new DownloadProgress { Stage = "✓ 配置完成, 回主界面点 [启动]", Detail = tag, Done = 1, Total = 1 });
                RefreshOllamaModels();
                await RefreshEngineInfoAsync();
            }
            catch (OperationCanceledException)
            {
                lblDlStatus.Text = "已取消。已下载的部分会保留, 再点一次会接着下。";
            }
            catch (Exception ex)
            {
                lblDlStatus.Text = "✗ " + ex.Message;
                MessageBox.Show("一键配置失败:\n" + ex.Message, "失败");
            }
            finally { SetDeployUi(false); }
        }

        private async Task RunPullModelAsync()
        {
            if (deployBusy) return;
            var tag = cmbOllamaModel.Text.Trim();
            if (string.IsNullOrEmpty(tag))
            {
                MessageBox.Show("先填模型标签, 例如 qwen3:30b。", "下载模型");
                return;
            }
            SetDeployUi(true);
            dlCts = new CancellationTokenSource();
            try
            {
                await owner.PullOllamaModelAsync(txtOllamaDir.Text.Trim(), tag, ReportProgress, dlCts.Token);
                txtAlias.Text = tag;
                modelCache["ollama"] = tag;
                ApplyProgress(new DownloadProgress { Stage = "✓ 模型下载完成", Detail = tag, Done = 1, Total = 1 });
                RefreshOllamaModels();
            }
            catch (OperationCanceledException) { lblDlStatus.Text = "已取消下载。"; }
            catch (Exception ex)
            {
                lblDlStatus.Text = "✗ " + ex.Message;
                MessageBox.Show("下载模型失败:\n" + ex.Message, "失败");
            }
            finally { SetDeployUi(false); }
        }

        private async Task RunImportGgufAsync()
        {
            if (deployBusy) return;
            string gguf;
            using (var d = new OpenFileDialog { Filter = "GGUF 模型 (*.gguf)|*.gguf", Title = "选择要导入的 GGUF 模型" })
            {
                if (d.ShowDialog() != DialogResult.OK) return;
                gguf = d.FileName;
            }
            var name = AppConfig.DeriveAlias(gguf).ToLowerInvariant().Replace('_', '-');
            if (MessageBox.Show("把这个模型导入成 ollama 模型:\n\n文件: " + gguf + "\n模型名: " + name
                + "\n\n导入会复制一份模型, 大模型可能要几分钟。", "导入 GGUF",
                MessageBoxButtons.OKCancel) != DialogResult.OK) return;

            SetDeployUi(true);
            dlCts = new CancellationTokenSource();
            try
            {
                await owner.ImportOllamaGgufAsync(txtOllamaDir.Text.Trim(), gguf, name, ReportProgress, dlCts.Token);
                cmbOllamaModel.Text = name;
                txtAlias.Text = name;
                modelCache["ollama"] = name;
                RefreshOllamaModels();
            }
            catch (OperationCanceledException) { lblDlStatus.Text = "已取消导入。"; }
            catch (Exception ex)
            {
                lblDlStatus.Text = "✗ " + ex.Message;
                MessageBox.Show("导入失败:\n" + ex.Message, "失败");
            }
            finally { SetDeployUi(false); }
        }

        private void BrowseFile(TextBox target, string title)
        {
            using (var d = new OpenFileDialog { Filter = "GGUF 模型 (*.gguf)|*.gguf|所有文件 (*.*)|*.*", Title = title })
                if (d.ShowDialog() == DialogResult.OK) target.Text = d.FileName;
        }

        private void RefreshModelValid()
        {
            if (selEngine == "llamacpp")
            {
                var p = txtLlamaModel.Text;
                if (File.Exists(p))
                {
                    var gb = Math.Round(new FileInfo(p).Length / (1024.0 * 1024 * 1024), 2);
                    lblLlamaValid.Text = "✓ 文件有效 · " + gb + " GB";
                    lblLlamaValid.ForeColor = UiKit.Success;
                }
                else
                {
                    lblLlamaValid.Text = "文件不存在, 请点 [浏览] 或 [自动查找]。";
                    lblLlamaValid.ForeColor = UiKit.Danger;
                }
            }
            else if (selEngine == "vllm")
            {
                var p = txtVllmModel.Text;
                if (Directory.Exists(p))
                {
                    lblVllmValid.Text = "✓ 模型目录有效";
                    lblVllmValid.ForeColor = UiKit.Success;
                }
                else if (!string.IsNullOrWhiteSpace(p))
                {
                    lblVllmValid.Text = "按 HuggingFace 模型名处理 (首次启动会联网下载)。";
                    lblVllmValid.ForeColor = UiKit.Warn;
                }
                else
                {
                    lblVllmValid.Text = "请填模型目录或 HF 模型名。";
                    lblVllmValid.ForeColor = UiKit.Danger;
                }
            }
        }

        /// <summary>读当前引擎的版本 + CUDA 运行库 (后台跑, 不卡界面)。</summary>
        private async Task RefreshEngineInfoAsync()
        {
            var dir = CurrentDirText();
            var eng = CurrentEngine();
            if (selEngine == "llamacpp") lblLlamaVer.Text = "正在读取引擎信息...";
            else if (selEngine == "ollama") lblOllamaVer.Text = "正在读取引擎信息...";
            else lblVllmVer.Text = "正在读取引擎信息...";

            var ver = await Task.Run(() => MainForm.GetEngineVersion(dir, eng.Id));
            var cuda = eng.Id == "llamacpp" && await Task.Run(() => MainForm.HasCudaDlls(dir));
            var text = ver != null ? eng.DisplayName + ": " + ver : "未找到 " + eng.ExeName
                + (eng.SupportsAutoDownload ? ", 点 [自动下载] / [下载引擎]" : ", 请先自行安装");
            if (ver != null && eng.Id == "llamacpp" && !cuda) text += "  (没找到 cudart/cublas, 只能 CPU 推理)";

            if (selEngine == "llamacpp")
            {
                lblLlamaVer.Text = text;
                lblCuda.Visible = ver != null && cuda;
            }
            else if (selEngine == "ollama") lblOllamaVer.Text = text;
            else lblVllmVer.Text = text;
        }

        // ---------- 一键检查 ----------
        private async Task RunOneClickCheckAsync()
        {
            btnOneClick.Enabled = false;
            rtbCheck.Clear();
            lblCheckBadge.Text = "检查中...";
            lblCheckBadge.ForeColor = UiKit.SubText;
            AppendCheckLine("正在检查, 请稍候...", UiKit.SubText);
            try
            {
                var items = await owner.RunChecksAsync(BuildDraftFromControls());
                rtbCheck.Clear();
                int bad = 0;
                foreach (var it in items)
                {
                    if (!it.Ok) bad++;
                    AppendCheckLine((it.Ok ? "✓ " : "✗ ") + it.Title + " — " + it.Detail,
                        it.Ok ? UiKit.Success : UiKit.Danger);
                }
                if (bad == 0)
                {
                    lblCheckBadge.Text = "✓ 检查通过";
                    lblCheckBadge.ForeColor = UiKit.Success;
                }
                else
                {
                    lblCheckBadge.Text = "✗ " + bad + " 项未通过";
                    lblCheckBadge.ForeColor = UiKit.Danger;
                }
            }
            catch (Exception ex)
            {
                rtbCheck.Clear();
                AppendCheckLine("✗ 检查过程出错: " + ex.Message, UiKit.Danger);
                lblCheckBadge.Text = "✗ 检查失败";
                lblCheckBadge.ForeColor = UiKit.Danger;
            }
            finally
            {
                btnOneClick.Enabled = true;
                // 结果在卡片下半部分, 自动滚过去, 不用用户自己找
                try { contentPanel.AutoScrollPosition = new Point(0, cardCheck.Top); } catch { }
            }
        }

        private void AppendCheckLine(string text, Color color)
        {
            rtbCheck.SelectionStart = rtbCheck.TextLength;
            rtbCheck.SelectionLength = 0;
            rtbCheck.SelectionColor = color;
            rtbCheck.AppendText(text + "\r\n");
            rtbCheck.SelectionColor = rtbCheck.ForeColor;
        }

        // ================= 服务与 API 页 =================
        private void BuildServicePage()
        {
            pageService = NewPage("服务与 API", "本地服务地址、模型标识和访问密钥", 900);
            int y = 76;

            var c1 = UiKit.Card(pageService, 12, y, CardW, 150, "服务地址");
            UiKit.Field(c1, "监听地址", 16, 40, 120);
            UiKit.Field(c1, "端口", 440, 40, 60);
            txtListen = UiKit.Input(c1, 16, 64, 400);
            numPort = UiKit.Num(c1, 440, 64, 120, 1, 65535);
            lblPortStatus = new Label { Location = new Point(16, 94), Size = new Size(240, 20), Font = UiKit.Small };
            c1.Controls.Add(lblPortStatus);
            chkLan = UiKit.Check(c1, "允许局域网设备访问 (开启后监听 0.0.0.0, 建议同时启用密钥)", 16, 116, 600);
            y += 162;

            var c2 = UiKit.Card(pageService, 12, y, CardW, 170, "API 配置");
            UiKit.Field(c2, "模型名称", 16, 40, 100);
            txtAlias = UiKit.Input(c2, 120, 38, 420);
            UiKit.Field(c2, "API 地址", 16, 72, 100);
            txtApiUrl = UiKit.Input(c2, 120, 70, 420);
            txtApiUrl.ReadOnly = true;
            btnCopyApi = UiKit.Btn(c2, "复制", 552, 70, 128, 26);
            UiKit.Field(c2, "聊天地址", 16, 104, 100);
            txtChatUrl = UiKit.Input(c2, 120, 102, 420);
            txtChatUrl.ReadOnly = true;
            btnCopyChat = UiKit.Btn(c2, "复制", 552, 102, 128, 26);
            UiKit.Note(c2, "用 ollama 时, 模型名称就是模型标签; 用 llama.cpp / vLLM 时是接口里对外的模型名。", 16, 136, 664);
            y += 182;

            var c3 = UiKit.Card(pageService, 12, y, CardW, 296, "API 密钥");
            chkApiKey = UiKit.Check(c3, "启用 API 密钥验证", 16, 38, 220);
            lvKeys = new ListView
            {
                Location = new Point(16, 64), Size = new Size(664, 130),
                View = View.Details, FullRowSelect = true, CheckBoxes = true,
                HideSelection = false, GridLines = false, BorderStyle = BorderStyle.FixedSingle,
                BackColor = UiKit.InputBg, ForeColor = UiKit.Text, Tag = UiKit.RInput
            };
            lvKeys.Columns.Add("名称", 170);
            lvKeys.Columns.Add("密钥", 370);
            lvKeys.Columns.Add("状态", 100);
            c3.Controls.Add(lvKeys);

            UiKit.Field(c3, "名称", 16, 206, 50);
            txtKeyName = UiKit.Input(c3, 70, 204, 160);
            UiKit.Field(c3, "密钥", 244, 206, 50);
            txtKeyValue = UiKit.Input(c3, 294, 204, 386);
            txtKeyValue.UseSystemPasswordChar = true;

            btnGenKey = UiKit.Btn(c3, "生成", 16, 236, 68, 28);
            btnAddKey = UiKit.Btn(c3, "添加", 90, 236, 68, 28);
            btnUpdateKey = UiKit.Btn(c3, "更新选中", 164, 236, 92, 28);
            btnDelKey = UiKit.Btn(c3, "删除选中", 262, 236, 92, 28);
            btnShowKeys = UiKit.Btn(c3, "显示密钥", 360, 236, 92, 28);
            btnCopyKey = UiKit.Btn(c3, "复制", 458, 236, 68, 28);
            lblKeySaved = new Label
            {
                Text = "", Location = new Point(534, 238), Size = new Size(146, 22),
                Font = UiKit.Small, TextAlign = ContentAlignment.MiddleLeft
            };
            c3.Controls.Add(lblKeySaved);
            UiKit.Note(c3, "名称只给自己认人用; 勾选决定是否生效。增删改立即自动保存, 填好要点 [添加]。",
                16, 270, 664);
            y += 308;

            var c4 = UiKit.Card(pageService, 12, y, CardW, 136, "连接与跨域");
            UiKit.Field(c4, "连接测试超时", 16, 42, 110);
            numTimeout = UiKit.Num(c4, 130, 40, 100, 5, 3600);
            UiKit.Note(c4, "秒 (只用于本程序自己的连接测试)", 240, 42, 320);
            chkCors = UiKit.Check(c4, "允许跨域请求 (CORS)", 16, 72, 300);
            btnTestConn = UiKit.Btn(c4, "测试端口与连接", 16, 98, 150, 28);
            lblTestResult = new Label { Location = new Point(180, 102), Size = new Size(400, 20), Font = UiKit.Small };
            c4.Controls.Add(lblTestResult);

            chkLan.CheckedChanged += (s, e) =>
            {
                txtListen.Enabled = !chkLan.Checked;
                if (chkLan.Checked && !loading) txtListen.Text = "0.0.0.0";
                UpdateServiceUrls();
            };
            txtListen.TextChanged += (s, e) => UpdateServiceUrls();
            numPort.ValueChanged += (s, e) => { UpdateServiceUrls(); CheckPort(); };
            txtAlias.TextChanged += (s, e) => UpdateServiceUrls();
            chkApiKey.CheckedChanged += (s, e) => { UpdateKeyControlsEnabled(); AutoSaveKeys(); };
            btnCopyApi.Click += (s, e) => CopyText(txtApiUrl.Text, "API 地址");
            btnCopyChat.Click += (s, e) => CopyText(txtChatUrl.Text, "聊天地址");

            btnGenKey.Click += (s, e) =>
            {
                txtKeyValue.Text = GenerateKey();
                txtKeyValue.UseSystemPasswordChar = false;
                txtKeyValue.Focus();
                txtKeyValue.SelectAll();
            };
            btnAddKey.Click += (s, e) => { if (AddKeyFromInputs()) AutoSaveKeys(); };
            btnUpdateKey.Click += (s, e) => { if (UpdateSelectedKey()) AutoSaveKeys(); };
            btnDelKey.Click += (s, e) =>
            {
                if (lvKeys.SelectedItems.Count == 0) { MessageBox.Show("先在列表里选中要删除的密钥。", "删除密钥"); return; }
                lvKeys.Items.Remove(lvKeys.SelectedItems[0]);
                AutoSaveKeys();
            };
            btnShowKeys.Click += (s, e) =>
            {
                showKeys = !showKeys;
                btnShowKeys.Text = showKeys ? "隐藏密钥" : "显示密钥";
                RebuildKeyList();
            };
            btnCopyKey.Click += (s, e) =>
            {
                var k = SelectedOrInputKey();
                if (string.IsNullOrEmpty(k)) { MessageBox.Show("先选中一个密钥, 或在密钥框里填一个。", "复制密钥"); return; }
                CopyText(k, "密钥", true);
            };
            lvKeys.SelectedIndexChanged += (s, e) =>
            {
                if (lvKeys.SelectedItems.Count == 0) return;
                var k = lvKeys.SelectedItems[0].Tag as ApiKeyEntry;
                if (k == null) return;
                txtKeyName.Text = k.Name;
                txtKeyValue.Text = k.Key;
            };
            lvKeys.ItemChecked += (s, e) =>
            {
                if (e.Item.SubItems.Count > 2) e.Item.SubItems[2].Text = e.Item.Checked ? "启用" : "停用";
                AutoSaveKeys();
            };

            btnTestConn.Click += async (s, e) =>
            {
                lblTestResult.Text = "测试中..."; lblTestResult.ForeColor = UiKit.SubText;
                var ok = await owner.TestConnectionAsync(txtListen.Text.Trim(), (int)numPort.Value,
                    FirstListKey(), chkApiKey.Checked, (int)numTimeout.Value);
                lblTestResult.Text = ok ? "✓ 检查通过" : "✗ 不通: 服务未启动或端口被占用";
                lblTestResult.ForeColor = ok ? UiKit.Success : UiKit.Danger;
            };
        }

        private void CopyText(string text, string what, bool secret = false)
        {
            try
            {
                Clipboard.SetText(text ?? "");
                MessageBox.Show(secret ? what + "已复制。" : "已复制:\n" + text, "已复制");
            }
            catch (Exception ex)
            {
                MessageBox.Show("复制失败: " + ex.Message, "复制失败");
            }
        }

        private static string GenerateKey()
        {
            var bytes = new byte[16];
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create())
                rng.GetBytes(bytes);
            var sb = new StringBuilder("sk-");
            foreach (var b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        private static string MaskKey(string k)
        {
            if (string.IsNullOrEmpty(k)) return "";
            if (k.Length <= 10) return new string('•', k.Length);
            return k.Substring(0, 6) + "••••••••" + k.Substring(k.Length - 4);
        }

        private static bool IsValidKey(string k)
        {
            return !string.IsNullOrWhiteSpace(k)
                && k.IndexOf(',') < 0 && k.IndexOf(' ') < 0 && k.IndexOf('"') < 0;
        }

        private void AddKeyItem(ApiKeyEntry k)
        {
            var it = new ListViewItem(k.Name);
            it.SubItems.Add(showKeys ? k.Key : MaskKey(k.Key));
            it.SubItems.Add(k.Enabled ? "启用" : "停用");
            it.Checked = k.Enabled;
            it.Tag = k;
            lvKeys.Items.Add(it);
        }

        private void RebuildKeyList()
        {
            suppressKeySave = true;
            try
            {
                lvKeys.BeginUpdate();
                lvKeys.Items.Clear();
                if (draft.ApiKeys != null)
                    foreach (var k in draft.ApiKeys) if (k != null) AddKeyItem(k);
                lvKeys.EndUpdate();
            }
            finally { suppressKeySave = false; }
        }

        /// <summary>
        /// 密钥有任何变化 (添加 / 更新 / 删除 / 勾选 / 开关"启用密钥验证") 就立刻落盘, 不用等 [保存并应用]。
        /// 只写密钥相关的两项, 其余还没保存的设置不受影响; 点 [取消] 也不会丢掉已加的密钥。
        /// </summary>
        private void AutoSaveKeys()
        {
            if (loading || suppressKeySave) return;
            SyncKeysFromList();
            var ok = owner.SaveApiKeysNow(draft.ApiKeys, chkApiKey.Checked);
            var usable = draft.EnabledKeyValues().Count;
            if (!ok)
            {
                lblKeySaved.Text = "✗ 保存失败";
                lblKeySaved.ForeColor = UiKit.Danger;
            }
            else if (chkApiKey.Checked && usable == 0)
            {
                lblKeySaved.Text = "⚠ 已保存, 无可用密钥";
                lblKeySaved.ForeColor = UiKit.Warn;
            }
            else
            {
                lblKeySaved.Text = "✓ 已保存 (" + usable + " 个)" + (owner.IsServiceRunning ? " 重启生效" : "");
                lblKeySaved.ForeColor = UiKit.Success;
            }
        }

        private void SyncKeysFromList()
        {
            var list = new List<ApiKeyEntry>();
            foreach (ListViewItem it in lvKeys.Items)
            {
                var k = it.Tag as ApiKeyEntry;
                if (k == null) continue;
                k.Enabled = it.Checked;
                list.Add(k);
            }
            draft.ApiKeys = list;
        }

        private string FirstListKey()
        {
            foreach (ListViewItem it in lvKeys.Items)
            {
                if (!it.Checked) continue;
                var k = it.Tag as ApiKeyEntry;
                if (k != null && !string.IsNullOrWhiteSpace(k.Key)) return k.Key;
            }
            return null;
        }

        private string SelectedOrInputKey()
        {
            if (lvKeys.SelectedItems.Count > 0)
            {
                var k = lvKeys.SelectedItems[0].Tag as ApiKeyEntry;
                if (k != null) return k.Key;
            }
            return txtKeyValue.Text.Trim();
        }

        private bool AddKeyFromInputs()
        {
            var key = txtKeyValue.Text.Trim();
            if (!IsValidKey(key))
            {
                MessageBox.Show("密钥不能为空, 也不能含逗号、空格或引号 (多个密钥靠逗号分隔)。\n可以点 [生成] 造一个。", "添加密钥");
                return false;
            }
            foreach (ListViewItem it in lvKeys.Items)
            {
                var exist = it.Tag as ApiKeyEntry;
                if (exist != null && exist.Key == key) { MessageBox.Show("这个密钥已经存在了。", "添加密钥"); return false; }
            }
            var name = txtKeyName.Text.Trim();
            if (string.IsNullOrEmpty(name)) name = "密钥 " + (lvKeys.Items.Count + 1);
            suppressKeySave = true;
            try { AddKeyItem(new ApiKeyEntry(name, key, true)); }
            finally { suppressKeySave = false; }
            txtKeyName.Text = "";
            txtKeyValue.Text = "";
            return true;
        }

        private bool UpdateSelectedKey()
        {
            if (lvKeys.SelectedItems.Count == 0) { MessageBox.Show("先在列表里选中要修改的密钥。", "更新密钥"); return false; }
            var key = txtKeyValue.Text.Trim();
            if (!IsValidKey(key))
            {
                MessageBox.Show("密钥不能为空, 也不能含逗号、空格或引号。", "更新密钥");
                return false;
            }
            var it = lvKeys.SelectedItems[0];
            var k = it.Tag as ApiKeyEntry;
            if (k == null) return false;
            var name = txtKeyName.Text.Trim();
            if (!string.IsNullOrEmpty(name)) k.Name = name;
            k.Key = key;
            it.Text = k.Name;
            it.SubItems[1].Text = showKeys ? k.Key : MaskKey(k.Key);
            return true;
        }

        private void UpdateKeyControlsEnabled()
        {
            var on = chkApiKey.Checked;
            lvKeys.Enabled = on;
            txtKeyName.Enabled = on; txtKeyValue.Enabled = on;
            btnGenKey.Enabled = on; btnAddKey.Enabled = on; btnUpdateKey.Enabled = on;
            btnDelKey.Enabled = on; btnShowKeys.Enabled = on; btnCopyKey.Enabled = on;
        }

        private void UpdateServiceUrls()
        {
            var h = chkLan.Checked ? "127.0.0.1" : (string.IsNullOrWhiteSpace(txtListen.Text) ? "127.0.0.1" : txtListen.Text.Trim());
            var p = (int)numPort.Value;
            txtApiUrl.Text = "http://" + h + ":" + p + "/v1";
            txtChatUrl.Text = "http://" + h + ":" + p;
        }

        private void CheckPort()
        {
            try
            {
                var l = new TcpListener(System.Net.IPAddress.Loopback, (int)numPort.Value);
                l.Start(); l.Stop();
                lblPortStatus.Text = "✓ 端口可用"; lblPortStatus.ForeColor = UiKit.Success;
            }
            catch
            {
                // 端口被占: 如果是本服务自己占着, 不算错
                if (owner.IsServerRunningOnPort((int)numPort.Value))
                { lblPortStatus.Text = "端口使用中 (本服务)"; lblPortStatus.ForeColor = UiKit.SubText; }
                else { lblPortStatus.Text = "✗ 端口被占用"; lblPortStatus.ForeColor = UiKit.Danger; }
            }
        }

        // ================= 高级设置页 =================
        private void BuildAdvancedPage()
        {
            pageAdvanced = NewPage("高级设置", "先选运行预设, 再按需要微调下面的参数; 每一档预设各存一份自己的参数。", 1220);
            UiKit.Badge(pageAdvanced, "高级用户", 180, 18, 80, 24, UiKit.WarnSoft, UiKit.Warn);
            int y = 76;

            var c0 = UiKit.Card(pageAdvanced, 12, y, CardW, 152, "运行预设");
            radioPerf = new RadioButton { Text = "高", Location = new Point(16, 40), Size = new Size(180, 24), Font = UiKit.H3, ForeColor = UiKit.Text, Tag = UiKit.RText };
            radioStd = new RadioButton { Text = "中", Location = new Point(216, 40), Size = new Size(180, 24), Font = UiKit.H3, ForeColor = UiKit.Text, Tag = UiKit.RText };
            radioEco = new RadioButton { Text = "低", Location = new Point(416, 40), Size = new Size(180, 24), Font = UiKit.H3, ForeColor = UiKit.Text, Tag = UiKit.RText };
            c0.Controls.Add(radioPerf); c0.Controls.Add(radioStd); c0.Controls.Add(radioEco);
            lblPresetDesc = UiKit.Note(c0, "", 16, 70, 664, 36);
            btnResetPreset = UiKit.Btn(c0, "恢复此预设默认值", 16, 112, 170, 30);
            UiKit.Note(c0, "只恢复当前选中的这一档, 另外两档不动。", 196, 118, 400);

            EventHandler presetChanged = (s, e) =>
            {
                if (loading) return;
                if (!radioPerf.Checked && !radioStd.Checked && !radioEco.Checked) return;
                var name = radioPerf.Checked ? "performance" : radioEco.Checked ? "efficiency" : "standard";
                if (name == draft.Profile) return;
                ReadAdvancedFromControls();   // 先把界面上的值落回"当前这一档"
                draft.Profile = name;         // 再切档
                LoadAdvancedFromDraft();      // 然后把新那一档的参数显示出来
                UpdatePresetUi();
                UpdateCtxPerSlotLabel();
            };
            radioPerf.CheckedChanged += presetChanged;
            radioStd.CheckedChanged += presetChanged;
            radioEco.CheckedChanged += presetChanged;
            btnResetPreset.Click += (s, e) => ResetCurrentPreset();
            y += 164;

            var c1 = UiKit.Card(pageAdvanced, 12, y, CardW, 214, "推理参数 (属于当前预设)");
            UiKit.Field(c1, "上下文长度", 16, 42, 150);
            cmbContext = UiKit.Pick(c1, 440, 40, 240);
            cmbContext.DropDownWidth = 220;
            cmbContext.Items.AddRange(ContextLabels);
            UiKit.Field(c1, "GPU 卸载层数", 16, 72, 150);
            cmbNgl = UiKit.Pick(c1, 440, 70, 240);
            cmbNgl.Items.AddRange(new object[] { "自动 (999)", "99", "40", "20", "10", "0" });
            chkMoe = UiKit.Check(c1, "启用 MoE 优化", 16, 104, 200);
            UiKit.Field(c1, "MoE 专家放内存的层数 (0-40)", 16, 132, 220);
            numNCpuMoe = UiKit.Num(c1, 440, 130, 240, 0, 40);
            lblMoeHint = UiKit.Note(c1, "前 N 层专家放内存, 其余放显卡。显存不足就 +2, 有余就 -1; 不启用视觉模型可再 -2。", 16, 158, 664);
            chkMtp = UiKit.Check(c1, "启用 MTP 推测解码", 16, 182, 200);
            UiKit.Field(c1, "推测深度 (1-3, 默认 1)", 240, 182, 180);
            cmbMtpNMax = UiKit.Pick(c1, 440, 180, 240);
            cmbMtpNMax.Items.AddRange(new object[] { "1", "2", "3" });
            y += 226;

            var c2 = UiKit.Card(pageAdvanced, 12, y, CardW, 216, "资源限制 (属于当前预设)");
            UiKit.Field(c2, "CPU 线程数", 16, 42, 120);
            lblThreads = UiKit.Note(c2, "", 140, 43, 280);
            numThreads = UiKit.Num(c2, 440, 40, 240, 1, 32);
            UiKit.Field(c2, "批处理大小 (-b)", 16, 74, 150);
            numBatch = UiKit.Num(c2, 440, 72, 240, 1, 8192);
            UiKit.Field(c2, "最大并发请求 (-np)", 16, 104, 150);
            numMaxConc = UiKit.Num(c2, 440, 102, 240, 1, 16);
            UiKit.Field(c2, "微批大小 (-ub)", 16, 134, 150);
            numUBatch = UiKit.Num(c2, 440, 132, 240, 1, 4096);
            chkAutoLower = UiKit.Check(c2, "内存不足时自动降低配置", 16, 160, 300);
            lblCtxPerSlot = UiKit.Note(c2, "", 16, 184, 664, 32);
            y += 228;

            var c2b = UiKit.Card(pageAdvanced, 12, y, CardW, 190, "模型能力与采样 (对三个预设都生效)");
            UiKit.Field(c2b, "温度 --temp", 16, 42, 150);
            numTemp = UiKit.Num(c2b, 440, 40, 240, 0, 2);
            numTemp.DecimalPlaces = 2; numTemp.Increment = 0.05M;
            UiKit.Field(c2b, "核采样 --top-p", 16, 72, 150);
            numTopP = UiKit.Num(c2b, 440, 70, 240, 0.01M, 1);
            numTopP.DecimalPlaces = 2; numTopP.Increment = 0.01M;
            UiKit.Field(c2b, "候选数 --top-k", 16, 102, 150);
            numTopK = UiKit.Num(c2b, 440, 100, 240, 0, 1000);
            UiKit.Field(c2b, "最小概率 --min-p", 16, 132, 150);
            numMinP = UiKit.Num(c2b, 440, 130, 240, 0, 1);
            numMinP.DecimalPlaces = 2; numMinP.Increment = 0.01M;
            chkPle = UiKit.Check(c2b, "PLE 表放内存 (-ot per_layer_token_embd=CPU; Qwen4 专用, 换别的模型请关掉)", 16, 160, 640);
            y += 202;

            var c2c = UiKit.Card(pageAdvanced, 12, y, CardW, 130, "附加命令行参数 (原样拼到末尾)");
            txtExtraArgs = UiKit.Input(c2c, 16, 40, 664);
            UiKit.Field(c2c, "vLLM 显存占用比例", 16, 74, 200);
            numVllmMem = UiKit.Num(c2c, 230, 72, 120, 0.1M, 1);
            numVllmMem.DecimalPlaces = 2; numVllmMem.Increment = 0.05M;
            UiKit.Field(c2c, "vLLM 张量并行卡数", 370, 74, 150);
            numVllmTp = UiKit.Num(c2c, 540, 72, 140, 1, 16);
            UiKit.Note(c2c, "换模型 / 换引擎时缺的 flag 写在这里, 不会改动上面的预设参数。", 16, 102, 664);
            y += 142;

            var c3 = UiKit.Card(pageAdvanced, 12, y, CardW, 150, "日志与诊断");
            UiKit.Field(c3, "日志级别", 16, 42, 120);
            cmbLogLevel = UiKit.Pick(c3, 440, 40, 240);
            cmbLogLevel.Items.AddRange(new object[] { "信息", "警告", "错误" });
            UiKit.Field(c3, "日志保存位置", 16, 74, 120);
            txtLogDir = UiKit.Input(c3, 150, 72, 400);
            var btnOpenLogDir = UiKit.Btn(c3, "打开文件夹", 560, 70, 120, 28);
            chkKeepLog = UiKit.Check(c3, "保存运行日志", 16, 104, 200);
            var lnkExport = new LinkLabel
            {
                Text = "导出诊断信息", Location = new Point(340, 106), Size = new Size(120, 20),
                LinkColor = UiKit.Accent, ActiveLinkColor = UiKit.AccentDark, Font = UiKit.Small
            };
            var lnkClear = new LinkLabel
            {
                Text = "清除日志", Location = new Point(480, 106), Size = new Size(80, 20),
                LinkColor = UiKit.Accent, ActiveLinkColor = UiKit.AccentDark, Font = UiKit.Small
            };
            UiKit.Note(c3, "ⓘ 不正确的参数可能导致服务无法启动。修改前建议先导出当前配置。", 16, 128, 664);

            chkMoe.CheckedChanged += (s, e) => { numNCpuMoe.Enabled = chkMoe.Checked; };
            chkMtp.CheckedChanged += (s, e) => { cmbMtpNMax.Enabled = chkMtp.Checked; };
            numThreads.ValueChanged += (s, e) => UpdateThreadsLabel();
            cmbContext.SelectedIndexChanged += (s, e) => UpdateCtxPerSlotLabel();
            numMaxConc.ValueChanged += (s, e) => UpdateCtxPerSlotLabel();
            btnOpenLogDir.Click += (s, e) =>
            {
                try { Directory.CreateDirectory(txtLogDir.Text); Process.Start(new ProcessStartInfo(txtLogDir.Text) { UseShellExecute = true }); }
                catch (Exception ex) { MessageBox.Show("打不开文件夹: " + ex.Message, "失败"); }
            };
            lnkExport.LinkClicked += (s, e) =>
            {
                using (var d = new SaveFileDialog { Filter = "文本文件 (*.txt)|*.txt", FileName = "Qwen4-诊断-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt" })
                    if (d.ShowDialog() == DialogResult.OK)
                    {
                        try { File.WriteAllText(d.FileName, owner.GetDiagnosticsText(), Encoding.UTF8); MessageBox.Show("已导出到:\n" + d.FileName, "已导出"); }
                        catch (Exception ex) { MessageBox.Show("导出失败: " + ex.Message, "失败"); }
                    }
            };
            lnkClear.LinkClicked += (s, e) =>
            {
                if (MessageBox.Show("清空日志框并截断日志文件?", "清除日志", MessageBoxButtons.YesNo) == DialogResult.Yes)
                    owner.ClearLog();
            };
        }

        private static string PresetDescription(string profile)
        {
            if (profile == "performance")
                return "高：吞吐优先。小显存 = MoE 专家 40 层放内存 + MTP + 单并发 (32K 上下文); "
                    + "大显存 (5090 等) = 专家全放显卡 + 双并发 + 大上下文。按本机显存自动选最优。";
            if (profile == "efficiency")
                return "低: 只卸载少量层, 关掉 MoE 与 MTP, 单并发。最省显存与内存, 最稳。";
            return "中: 混合卸载 + MTP, 多并发, 兼顾速度与多会话。";
        }

        private void UpdatePresetUi()
        {
            var p = draft.Profile;
            var prevLoading = loading;   // 同 LoadPanelFromCache: 不能把外层的 loading 冲掉
            loading = true;
            try
            {
                radioPerf.Checked = p == "performance";
                radioEco.Checked = p == "efficiency";
                radioStd.Checked = p != "performance" && p != "efficiency";
            }
            finally { loading = prevLoading; }
            lblPresetDesc.Text = PresetDescription(p);
        }

        private void ResetCurrentPreset()
        {
            var name = AppConfig.ProfileName(draft.Profile);
            double vram = draft.RuntimeVramGb;
            string vramLine = vram >= ProfileParams.BigVramGb
                ? "\n\n已检测到 " + vram.ToString("0.#") + "GB 显存, 将按【大显存】给推荐参数 (专家全放显卡、多并发)。"
                : (vram > 0 ? "\n\n已检测到 " + vram.ToString("0.#") + "GB 显存, 按小显存给保守参数。"
                            : "\n\n未检测到显存, 按小显存给保守参数。");
            if (MessageBox.Show("把【" + name + "】预设的参数恢复成默认值?" + vramLine
                + "\n\n另外两个预设和模型路径都不受影响。",
                "恢复预设默认", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            draft.ResetActiveProfile();
            LoadAdvancedFromDraft();
            UpdatePresetUi();
            UpdateCtxPerSlotLabel();
        }

        private void UpdateThreadsLabel()
        {
            lblThreads.Text = numThreads.Value == 16 ? "16 = 自动 (按 CPU 核数)" : ((int)numThreads.Value) + " 线程";
        }

        private void UpdateCtxPerSlotLabel()
        {
            // llama-server 把总上下文平分给 --parallel (-np) 个并发槽,
            // 每会话实际只有 Context / MaxConcurrent tokens, 提示词超过它就会报 exceed_context_size 错误。
            int ctx = SelectedContextTokens();
            int np = (int)numMaxConc.Value;
            if (np < 1) np = 1;
            int per = ctx / np;
            double kb = per * 4.5 / 1024.0;
            string kbText = kb < 100 ? kb.ToString("0.0") : Math.Round(kb).ToString("0");
            if (np > 1)
            {
                lblCtxPerSlot.ForeColor = UiKit.Warn;
                lblCtxPerSlot.Text = "每会话有效上下文 = " + kbText + " KB（" + per + " tokens）\r\n"
                    + "注意：" + np + " 个并发平分上下文，每会话只有 " + per + " tokens，超长提示词会报 exceed_context_size 错误；只用一个会话时把最大并发改成 1。";
            }
            else
            {
                lblCtxPerSlot.ForeColor = UiKit.SubText;
                lblCtxPerSlot.Text = "每会话有效上下文 = " + kbText + " KB（" + per + " tokens）。";
            }
        }

        private static void SuppressWheel(Control c)
        {
            c.MouseWheel += (s, e) =>
            {
                var h = e as HandledMouseEventArgs;
                if (h != null) h.Handled = true;
            };
        }

        // ================= 底部栏 =================
        private void BuildBottomBar()
        {
            var bar = new Panel
            {
                Location = new Point(0, ClientSize.Height - BarHeight),
                Size = new Size(ClientSize.Width, BarHeight), BackColor = UiKit.CardBg, Tag = UiKit.RCard
            };
            var lnkWizard = new LinkLabel
            {
                Text = "恢复全部出厂设置", Location = new Point(18, 20), Size = new Size(180, 20),
                LinkColor = UiKit.Accent, ActiveLinkColor = UiKit.AccentDark, Font = UiKit.Small
            };
            lnkWizard.LinkClicked += (s, e) =>
            {
                if (MessageBox.Show("恢复全部出厂设置?\n\n模型与引擎路径会保留, 其余全部回到默认值 (包括三个预设各自的参数和全部密钥)。",
                    "恢复全部出厂设置", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                var fresh = new AppConfig();
                fresh.LlamaDir = draft.LlamaDir;
                fresh.ModelFile = draft.ModelFile;
                fresh.MmprojFile = draft.MmprojFile;
                CopyDraft(fresh);
                LoadFromDraft();
                ShowEngine(Engines.IndexOf(draft.Engine));
                MessageBox.Show("已恢复出厂设置。请重新检查模型与引擎, 再点 [保存并应用]。", "已恢复");
            };
            bar.Controls.Add(lnkWizard);

            var btnCancel = UiKit.Btn(bar, "取消", 660, 12, 96, 32);
            var btnSave = UiKit.PrimaryBtn(bar, "保存并应用", 766, 12, 156, 32);
            lblWarn = new Label
            {
                Text = "⚠ 应用后运行中的服务会重启", Location = new Point(490, 18), Size = new Size(160, 22),
                ForeColor = UiKit.Warn, TextAlign = ContentAlignment.MiddleRight, Font = UiKit.Small
            };
            bar.Controls.Add(btnCancel);
            bar.Controls.Add(btnSave); bar.Controls.Add(lblWarn);
            Controls.Add(bar);

            btnCancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
            btnSave.Click += (s, e) =>
            {
                // 密钥框里填了内容却忘了点 [添加] —— 帮他补进列表, 免得"配好了却丢了"
                TryAdoptPendingKey();
                if (!ReadDraftFromControls()) return;
                try { draft.Save(); }
                catch (Exception ex)
                {
                    MessageBox.Show("保存配置失败:\n" + ex.Message, "保存失败");
                    return;
                }
                owner.ApplySettings(draft);
                DialogResult = DialogResult.OK;
                Close();
            };
        }

        private void CopyDraft(AppConfig src)
        {
            // 逐字段直接赋值, 不走序列化往返; 预设参数和密钥列表要深拷贝。
            draft.LlamaDir = src.LlamaDir;
            draft.ModelFile = src.ModelFile;
            draft.MmprojFile = src.MmprojFile;
            draft.VisionEnabled = src.VisionEnabled;
            draft.Engine = src.Engine;
            draft.PleEnabled = src.PleEnabled;
            draft.Temp = src.Temp;
            draft.TopP = src.TopP;
            draft.TopK = src.TopK;
            draft.MinP = src.MinP;
            draft.ExtraArgs = src.ExtraArgs;
            draft.VllmGpuMemUtil = src.VllmGpuMemUtil;
            draft.VllmTpSize = src.VllmTpSize;
            draft.Profile = src.Profile;
            draft.Perf.CopyFrom(src.Perf);
            draft.Std.CopyFrom(src.Std);
            draft.Eco.CopyFrom(src.Eco);
            draft.ListenAddress = src.ListenAddress;
            draft.AllowLan = src.AllowLan;
            draft.Port = src.Port;
            draft.ModelAlias = src.ModelAlias;
            draft.ApiKeyEnabled = src.ApiKeyEnabled;
            draft.ApiKeys = new List<ApiKeyEntry>();
            if (src.ApiKeys != null) foreach (var k in src.ApiKeys) draft.ApiKeys.Add(k.Clone());
            draft.RequestTimeoutSec = src.RequestTimeoutSec;
            draft.CorsEnabled = src.CorsEnabled;
            draft.AutoStartService = src.AutoStartService;
            draft.AutoStartBoot = src.AutoStartBoot;
            draft.CloseBehaviour = src.CloseBehaviour;
            draft.MinimizeToTray = src.MinimizeToTray;
            draft.NotifyOnStatus = src.NotifyOnStatus;
            draft.PopupOnError = src.PopupOnError;
            draft.Theme = src.Theme;
            draft.UiScale = src.UiScale;
            draft.Language = src.Language;
            draft.LogLevel = src.LogLevel;
            draft.LogDir = src.LogDir;
            draft.KeepLog = src.KeepLog;
        }

        // ================= 控件 <-> draft =================
        private void LoadFromDraft()
        {
            loading = true;
            suppressKeySave = true;   // 双保险: 载入期间任何密钥相关事件都不许写盘
            try
            {
                chkBoot.Checked = draft.AutoStartBoot;
                chkAutoStart.Checked = draft.AutoStartService;
                cmbClose.SelectedIndex = draft.CloseBehaviour == "exit" ? 1 : draft.CloseBehaviour == "ask" ? 2 : 0;
                chkMinimize.Checked = draft.MinimizeToTray;
                chkNotify.Checked = draft.NotifyOnStatus;
                chkPopup.Checked = draft.PopupOnError;
                cmbTheme.SelectedIndex = draft.Theme == "light" ? 1 : draft.Theme == "dark" ? 2 : 0;
                cmbScale.SelectedIndex = draft.UiScale >= 1.5 ? 2 : draft.UiScale >= 1.25 ? 1 : 0;
                cmbLang.SelectedIndex = 0;

                // 引擎面板的初值来自缓存 (缓存在构造函数里按 draft 填好了)
                LoadPanelFromCache(selEngine);
                chkVision.Checked = draft.VisionEnabled;
                txtMmproj.Text = draft.MmprojFile;
                txtMmproj.Enabled = draft.VisionEnabled;
                btnBrowseMmproj.Enabled = draft.VisionEnabled;
                chkPle.Checked = draft.PleEnabled;
                numTemp.Value = (decimal)draft.Temp;
                numTopP.Value = (decimal)draft.TopP;
                numTopK.Value = draft.TopK;
                numMinP.Value = (decimal)draft.MinP;
                txtExtraArgs.Text = draft.ExtraArgs ?? "";
                numVllmMem.Value = (decimal)draft.VllmGpuMemUtil;
                numVllmTp.Value = draft.VllmTpSize;

                txtListen.Text = draft.ListenAddress;
                txtListen.Enabled = !draft.AllowLan;
                numPort.Value = draft.Port;
                chkLan.Checked = draft.AllowLan;
                // 模型名称绝不能是空 (否则保存会被挡住)。空就按模型路径推一个出来。
                if (string.IsNullOrWhiteSpace(draft.ModelAlias)) draft.ModelAlias = AppConfig.DeriveAlias(draft.ModelFile);
                txtAlias.Text = draft.ModelAlias;
                chkApiKey.Checked = draft.ApiKeyEnabled;
                showKeys = false;
                btnShowKeys.Text = "显示密钥";
                RebuildKeyList();
                UpdateKeyControlsEnabled();
                numTimeout.Value = draft.RequestTimeoutSec;
                chkCors.Checked = draft.CorsEnabled;
                UpdateServiceUrls();
                CheckPort();

                LoadAdvancedFromDraft();
                UpdatePresetUi();
            }
            finally { suppressKeySave = false; loading = false; }
        }

        private void LoadAdvancedFromDraft()
        {
            // 下拉显示 KB, 用下标映射回 tokens; 非标准值取最接近的一档并回写 draft, 保证显示与存值一致。
            int ci = 0, best = int.MaxValue;
            for (int i = 0; i < ContextTokens.Length; i++)
            {
                int d = Math.Abs(ContextTokens[i] - draft.Context);
                if (d < best) { best = d; ci = i; }
            }
            cmbContext.SelectedIndex = ci;
            draft.Context = ContextTokens[ci];
            cmbNgl.SelectedItem = draft.Ngl >= 999 ? "自动 (999)" : draft.Ngl.ToString();
            if (cmbNgl.SelectedIndex < 0) cmbNgl.SelectedIndex = 0;
            chkMoe.Checked = draft.MoeEnabled;
            numNCpuMoe.Value = draft.NCpuMoe;
            numNCpuMoe.Enabled = draft.MoeEnabled;
            chkMtp.Checked = draft.MtpEnabled;
            cmbMtpNMax.SelectedItem = draft.MtpNMax.ToString();
            if (cmbMtpNMax.SelectedIndex < 0) cmbMtpNMax.SelectedIndex = 0;
            cmbMtpNMax.Enabled = draft.MtpEnabled;
            numThreads.Value = Math.Max(1, Math.Min(32, draft.Threads));
            UpdateThreadsLabel();
            numBatch.Value = draft.BatchSize;
            numUBatch.Value = draft.UBatch;
            numMaxConc.Value = draft.MaxConcurrent;
            UpdateCtxPerSlotLabel();
            chkAutoLower.Checked = draft.AutoLowerConfig;
            cmbLogLevel.SelectedIndex = draft.LogLevel == "warn" ? 1 : draft.LogLevel == "error" ? 2 : 0;
            txtLogDir.Text = draft.LogDir;
            chkKeepLog.Checked = draft.KeepLog;
        }

        /// <summary>把高级页控件的值写回"当前预设"那一档。</summary>
        private void ReadAdvancedFromControls()
        {
            draft.Context = SelectedContextTokens();
            draft.Ngl = ParseNgl(cmbNgl.Text);
            draft.MoeEnabled = chkMoe.Checked;
            draft.NCpuMoe = (int)numNCpuMoe.Value;
            draft.MtpEnabled = chkMtp.Checked;
            int nmax;
            draft.MtpNMax = int.TryParse(cmbMtpNMax.Text, out nmax) ? nmax : 1;
            draft.Threads = (int)numThreads.Value;
            draft.BatchSize = (int)numBatch.Value;
            draft.UBatch = (int)numUBatch.Value;
            draft.MaxConcurrent = (int)numMaxConc.Value;
            draft.AutoLowerConfig = chkAutoLower.Checked;
            draft.LogLevel = cmbLogLevel.SelectedIndex == 1 ? "warn" : cmbLogLevel.SelectedIndex == 2 ? "error" : "info";
            draft.LogDir = txtLogDir.Text.Trim();
            draft.KeepLog = chkKeepLog.Checked;
        }

        /// <summary>用界面上的当前值拼一份配置 (不校验, 只给"一键检查"和"测试连接"用)。</summary>
        private AppConfig BuildDraftFromControls()
        {
            var c = draft.Clone();
            c.Engine = selEngine;
            c.LlamaDir = CurrentDirText();
            if (selEngine == "ollama") c.ModelAlias = CurrentModelText();
            else c.ModelFile = CurrentModelText();
            c.MmprojFile = txtMmproj.Text.Trim();
            c.VisionEnabled = chkVision.Checked;
            c.PleEnabled = chkPle.Checked;
            c.Temp = (double)numTemp.Value;
            c.TopP = (double)numTopP.Value;
            c.TopK = (int)numTopK.Value;
            c.MinP = (double)numMinP.Value;
            c.ExtraArgs = txtExtraArgs.Text.Trim();
            c.VllmGpuMemUtil = (double)numVllmMem.Value;
            c.VllmTpSize = (int)numVllmTp.Value;
            c.Port = (int)numPort.Value;
            c.ApiKeyEnabled = chkApiKey.Checked;
            var keys = new List<ApiKeyEntry>();
            foreach (ListViewItem it in lvKeys.Items)
            {
                var k = it.Tag as ApiKeyEntry;
                if (k == null) continue;
                k.Enabled = it.Checked;
                keys.Add(k);
            }
            c.ApiKeys = keys;
            return c;
        }

        private bool ReadDraftFromControls()
        {
            draft.AutoStartBoot = chkBoot.Checked;
            draft.AutoStartService = chkAutoStart.Checked;
            draft.CloseBehaviour = cmbClose.SelectedIndex == 1 ? "exit" : cmbClose.SelectedIndex == 2 ? "ask" : "tray";
            draft.MinimizeToTray = chkMinimize.Checked;
            draft.NotifyOnStatus = chkNotify.Checked;
            draft.PopupOnError = chkPopup.Checked;
            draft.Theme = cmbTheme.SelectedIndex == 1 ? "light" : cmbTheme.SelectedIndex == 2 ? "dark" : "system";
            draft.UiScale = cmbScale.SelectedIndex == 2 ? 1.5 : cmbScale.SelectedIndex == 1 ? 1.25 : 1.0;
            draft.Language = "zh-CN";

            // 只写当前选中的那个引擎的模型 / 引擎目录
            SavePanelToCache(selEngine);
            draft.Engine = selEngine;
            draft.LlamaDir = CurrentDirText();
            if (selEngine == "ollama") draft.ModelAlias = CurrentModelText();
            else draft.ModelFile = CurrentModelText();
            draft.MmprojFile = txtMmproj.Text.Trim();
            draft.VisionEnabled = chkVision.Checked;
            draft.PleEnabled = chkPle.Checked;
            draft.Temp = (double)numTemp.Value;
            draft.TopP = (double)numTopP.Value;
            draft.TopK = (int)numTopK.Value;
            draft.MinP = (double)numMinP.Value;
            draft.ExtraArgs = txtExtraArgs.Text.Trim();
            draft.VllmGpuMemUtil = (double)numVllmMem.Value;
            draft.VllmTpSize = (int)numVllmTp.Value;

            draft.AllowLan = chkLan.Checked;
            draft.ListenAddress = chkLan.Checked ? "127.0.0.1" : txtListen.Text.Trim();
            draft.Port = (int)numPort.Value;
            draft.ModelAlias = txtAlias.Text.Trim();
            draft.ApiKeyEnabled = chkApiKey.Checked;
            SyncKeysFromList();
            draft.RequestTimeoutSec = (int)numTimeout.Value;
            draft.CorsEnabled = chkCors.Checked;

            // 预设名先定, 再把高级页的值写进这一档
            draft.Profile = radioPerf.Checked ? "performance" : radioEco.Checked ? "efficiency" : "standard";
            ReadAdvancedFromControls();

            // ---- 校验 (按引擎类型区分) ----
            var eng = CurrentEngine();
            if (eng.NeedsModelFile && !File.Exists(draft.ModelFile))
            {
                MessageBox.Show("主模型文件不存在:\n" + draft.ModelFile + "\n\n请先点 [浏览] 或 [自动查找] 选对模型。", "模型不存在");
                return false;
            }
            if (eng.Id == "vllm" && string.IsNullOrWhiteSpace(draft.ModelFile))
            {
                MessageBox.Show("vLLM 需要模型目录或 HuggingFace 模型名。", "检查");
                return false;
            }
            if (eng.Id == "ollama" && string.IsNullOrWhiteSpace(draft.ModelAlias))
            {
                MessageBox.Show("ollama 需要模型标签, 例如 qwen3:30b。", "检查");
                return false;
            }
            // 模型名称不再挡保存。空就按模型路径推一个出来并记一行日志, 继续保存。
            if (string.IsNullOrWhiteSpace(draft.ModelAlias))
            {
                draft.ModelAlias = AppConfig.DeriveAlias(draft.ModelFile);
                txtAlias.Text = draft.ModelAlias;
                owner.WriteLog("模型名称为空, 已自动填为 " + draft.ModelAlias + "。", "WARN");
            }
            if (!draft.AllowLan)
            {
                System.Net.IPAddress ip;
                if (!System.Net.IPAddress.TryParse(draft.ListenAddress, out ip))
                {
                    MessageBox.Show("监听地址不是合法的 IP:\n" + draft.ListenAddress + "\n\n只给自己用就填 127.0.0.1。", "检查");
                    return false;
                }
            }
            if (draft.ApiKeyEnabled && draft.EnabledKeyValues().Count == 0)
            {
                MessageBox.Show("启用了 API 密钥验证, 但没有一个可用的密钥。\n\n请点 [生成] 再 [添加], 或取消勾选。", "检查");
                return false;
            }
            if (draft.VisionEnabled && eng.SupportsVision && !File.Exists(draft.MmprojFile))
            {
                MessageBox.Show("启用了视觉模型, 但 mmproj 文件不存在:\n" + draft.MmprojFile, "检查");
                return false;
            }
            if (string.IsNullOrWhiteSpace(draft.LogDir))
            {
                MessageBox.Show("日志保存位置不能为空。", "检查");
                return false;
            }
            return true;
        }

        /// <summary>
        /// 密钥框里有没加进列表的内容就自动补上 (点 [保存并应用] 时兜底)。
        /// 已经在列表里的 (比如选中后回填的) 不会重复加。
        /// </summary>
        private void TryAdoptPendingKey()
        {
            if (chkApiKey == null || !chkApiKey.Checked) return;
            var key = txtKeyValue.Text.Trim();
            if (!IsValidKey(key)) return;
            foreach (ListViewItem it in lvKeys.Items)
            {
                var exist = it.Tag as ApiKeyEntry;
                if (exist != null && exist.Key == key) return;
            }
            if (!AddKeyFromInputs()) return;
            AutoSaveKeys();
        }

        private static int ParseNgl(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return 999;
            if (text.Contains("999")) return 999;
            int n;
            return int.TryParse(text.Trim(), out n) ? n : 999;
        }
    }
}
