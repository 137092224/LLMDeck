using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace Qwen4Deploy
{
    /// <summary>
    /// 全部配置, 存到 %APPDATA%\LLMDeck\config.json (v3.4 起产品改名, 旧目录会自动迁移)。
    ///
    /// v3 改动:
    ///   - 运行预设从"调优/保守"两档改成"性能/标准/效率"三档, 每档各自存一份参数
    ///     (Perf / Std / Eco), 用户在某一档改的参数只属于那一档。
    ///   - API 密钥从一个字符串改成列表, 每个密钥带名称和启用开关。
    ///   - cfg.Context / cfg.Ngl 等便捷访问器指向"当前预设"的参数, 其余代码不用改。
    ///
    /// 兼容旧版 config: 旧文件是扁平字段 (Context / Ngl / MoeEnabled / ...),
    /// 读到后写进"当前预设"那一档, 另外两档用出厂默认值。
    /// </summary>
    public class AppConfig
    {
        public static readonly string ConfigDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LLMDeck");
        /// <summary>v3.3 及以前用的旧目录 (产品名 Qwen4Deploy), 只用于改名后的迁移。</summary>
        public static readonly string LegacyConfigDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Qwen4Deploy");
        public static readonly string ConfigFile = Path.Combine(ConfigDir, "config.json");
        public static readonly string ServerLog = Path.Combine(ConfigDir, "llama-server.log");
        public static readonly string ServerErrLog = ServerLog + ".err";
        /// <summary>密钥文件: 启动时写出来, 用 --api-key-file 传给 llama-server, 密钥不进命令行。</summary>
        public static readonly string ApiKeyFile = Path.Combine(ConfigDir, "api-keys.txt");

        /// <summary>
        /// 产品改名 (Qwen4Deploy → LLMDeck) 后, 把旧目录里的配置和日志搬到新目录。
        /// 只在新目录还不存在时执行; 旧目录原样保留, 万一迁移有问题还能回退。
        /// </summary>
        public static void MigrateLegacyDir()
        {
            try
            {
                if (Directory.Exists(ConfigDir)) return;
                if (!Directory.Exists(LegacyConfigDir)) return;
                Directory.CreateDirectory(ConfigDir);
                foreach (var f in Directory.GetFiles(LegacyConfigDir))
                {
                    var dest = Path.Combine(ConfigDir, Path.GetFileName(f));
                    if (!File.Exists(dest)) File.Copy(f, dest);
                }
                var oldLogs = Path.Combine(LegacyConfigDir, "logs");
                var newLogs = Path.Combine(ConfigDir, "logs");
                if (Directory.Exists(oldLogs))
                {
                    Directory.CreateDirectory(newLogs);
                    foreach (var f in Directory.GetFiles(oldLogs))
                    {
                        var dest = Path.Combine(newLogs, Path.GetFileName(f));
                        if (!File.Exists(dest)) File.Copy(f, dest);
                    }
                }
            }
            catch { }
        }

        // ---------- 模型与引擎 ----------
        public string LlamaDir = @"C:\llama.cpp";
        public string ModelFile = @"C:\models\Qwen4-35B-A3B-Uncensored-AD-Q4_K_M.gguf";
        public string MmprojFile = @"C:\models\mmproj-Qwen4-35B-A3B-F16.gguf";
        public bool VisionEnabled = false;      // 启用视觉模型; OFF 时不传 --mmproj
        /// <summary>推理引擎: llamacpp | ollama | vllm。见 Engines.cs。</summary>
        public string Engine = "llamacpp";

        // ---------- 模型能力与采样 (不属于任何预设, 对三档都生效) ----------
        /// <summary>llama.cpp: 把 PLE 表 (per_layer_token_embd) 留在内存。Qwen4 专用, 换别的模型请关掉。</summary>
        public bool PleEnabled = true;
        public double Temp = 1.0;
        public double TopP = 0.95;
        public int TopK = 20;
        public double MinP = 0.0;
        /// <summary>原样拼到命令行末尾的自定义参数, 给"这个引擎/这个模型还需要别的 flag"留出口。</summary>
        public string ExtraArgs = "";
        public double VllmGpuMemUtil = 0.9;     // vLLM --gpu-memory-utilization
        public int VllmTpSize = 1;              // vLLM --tensor-parallel-size

        // ---------- 运行预设 (三档, 各存一份参数) ----------
        // v3.5: 默认档改为"高"(performance), 取代旧的"标准"。
        public string Profile = "performance";  // performance=高 | standard=中 | efficiency=低
        public ProfileParams Perf = ProfileParams.Performance();
        public ProfileParams Std = ProfileParams.Standard();
        public ProfileParams Eco = ProfileParams.Efficiency();

        /// <summary>
        /// 运行时检测到的显存 GB, 只用来生成"恢复默认"的推荐参数。
        /// 由 MainForm 在硬件自检后填入; <=0 表示未知, 按小显存保守配置。
        /// 不写进 ToDictionary, 所以不会序列化到配置文件。
        /// </summary>
        public double RuntimeVramGb = 0;

        /// <summary>当前选中的那一档参数。</summary>
        public ProfileParams Active
        {
            get
            {
                if (Profile == "performance") return Perf;
                if (Profile == "efficiency") return Eco;
                return Std;
            }
        }

        // 便捷访问器: 指向当前预设, 旧代码 cfg.Context / cfg.Ngl 等继续可用
        public int Context { get { return Active.Context; } set { Active.Context = value; } }
        public int Ngl { get { return Active.Ngl; } set { Active.Ngl = value; } }
        public bool MoeEnabled { get { return Active.MoeEnabled; } set { Active.MoeEnabled = value; } }
        public int NCpuMoe { get { return Active.NCpuMoe; } set { Active.NCpuMoe = value; } }
        public bool MtpEnabled { get { return Active.MtpEnabled; } set { Active.MtpEnabled = value; } }
        public int MtpNMax { get { return Active.MtpNMax; } set { Active.MtpNMax = value; } }
        public int Threads { get { return Active.Threads; } set { Active.Threads = value; } }
        public int BatchSize { get { return Active.BatchSize; } set { Active.BatchSize = value; } }
        public int UBatch { get { return Active.UBatch; } set { Active.UBatch = value; } }
        public int MaxConcurrent { get { return Active.MaxConcurrent; } set { Active.MaxConcurrent = value; } }
        public bool AutoLowerConfig { get { return Active.AutoLowerConfig; } set { Active.AutoLowerConfig = value; } }

        // ---------- 服务与 API ----------
        public string ListenAddress = "127.0.0.1";
        public bool AllowLan = false;           // ON 时监听 0.0.0.0
        public int Port = 8080;
        public string ModelAlias = "qwen4-35b-a3b";
        public bool ApiKeyEnabled = false;
        public List<ApiKeyEntry> ApiKeys = new List<ApiKeyEntry>();
        public int RequestTimeoutSec = 120;     // 本程序自己发请求 (连接测试/诊断) 的超时
        public bool CorsEnabled = true;         // ON: --cors-origins * ; OFF: --cors-origins localhost

        // ---------- 常规 ----------
        public bool AutoStartService = true;    // 程序启动后自动启动模型服务
        public bool AutoStartBoot = false;      // 开机时自动启动程序
        public string CloseBehaviour = "tray";  // tray | exit | ask
        public bool MinimizeToTray = false;     // 启动后最小化到托盘
        public bool NotifyOnStatus = true;      // 服务状态变化时显示通知
        public bool PopupOnError = true;        // 发生错误时弹出提醒
        public string Theme = "system";         // system | light | dark
        public double UiScale = 1.0;            // 1.0 | 1.25 | 1.5
        public string Language = "zh-CN";       // 目前只有简体中文

        // ---------- 日志与诊断 ----------
        public string LogLevel = "info";        // info | warn | error
        public string LogDir = Path.Combine(ConfigDir, "logs");
        public bool KeepLog = true;             // 保存运行日志

        public string EffectiveHost { get { return AllowLan ? "0.0.0.0" : ListenAddress; } }
        public string LogFile { get { return Path.Combine(LogDir, "deploy.log"); } }

        // ---------- 预设工具 ----------
        public static string NormalizeProfile(string p)
        {
            if (p == "performance" || p == "standard" || p == "efficiency") return p;
            if (p == "tuned") return "standard";          // 旧版"调优" → 标准
            if (p == "conservative") return "efficiency"; // 旧版"保守" → 低 (内部仍叫 efficiency)
            return "standard";
        }

        public static string ProfileName(string p)
        {
            // v3.5: 显示名 性能/标准/效率 → 高/中/低; 内部 id 不变, 保证老配置兼容。
            if (p == "performance") return "高";
            if (p == "efficiency") return "低";
            return "中";
        }

        /// <summary>
        /// 只把"当前选中的那一档"恢复成出厂默认, 其他两档不动。
        /// 默认参数按本机显存自适应: 大显存 (如 5090) 会给更激进的推荐值。
        /// </summary>
        public void ResetActiveProfile()
        {
            Active.CopyFrom(ProfileParams.ForProfile(Profile, RuntimeVramGb));
        }

        /// <summary>把三档全部恢复成按本机显存自适应的出厂默认 (用于首次全新配置)。</summary>
        public void ResetAllProfilesToDefaults()
        {
            Perf.CopyFrom(ProfileParams.Performance(RuntimeVramGb));
            Std.CopyFrom(ProfileParams.Standard(RuntimeVramGb));
            Eco.CopyFrom(ProfileParams.Efficiency(RuntimeVramGb));
        }

        /// <summary>
        /// 模型名为空时, 从模型路径推一个出来 (不再写死 qwen4-35b-a3b)。
        /// 目录取目录名, 文件取去掉扩展名的文件名; 非法字符换成 '-'。
        /// </summary>
        public static string DeriveAlias(string modelPath)
        {
            if (string.IsNullOrWhiteSpace(modelPath)) return "local-model";
            string name;
            try
            {
                name = Directory.Exists(modelPath)
                    ? new DirectoryInfo(modelPath.TrimEnd('\\', '/')).Name
                    : Path.GetFileNameWithoutExtension(modelPath);
            }
            catch { name = modelPath; }
            var sb = new StringBuilder();
            foreach (var ch in name)
                sb.Append(char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' || ch == '.' ? ch : '-');
            var s = sb.ToString().Trim('-', '.');
            while (s.Contains("--")) s = s.Replace("--", "-");
            if (s.Length > 48) s = s.Substring(0, 48).Trim('-', '.');
            return string.IsNullOrEmpty(s) ? "local-model" : s;
        }

        // ---------- 密钥工具 ----------
        /// <summary>当前真正会传给服务端的密钥值。</summary>
        public List<string> EnabledKeyValues()
        {
            var list = new List<string>();
            if (ApiKeys == null) return list;
            foreach (var k in ApiKeys)
                if (k != null && k.IsUsable) list.Add(k.Key.Trim());
            return list;
        }

        /// <summary>本程序自己请求 /health /metrics 时用的密钥 (取第一个可用的)。</summary>
        public string FirstEnabledKey()
        {
            var list = EnabledKeyValues();
            return list.Count > 0 ? list[0] : null;
        }

        // ---------- 复制 / 序列化 ----------
        /// <summary>深拷贝: 预设参数和密钥列表都要新建, 否则设置窗口改草稿会连带改掉正式配置。</summary>
        public AppConfig Clone()
        {
            var c = (AppConfig)MemberwiseClone();
            c.Perf = Perf.Clone();
            c.Std = Std.Clone();
            c.Eco = Eco.Clone();
            c.ApiKeys = new List<ApiKeyEntry>();
            if (ApiKeys != null)
                foreach (var k in ApiKeys) c.ApiKeys.Add(k == null ? new ApiKeyEntry() : k.Clone());
            return c;
        }

        public Dictionary<string, object> ToDictionary()
        {
            return new Dictionary<string, object>
            {
                ["LlamaDir"] = LlamaDir, ["ModelFile"] = ModelFile, ["MmprojFile"] = MmprojFile,
                ["VisionEnabled"] = VisionEnabled, ["Engine"] = Engine,
                ["PleEnabled"] = PleEnabled, ["Temp"] = Temp, ["TopP"] = TopP,
                ["TopK"] = TopK, ["MinP"] = MinP, ["ExtraArgs"] = ExtraArgs,
                ["VllmGpuMemUtil"] = VllmGpuMemUtil, ["VllmTpSize"] = VllmTpSize,
                ["Profile"] = Profile, ["Perf"] = Perf, ["Std"] = Std, ["Eco"] = Eco,
                ["ListenAddress"] = ListenAddress, ["AllowLan"] = AllowLan,
                ["Host"] = EffectiveHost, ["Port"] = Port, ["ModelAlias"] = ModelAlias,
                ["ApiKeyEnabled"] = ApiKeyEnabled, ["ApiKeys"] = ApiKeys,
                ["RequestTimeoutSec"] = RequestTimeoutSec, ["CorsEnabled"] = CorsEnabled,
                ["AutoStartService"] = AutoStartService, ["AutoStartBoot"] = AutoStartBoot,
                ["CloseBehaviour"] = CloseBehaviour, ["MinimizeToTray"] = MinimizeToTray,
                ["NotifyOnStatus"] = NotifyOnStatus, ["PopupOnError"] = PopupOnError,
                ["Theme"] = Theme, ["UiScale"] = UiScale, ["Language"] = Language,
                ["LogLevel"] = LogLevel, ["LogDir"] = LogDir, ["KeepLog"] = KeepLog
            };
        }

        public void Save()
        {
            Directory.CreateDirectory(ConfigDir);
            // 先写临时文件再替换, 避免写到一半崩溃/断电把配置写坏
            var tmp = ConfigFile + ".tmp";
            File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(ToDictionary()), Encoding.UTF8);
            if (File.Exists(ConfigFile)) File.Delete(ConfigFile);
            File.Move(tmp, ConfigFile);
        }

        public static AppConfig Load()
        {
            var cfg = new AppConfig();
            if (!File.Exists(ConfigFile)) return cfg;
            try
            {
                var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(
                    File.ReadAllText(ConfigFile, Encoding.UTF8));
                if (d == null) return cfg;

                cfg.LlamaDir = Str(d, "LlamaDir", cfg.LlamaDir);
                cfg.ModelFile = Str(d, "ModelFile", cfg.ModelFile);
                cfg.MmprojFile = Str(d, "MmprojFile", cfg.MmprojFile);
                cfg.ListenAddress = Str(d, "ListenAddress", cfg.ListenAddress);
                cfg.ModelAlias = Str(d, "ModelAlias", cfg.ModelAlias);
                cfg.CloseBehaviour = Str(d, "CloseBehaviour", cfg.CloseBehaviour);
                cfg.Theme = Str(d, "Theme", cfg.Theme);
                cfg.Language = Str(d, "Language", cfg.Language);
                cfg.LogLevel = Str(d, "LogLevel", cfg.LogLevel);
                cfg.LogDir = Str(d, "LogDir", cfg.LogDir);
                cfg.Port = Num(d, "Port", cfg.Port);
                cfg.RequestTimeoutSec = Num(d, "RequestTimeoutSec", cfg.RequestTimeoutSec);
                cfg.UiScale = Dbl(d, "UiScale", cfg.UiScale);
                cfg.AllowLan = Bool(d, "AllowLan", cfg.AllowLan);
                cfg.CorsEnabled = Bool(d, "CorsEnabled", cfg.CorsEnabled);
                cfg.AutoStartService = Bool(d, "AutoStartService", cfg.AutoStartService);
                cfg.AutoStartBoot = Bool(d, "AutoStartBoot", cfg.AutoStartBoot);
                cfg.MinimizeToTray = Bool(d, "MinimizeToTray", cfg.MinimizeToTray);
                cfg.NotifyOnStatus = Bool(d, "NotifyOnStatus", cfg.NotifyOnStatus);
                cfg.PopupOnError = Bool(d, "PopupOnError", cfg.PopupOnError);
                cfg.KeepLog = Bool(d, "KeepLog", cfg.KeepLog);

                // ---- 引擎与模型能力 (v3.1 新增, 旧配置全部走默认值) ----
                var eng = Str(d, "Engine", cfg.Engine);
                cfg.Engine = eng == "ollama" || eng == "vllm" ? eng : "llamacpp";
                cfg.PleEnabled = Bool(d, "PleEnabled", cfg.PleEnabled);
                cfg.Temp = Dbl(d, "Temp", cfg.Temp);
                cfg.TopP = Dbl(d, "TopP", cfg.TopP);
                cfg.TopK = Num(d, "TopK", cfg.TopK);
                cfg.MinP = Dbl(d, "MinP", cfg.MinP);
                cfg.ExtraArgs = Str(d, "ExtraArgs", cfg.ExtraArgs);
                cfg.VllmGpuMemUtil = Dbl(d, "VllmGpuMemUtil", cfg.VllmGpuMemUtil);
                cfg.VllmTpSize = Num(d, "VllmTpSize", cfg.VllmTpSize);

                // ---- 运行预设 ----
                cfg.Profile = NormalizeProfile(Str(d, "Profile", cfg.Profile));
                if (d.ContainsKey("Perf") || d.ContainsKey("Std") || d.ContainsKey("Eco"))
                {
                    ReadProfile(d, "Perf", cfg.Perf);
                    ReadProfile(d, "Std", cfg.Std);
                    ReadProfile(d, "Eco", cfg.Eco);
                }
                else
                {
                    // 旧配置: 扁平字段写进"当前预设"那一档, 另外两档保持出厂默认
                    var legacy = new ProfileParams();
                    legacy.Context = Num(d, "Context", legacy.Context);
                    legacy.Ngl = Num(d, "Ngl", legacy.Ngl);
                    legacy.MoeEnabled = Bool(d, "MoeEnabled", legacy.MoeEnabled);
                    legacy.NCpuMoe = Num(d, "NCpuMoe", legacy.NCpuMoe);
                    legacy.MtpEnabled = Bool(d, "MtpEnabled", legacy.MtpEnabled);
                    legacy.MtpNMax = Num(d, "MtpNMax", legacy.MtpNMax);
                    legacy.Threads = Num(d, "Threads", legacy.Threads);
                    legacy.BatchSize = Num(d, "BatchSize", legacy.BatchSize);
                    legacy.UBatch = Num(d, "UBatch", legacy.UBatch);
                    legacy.MaxConcurrent = Num(d, "MaxConcurrent", legacy.MaxConcurrent);
                    legacy.AutoLowerConfig = Bool(d, "AutoLowerConfig", legacy.AutoLowerConfig);
                    legacy.Clamp();
                    cfg.Active.CopyFrom(legacy);
                }
                cfg.Perf.Clamp();
                cfg.Std.Clamp();
                cfg.Eco.Clamp();

                // ---- API 密钥 ----
                object akv;
                if (d.TryGetValue("ApiKeys", out akv) && akv is ArrayList)
                {
                    cfg.ApiKeys = new List<ApiKeyEntry>();
                    foreach (var item in (ArrayList)akv)
                    {
                        var kd = item as Dictionary<string, object>;
                        if (kd == null) continue;
                        var e = new ApiKeyEntry(Str(kd, "Name", ""), Str(kd, "Key", ""), Bool(kd, "Enabled", true));
                        if (string.IsNullOrWhiteSpace(e.Key)) continue;
                        cfg.ApiKeys.Add(e);
                    }
                }
                else
                {
                    // 旧版只有一个 ApiKey 字符串
                    var old = Str(d, "ApiKey", "");
                    if (!string.IsNullOrWhiteSpace(old)) cfg.ApiKeys.Add(new ApiKeyEntry("默认密钥", old, true));
                }
                cfg.ApiKeyEnabled = Bool(d, "ApiKeyEnabled", cfg.ApiKeys.Count > 0);

                // 旧版兼容: 旧文件没有 VisionEnabled, 按 mmproj 文件是否存在推断一次
                if (d.ContainsKey("VisionEnabled")) cfg.VisionEnabled = Bool(d, "VisionEnabled", false);
                else cfg.VisionEnabled = !string.IsNullOrEmpty(cfg.MmprojFile) && File.Exists(cfg.MmprojFile);

                // 旧版兼容: 旧文件用 Host, 没有 ListenAddress / AllowLan
                if (!d.ContainsKey("ListenAddress") && d.ContainsKey("Host"))
                {
                    var host = Str(d, "Host", "127.0.0.1");
                    if (host == "0.0.0.0") { cfg.AllowLan = true; cfg.ListenAddress = "127.0.0.1"; }
                    else cfg.ListenAddress = host;
                }

                // 合理性钳制: 损坏/过期配置绝不能产生非法值
                if (cfg.Port <= 0 || cfg.Port > 65535) cfg.Port = 8080;
                if (string.IsNullOrWhiteSpace(cfg.ModelAlias)) cfg.ModelAlias = DeriveAlias(cfg.ModelFile);
                if (cfg.RequestTimeoutSec < 5 || cfg.RequestTimeoutSec > 3600) cfg.RequestTimeoutSec = 120;
                if (cfg.Temp < 0 || cfg.Temp > 2) cfg.Temp = 1.0;
                if (cfg.TopP <= 0 || cfg.TopP > 1) cfg.TopP = 0.95;
                if (cfg.TopK < 0 || cfg.TopK > 1000) cfg.TopK = 20;
                if (cfg.MinP < 0 || cfg.MinP > 1) cfg.MinP = 0.0;
                if (cfg.VllmGpuMemUtil < 0.1 || cfg.VllmGpuMemUtil > 1.0) cfg.VllmGpuMemUtil = 0.9;
                if (cfg.VllmTpSize < 1 || cfg.VllmTpSize > 16) cfg.VllmTpSize = 1;
                if (cfg.ExtraArgs != null && cfg.ExtraArgs.Length > 2000) cfg.ExtraArgs = cfg.ExtraArgs.Substring(0, 2000);
            }
            catch { /* 读坏了就用默认值 */ }
            return cfg;
        }

        private static void ReadProfile(Dictionary<string, object> d, string key, ProfileParams p)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return;
            var pd = v as Dictionary<string, object>;
            if (pd == null) return;
            p.Context = Num(pd, "Context", p.Context);
            p.Ngl = Num(pd, "Ngl", p.Ngl);
            p.MoeEnabled = Bool(pd, "MoeEnabled", p.MoeEnabled);
            p.NCpuMoe = Num(pd, "NCpuMoe", p.NCpuMoe);
            p.MtpEnabled = Bool(pd, "MtpEnabled", p.MtpEnabled);
            p.MtpNMax = Num(pd, "MtpNMax", p.MtpNMax);
            p.Threads = Num(pd, "Threads", p.Threads);
            p.BatchSize = Num(pd, "BatchSize", p.BatchSize);
            p.UBatch = Num(pd, "UBatch", p.UBatch);
            p.MaxConcurrent = Num(pd, "MaxConcurrent", p.MaxConcurrent);
            p.AutoLowerConfig = Bool(pd, "AutoLowerConfig", p.AutoLowerConfig);
        }

        private static string Str(Dictionary<string, object> d, string k, string def)
        {
            object v;
            return d.TryGetValue(k, out v) && v != null ? v.ToString() : def;
        }

        private static int Num(Dictionary<string, object> d, string k, int def)
        {
            object v;
            if (!d.TryGetValue(k, out v) || v == null) return def;
            int n;
            return int.TryParse(v.ToString(), out n) ? n : def;
        }

        private static double Dbl(Dictionary<string, object> d, string k, double def)
        {
            object v;
            if (!d.TryGetValue(k, out v) || v == null) return def;
            double n;
            return double.TryParse(v.ToString(), out n) ? n : def;
        }

        private static bool Bool(Dictionary<string, object> d, string k, bool def)
        {
            object v;
            if (!d.TryGetValue(k, out v) || v == null) return def;
            bool b;
            return bool.TryParse(v.ToString(), out b) ? b : def;
        }
    }
}
