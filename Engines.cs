using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace Qwen4Deploy
{
    /// <summary>
    /// 拼命令行时交给引擎的上下文: 密钥、已经按"内存不足自动降配"处理过的参数、要写进日志的提示。
    /// </summary>
    public class EngineContext
    {
        public List<string> Keys = new List<string>();   // 当前可用的密钥值
        public string KeyFilePath = "";                  // api-keys.txt 的路径
        public bool KeyFileSupported = false;            // 引擎是否支持 --api-key-file
        public int Context = 4096;
        public int Ngl = 999;
        public int NCpuMoe = 20;
        public List<string> Notes = new List<string>();  // 引擎要告诉用户的话, 由主窗口写进日志
    }

    /// <summary>
    /// 推理引擎抽象: 不同引擎的差别只在"可执行文件 / 启动参数 / 健康检查 / 指标 / 密钥传递 / 模型形态"这几处,
    /// 进程启停、硬件探测、日志、托盘这些跟引擎无关, 留在主窗口里复用。
    /// </summary>
    public interface IInferenceEngine
    {
        string Id { get; }
        string DisplayName { get; }
        /// <summary>可执行文件名 (填在"引擎目录"下面; 目录留空则按 PATH 找)。</summary>
        string ExeName { get; }
        /// <summary>界面上"主模型"那一行该叫什么。</summary>
        string ModelLabel { get; }
        string ModelHint { get; }
        /// <summary>是否需要磁盘上一个具体的模型文件 (ollama / vLLM 用名字或目录, 不需要)。</summary>
        bool NeedsModelFile { get; }
        bool SupportsVision { get; }
        bool SupportsAutoDownload { get; }
        bool SupportsApiKey { get; }
        string HealthPath { get; }
        /// <summary>指标端点; 空串表示这个引擎没有可用的 tok/s 指标, 界面显示 "—"。</summary>
        string MetricsPath { get; }
        /// <summary>累计生成 token 数的 Prometheus 指标名。</summary>
        string TokenMetric { get; }
        string VersionArgs { get; }
        string BuildArgs(AppConfig cfg, EngineContext ctx);
        void ApplyEnvironment(ProcessStartInfo psi, AppConfig cfg, IList<KeyValuePair<string, string>> restore);
    }

    /// <summary>
    /// 给子进程设环境变量。
    ///
    /// 坑: .NET 的 ProcessStartInfo.EnvironmentVariables 在本机环境里同时存在 HTTPS_PROXY 和 https_proxy
    /// (只差大小写) 时, 取这个属性会直接抛 ArgumentException; 更糟的是它内部会把"建了一半的字典"留在
    /// StartInfo 里, 之后 Process.Start 会把这个残缺的环境块当成子进程的**完整**环境传下去 ——
    /// 子进程因此既拿不到我们设的变量, 又缺 SystemRoot 之类的东西 (实测 ollama 直接报
    /// "socket: The requested service provider could not be loaded or initialized")。
    ///
    /// 所以: 环境里有大小写重复的键时, **完全不碰 psi.EnvironmentVariables**,
    /// 改成临时改本进程的环境变量 (子进程默认继承父进程), 启动完立刻还原。
    /// </summary>
    public static class ProcEnv
    {
        private static bool? dupCache;

        public static bool HasCaseDuplicateKeys()
        {
            if (dupCache.HasValue) return dupCache.Value;
            bool dup = false;
            try
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
                {
                    if (e.Key == null) continue;
                    if (!seen.Add(e.Key.ToString())) { dup = true; break; }
                }
            }
            catch { }
            dupCache = dup;
            return dup;
        }

        public static void Set(ProcessStartInfo psi, string key, string value,
            IList<KeyValuePair<string, string>> restore)
        {
            if (!HasCaseDuplicateKeys())
            {
                try { psi.EnvironmentVariables[key] = value; return; }
                catch (Exception) { }
            }
            if (restore == null) return;
            restore.Add(new KeyValuePair<string, string>(key, Environment.GetEnvironmentVariable(key)));
            try { Environment.SetEnvironmentVariable(key, value); } catch { }
        }

        public static void Restore(IList<KeyValuePair<string, string>> restore)
        {
            if (restore == null) return;
            for (int i = restore.Count - 1; i >= 0; i--)
            {
                try { Environment.SetEnvironmentVariable(restore[i].Key, restore[i].Value); } catch { }
            }
            restore.Clear();
        }
    }

    public static class Engines
    {
        public static readonly string[] Ids = { "llamacpp", "ollama", "vllm" };

        public static IInferenceEngine Create(string id)
        {
            if (id == "ollama") return new OllamaEngine();
            if (id == "vllm") return new VllmEngine();
            return new LlamaCppEngine();
        }

        public static int IndexOf(string id)
        {
            for (int i = 0; i < Ids.Length; i++) if (Ids[i] == id) return i;
            return 0;
        }

        public static string DisplayName(string id) { return Create(id).DisplayName; }

        internal static string Q(string s)
        {
            // 参数一律用双引号包起来; 值里的引号直接去掉, 免得把命令行拆坏
            return "\"" + (s ?? "").Replace("\"", "") + "\"";
        }

        internal static string Fmt(double v)
        {
            return v.ToString("0.###", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>llama.cpp 的 llama-server: 原来那套参数, 加上可开关的模型能力与可配的采样参数。</summary>
    public class LlamaCppEngine : IInferenceEngine
    {
        public string Id { get { return "llamacpp"; } }
        public string DisplayName { get { return "llama.cpp (llama-server)"; } }
        public string ExeName { get { return "llama-server.exe"; } }
        public string ModelLabel { get { return "主模型"; } }
        public string ModelHint { get { return "选 .gguf 文件; 任何 llama.cpp 能加载的 GGUF 模型都可以, 不限 Qwen4。"; } }
        public bool NeedsModelFile { get { return true; } }
        public bool SupportsVision { get { return true; } }
        public bool SupportsAutoDownload { get { return true; } }
        public bool SupportsApiKey { get { return true; } }
        public string HealthPath { get { return "/health"; } }
        public string MetricsPath { get { return "/metrics"; } }
        public string TokenMetric { get { return "llamacpp:tokens_predicted_total"; } }
        public string VersionArgs { get { return "--version"; } }

        public string BuildArgs(AppConfig cfg, EngineContext ctx)
        {
            var a = new List<string>();
            a.Add("-m " + Engines.Q(cfg.ModelFile));
            if (cfg.VisionEnabled && !string.IsNullOrEmpty(cfg.MmprojFile) && File.Exists(cfg.MmprojFile))
                a.Add("--mmproj " + Engines.Q(cfg.MmprojFile));
            if (!string.IsNullOrEmpty(cfg.ModelAlias))
                a.Add("--alias " + Engines.Q(cfg.ModelAlias));
            a.Add("--host " + cfg.EffectiveHost + " --port " + cfg.Port);
            a.Add("--metrics");
            a.Add("-fa on -ctk q8_0 -ctv q8_0");
            // PLE 表 (per_layer_token_embd) 是 Qwen4 这类模型特有的张量, 换别的模型请在界面上关掉
            a.Add(cfg.PleEnabled
                ? "--load-mode mmap --lazy-mode on -ot per_layer_token_embd=CPU"
                : "--load-mode mmap --lazy-mode on");
            a.Add("--jinja -t " + cfg.Threads + " -ub " + cfg.UBatch + " -b " + cfg.BatchSize + " -np " + cfg.MaxConcurrent);
            a.Add("--temp " + Engines.Fmt(cfg.Temp) + " --top-p " + Engines.Fmt(cfg.TopP)
                + " --top-k " + cfg.TopK + " --min-p " + Engines.Fmt(cfg.MinP));
            a.Add("-c " + ctx.Context + " -ngl " + ctx.Ngl);
            if (cfg.MoeEnabled) a.Add("--n-cpu-moe " + ctx.NCpuMoe);
            if (cfg.MtpEnabled) a.Add("--spec-type draft-mtp --spec-draft-n-max " + cfg.MtpNMax);

            if (cfg.ApiKeyEnabled && ctx.Keys.Count > 0)
            {
                if (ctx.KeyFileSupported)
                {
                    a.Add("--api-key-file " + Engines.Q(ctx.KeyFilePath));
                    ctx.Notes.Add("API 密钥: " + ctx.Keys.Count + " 个, 走 --api-key-file (密钥不写进命令行)。");
                }
                else
                {
                    a.Add("--api-key " + Engines.Q(string.Join(",", ctx.Keys)));
                    ctx.Notes.Add("API 密钥: " + ctx.Keys.Count + " 个, 引擎不支持 --api-key-file, 退回 --api-key 逗号分隔。");
                }
            }
            a.Add("--cors-origins " + (cfg.CorsEnabled ? "*" : "localhost"));
            if (!string.IsNullOrWhiteSpace(cfg.ExtraArgs)) a.Add(cfg.ExtraArgs.Trim());
            return string.Join(" ", a);
        }

        public void ApplyEnvironment(ProcessStartInfo psi, AppConfig cfg, IList<KeyValuePair<string, string>> restore) { }
    }

    /// <summary>
    /// ollama: 只负责 `ollama serve`, 模型靠标签 (如 qwen3:30b) 而不是文件, 没有内置 API Key, 也没有 /metrics。
    /// </summary>
    public class OllamaEngine : IInferenceEngine
    {
        public string Id { get { return "ollama"; } }
        public string DisplayName { get { return "ollama"; } }
        public string ExeName { get { return "ollama.exe"; } }
        public string ModelLabel { get { return "模型标签"; } }
        public string ModelHint { get { return "填 ollama 里的模型标签 (如 qwen3:30b), 在下面「ollama 一键部署」里选已装模型或直接下载; 不需要填文件路径。"; } }
        public bool NeedsModelFile { get { return false; } }
        public bool SupportsVision { get { return false; } }
        /// <summary>支持: 按显卡只下用得上的那部分 (见 OllamaSetup.cs), 不用下整个 1.74GB。</summary>
        public bool SupportsAutoDownload { get { return true; } }
        public bool SupportsApiKey { get { return false; } }
        public string HealthPath { get { return "/"; } }
        public string MetricsPath { get { return ""; } }
        public string TokenMetric { get { return ""; } }
        public string VersionArgs { get { return "--version"; } }

        public string BuildArgs(AppConfig cfg, EngineContext ctx)
        {
            ctx.Notes.Add("ollama: 监听地址通过环境变量 OLLAMA_HOST=" + cfg.EffectiveHost + ":" + cfg.Port + " 传入。");
            ctx.Notes.Add("ollama: 模型用标签 \"" + cfg.ModelAlias + "\", 请确认已经 ollama pull 过, 否则请求会报 model not found。");
            if (cfg.ApiKeyEnabled && ctx.Keys.Count > 0)
                ctx.Notes.Add("ollama 没有内置 API Key, 已配置的密钥不会生效; 需要鉴权请自己在前面加反向代理。");
            if (cfg.MoeEnabled || cfg.MtpEnabled || cfg.PleEnabled)
                ctx.Notes.Add("ollama 自己管理显存与推测解码, 高级设置里的 MoE / MTP / PLE 开关对它无效。");
            var a = new List<string> { "serve" };
            if (!string.IsNullOrWhiteSpace(cfg.ExtraArgs)) a.Add(cfg.ExtraArgs.Trim());
            return string.Join(" ", a);
        }

        public void ApplyEnvironment(ProcessStartInfo psi, AppConfig cfg, IList<KeyValuePair<string, string>> restore)
        {
            ProcEnv.Set(psi, "OLLAMA_HOST", cfg.EffectiveHost + ":" + cfg.Port, restore);
        }
    }

    /// <summary>
    /// vLLM: `vllm serve <模型目录或 HF 名>`, OpenAI 兼容接口, 有 /health 和 /metrics (指标名不同)。
    /// </summary>
    public class VllmEngine : IInferenceEngine
    {
        public string Id { get { return "vllm"; } }
        public string DisplayName { get { return "vLLM"; } }
        public string ExeName { get { return "vllm.exe"; } }
        public string ModelLabel { get { return "模型目录 / HF 名"; } }
        public string ModelHint { get { return "填 HuggingFace 格式的模型目录, 或 HF 模型名 (如 Qwen/Qwen3-30B-A3B); 不要填 .gguf。"; } }
        public bool NeedsModelFile { get { return false; } }
        public bool SupportsVision { get { return false; } }
        public bool SupportsAutoDownload { get { return false; } }
        public bool SupportsApiKey { get { return true; } }
        public string HealthPath { get { return "/health"; } }
        public string MetricsPath { get { return "/metrics"; } }
        public string TokenMetric { get { return "vllm:generation_tokens_total"; } }
        public string VersionArgs { get { return "--version"; } }

        public string BuildArgs(AppConfig cfg, EngineContext ctx)
        {
            var a = new List<string>();
            a.Add("serve " + Engines.Q(cfg.ModelFile));
            a.Add("--host " + cfg.EffectiveHost + " --port " + cfg.Port);
            if (!string.IsNullOrWhiteSpace(cfg.ModelAlias))
                a.Add("--served-model-name " + Engines.Q(cfg.ModelAlias));
            a.Add("--max-model-len " + ctx.Context);
            a.Add("--gpu-memory-utilization " + Engines.Fmt(cfg.VllmGpuMemUtil));
            a.Add("--tensor-parallel-size " + cfg.VllmTpSize);
            a.Add("--max-num-seqs " + cfg.MaxConcurrent);
            if (cfg.ApiKeyEnabled && ctx.Keys.Count > 0)
            {
                a.Add("--api-key " + Engines.Q(ctx.Keys[0]));
                if (ctx.Keys.Count > 1)
                    ctx.Notes.Add("vLLM 的 --api-key 只接受一个密钥: 已传第 1 个, 其余 " + (ctx.Keys.Count - 1) + " 个不会生效。");
            }
            if (cfg.MoeEnabled || cfg.MtpEnabled || cfg.PleEnabled)
                ctx.Notes.Add("vLLM 没有 MoE / MTP / PLE 这几个参数, 高级设置里的对应开关对它无效。");
            if (!string.IsNullOrWhiteSpace(cfg.ExtraArgs)) a.Add(cfg.ExtraArgs.Trim());
            return string.Join(" ", a);
        }

        public void ApplyEnvironment(ProcessStartInfo psi, AppConfig cfg, IList<KeyValuePair<string, string>> restore) { }
    }
}
