using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Management;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Qwen4Deploy
{
    /// <summary>ollama 下载方案: 官方 zip 里 CUDA v12 / v13 / Vulkan 是三个独立目录, 只下用得上的那一份。</summary>
    public enum OllamaVariant { Auto = 0, Cpu = 1, Vulkan = 2, Cuda12 = 3, Cuda13 = 4 }

    /// <summary>下载/拉取进度: 界面靠它显示百分比、当前速度和预计剩余时间。</summary>
    public class DownloadProgress
    {
        public string Stage = "";
        public string Detail = "";
        public long Done;
        public long Total;            // 0 = 还不知道总大小
        public double SpeedBps;
        public int EtaSeconds = -1;   // -1 = 算不出来

        public int Percent
        {
            get { return Total > 0 ? (int)Math.Min(100, Done * 100 / Total) : 0; }
        }

        public static string FormatSpeed(double bps)
        {
            if (bps <= 0) return "—";
            if (bps >= 1024.0 * 1024) return (bps / 1024 / 1024).ToString("0.0") + " MB/s";
            return (bps / 1024).ToString("0") + " KB/s";
        }

        public static string FormatEta(int sec)
        {
            if (sec < 0) return "未知";
            if (sec < 60) return sec + " 秒";
            if (sec < 3600) return (sec / 60) + " 分 " + (sec % 60) + " 秒";
            return (sec / 3600) + " 小时 " + ((sec % 3600) / 60) + " 分";
        }

        public static string FormatSize(long bytes)
        {
            if (bytes <= 0) return "0 B";
            if (bytes >= 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024 / 1024).ToString("0.00") + " GB";
            if (bytes >= 1024L * 1024) return (bytes / 1024.0 / 1024).ToString("0.0") + " MB";
            if (bytes >= 1024L) return (bytes / 1024.0).ToString("0") + " KB";
            return bytes + " B";
        }
    }

    /// <summary>已安装的 ollama 模型 (从 manifest 目录读出来的, 不需要服务在跑)。</summary>
    public class OllamaModelInfo
    {
        public string Tag = "";
        public double SizeGb = 0;

        public override string ToString()
        {
            return SizeGb > 0 ? Tag + "  (" + SizeGb.ToString("0.0") + " GB)" : Tag;
        }
    }

    /// <summary>滑动窗口测速: 用最近 6 秒的字节数算速度, 比"总量/总时间"更能反映当前网络状况。</summary>
    internal class SpeedMeter
    {
        private readonly Queue<double[]> win = new Queue<double[]>();   // [秒, 字节数]

        private static double NowS { get { return (DateTime.UtcNow - DateTime.MinValue).TotalSeconds; } }

        public void Add(long bytes)
        {
            if (bytes <= 0) return;
            win.Enqueue(new double[] { NowS, bytes });
            Trim();
        }

        private void Trim()
        {
            var now = NowS;
            while (win.Count > 0 && now - win.Peek()[0] > 6) win.Dequeue();
        }

        public double Speed
        {
            get
            {
                Trim();
                if (win.Count == 0) return 0;
                double sum = 0;
                foreach (var s in win) sum += s[1];
                var span = NowS - win.Peek()[0];
                if (span < 0.5) span = 0.5;
                return sum / span;
            }
        }
    }

    /// <summary>ollama 相关的静态工具: 找已装的引擎、列已装的模型、检测显卡并推荐下载方案。</summary>
    public static class OllamaSetup
    {
        /// <summary>本程序自己下载的 ollama 放在这里, 不覆盖系统里已经装好的那份。</summary>
        public static string DefaultInstallDir
        {
            get { return Path.Combine(AppConfig.ConfigDir, "ollama"); }
        }

        public static string ModelsRoot
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".ollama", "models", "manifests");
            }
        }

        public static string VariantTitle(OllamaVariant v)
        {
            switch (v)
            {
                case OllamaVariant.Cpu: return "仅 CPU (约 31 MB)";
                case OllamaVariant.Vulkan: return "Vulkan (约 43 MB)";
                case OllamaVariant.Cuda12: return "CUDA v12 (约 1.06 GB)";
                case OllamaVariant.Cuda13: return "CUDA v13 (约 0.70 GB)";
                default: return "自动 (按显卡推荐)";
            }
        }

        /// <summary>Auto 换成具体方案。</summary>
        public static OllamaVariant Resolve(OllamaVariant v)
        {
            if (v != OllamaVariant.Auto) return v;
            string reason;
            return Recommend(out reason);
        }

        /// <summary>按显卡推荐方案。CUDA 13 已经不支持 Maxwell/Pascal/Volta, 老卡必须用 v12; RTX 50 系用 v13 能省 350MB。</summary>
        public static OllamaVariant Recommend(out string reason)
        {
            var nv = DetectNvidiaGpuName();
            if (!string.IsNullOrEmpty(nv))
            {
                if (Regex.IsMatch(nv, @"RTX\s*50\d\d|Blackwell|B100|B200|GB200", RegexOptions.IgnoreCase))
                {
                    reason = "显卡: " + nv + " → 推荐 CUDA v13 (约 0.70 GB)";
                    return OllamaVariant.Cuda13;
                }
                reason = "显卡: " + nv + " → 推荐 CUDA v12 (约 1.06 GB)";
                return OllamaVariant.Cuda12;
            }
            var all = DetectAllGpuNames();
            foreach (var g in all)
            {
                if (IsSoftwareGpu(g)) continue;
                reason = "显卡: " + g + " (非 NVIDIA) → 推荐 Vulkan (约 43 MB)";
                return OllamaVariant.Vulkan;
            }
            reason = "没检测到独立显卡 → 推荐仅 CPU (约 31 MB)";
            return OllamaVariant.Cpu;
        }

        private static bool IsSoftwareGpu(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return true;
            return Regex.IsMatch(name, @"Microsoft Basic|Remote Display|Virtual|VMware|Citrix", RegexOptions.IgnoreCase);
        }

        public static string DetectNvidiaGpuName()
        {
            var so = RunCapture("nvidia-smi", "--query-gpu=name --format=csv,noheader", 8000);
            if (string.IsNullOrEmpty(so)) return null;
            foreach (var line in so.Split('\n'))
            {
                var t = line.Trim();
                if (t.Length > 0) return t;
            }
            return null;
        }

        public static List<string> DetectAllGpuNames()
        {
            var list = new List<string>();
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController"))
                    foreach (ManagementObject o in s.Get())
                    {
                        var n = o["Name"] as string;
                        if (!string.IsNullOrWhiteSpace(n)) list.Add(n.Trim());
                    }
            }
            catch { }
            return list;
        }

        /// <summary>跑一个外部命令拿 stdout; 超时就杀掉, 绝不卡死调用方。</summary>
        private static string RunCapture(string exe, string args, int timeoutMs)
        {
            try
            {
                var psi = new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true
                };
                using (var p = Process.Start(psi))
                {
                    var so = p.StandardOutput.ReadToEndAsync();
                    var se = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return null; }
                    try { Task.WaitAll(new Task[] { so, se }, 2000); } catch { }
                    return so.Result;
                }
            }
            catch { return null; }
        }

        // ---------- 找已经装好的 ollama ----------
        public static string FindInstalledEngine()
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var candidates = new List<string>
            {
                Path.Combine(local, "Programs", "Ollama"),
                Path.Combine(local, "Programs", "Ollama", "bin"),
                Path.Combine(pf, "Ollama"),
                DefaultInstallDir
            };
            foreach (var c in candidates)
            {
                try { if (File.Exists(Path.Combine(c, "ollama.exe"))) return c; } catch { }
            }
            var onPath = FindExeOnPath("ollama.exe");
            return onPath == null ? null : Path.GetDirectoryName(onPath);
        }

        public static string FindInstalledEngineExe()
        {
            var dir = FindInstalledEngine();
            return dir == null ? null : Path.Combine(dir, "ollama.exe");
        }

        public static string FindExeOnPath(string exeName)
        {
            try
            {
                var path = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (var p in path.Split(Path.PathSeparator))
                {
                    if (string.IsNullOrWhiteSpace(p)) continue;
                    try
                    {
                        var f = Path.Combine(p.Trim().Trim('"'), exeName);
                        if (File.Exists(f)) return f;
                    }
                    catch { }
                }
            }
            catch { }
            return null;
        }

        // ---------- 已安装的模型 (读 manifest 目录, 不碰 CLI) ----------
        /// <summary>
        /// 直接读 %USERPROFILE%\.ollama\models\manifests 目录树。
        /// 故意不用 `ollama list`: 连不上服务时它会自己偷偷拉起一个 server。
        /// </summary>
        public static List<OllamaModelInfo> ListInstalledModels()
        {
            var list = new List<OllamaModelInfo>();
            try
            {
                var root = ModelsRoot;
                if (!Directory.Exists(root)) return list;
                foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                {
                    var rel = file.Substring(root.Length).TrimStart('\\', '/');
                    var parts = rel.Replace('\\', '/').Split('/');
                    if (parts.Length < 3) continue;
                    var tag = parts[parts.Length - 1];
                    var model = parts[parts.Length - 2];
                    var ns = parts[parts.Length - 3];
                    var full = string.Equals(ns, "library", StringComparison.OrdinalIgnoreCase)
                        ? model + ":" + tag
                        : ns + "/" + model + ":" + tag;
                    if (list.Exists(m => string.Equals(m.Tag, full, StringComparison.OrdinalIgnoreCase))) continue;
                    list.Add(new OllamaModelInfo { Tag = full, SizeGb = ReadManifestSizeGb(file) });
                }
            }
            catch { }
            list.Sort((a, b) => string.Compare(a.Tag, b.Tag, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        public static bool IsModelInstalled(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return false;
            tag = tag.Trim();
            foreach (var m in ListInstalledModels())
                if (string.Equals(m.Tag, tag, StringComparison.OrdinalIgnoreCase)) return true;
            // 没写标签的按 latest 试一次 (ollama 的默认标签)
            if (tag.IndexOf(':') < 0)
                foreach (var m in ListInstalledModels())
                    if (string.Equals(m.Tag, tag + ":latest", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static double ReadManifestSizeGb(string manifestPath)
        {
            try
            {
                var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(
                    File.ReadAllText(manifestPath, Encoding.UTF8));
                if (d == null) return 0;
                object layers;
                if (!d.TryGetValue("layers", out layers) || !(layers is ArrayList)) return 0;
                long sum = 0;
                foreach (var item in (ArrayList)layers)
                {
                    var ld = item as Dictionary<string, object>;
                    if (ld == null) continue;
                    object s;
                    if (ld.TryGetValue("size", out s) && s != null)
                    {
                        long v;
                        if (long.TryParse(s.ToString(), out v)) sum += v;
                    }
                }
                return Math.Round(sum / 1024.0 / 1024 / 1024, 2);
            }
            catch { return 0; }
        }

        // ---------- 通过 HTTP 拉模型 (带进度) ----------
        /// <summary>POST /api/pull, 读 NDJSON 流算进度。服务端已经在跑才调用。</summary>
        public static async Task PullModelAsync(string baseUrl, string tag, Action<DownloadProgress> report, CancellationToken ct)
        {
            var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan };
            var req = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/api/pull");
            req.Content = new StringContent(
                "{\"model\":" + JsonString(tag) + ",\"stream\":true}", Encoding.UTF8, "application/json");
            var meter = new SpeedMeter();
            var js = new JavaScriptSerializer();
            var totals = new Dictionary<string, long>();
            var donePer = new Dictionary<string, long>();
            var lastReport = DateTime.MinValue;

            using (var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                if (!resp.IsSuccessStatusCode)
                    throw new IOException("拉取模型失败: HTTP " + (int)resp.StatusCode + " " + resp.ReasonPhrase);
                using (var stream = await resp.Content.ReadAsStreamAsync())
                using (var sr = new StreamReader(stream, Encoding.UTF8))
                {
                    string line;
                    while ((line = await sr.ReadLineAsync()) != null)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        Dictionary<string, object> d;
                        try { d = js.Deserialize<Dictionary<string, object>>(line); }
                        catch { continue; }
                        if (d == null) continue;

                        object err;
                        if (d.TryGetValue("error", out err) && err != null)
                            throw new InvalidOperationException(err.ToString());

                        var status = GetStr(d, "status");
                        var digest = GetStr(d, "digest");
                        var total = GetLong(d, "total");
                        var completed = GetLong(d, "completed");
                        if (!string.IsNullOrEmpty(digest))
                        {
                            if (total > 0) totals[digest] = total;
                            long prev;
                            donePer.TryGetValue(digest, out prev);
                            if (completed > prev)
                            {
                                // 一次跳几十 MB 说明这一层本来就在本地, 不算进速度 (否则会显示 2 GB/s)
                                if (completed - prev < 64L * 1024 * 1024) meter.Add(completed - prev);
                                donePer[digest] = completed;
                            }
                        }

                        long sumTotal = 0, sumDone = 0;
                        foreach (var kv in totals) sumTotal += kv.Value;
                        foreach (var kv in donePer) sumDone += kv.Value;

                        if ((DateTime.Now - lastReport).TotalMilliseconds >= 250 || status == "success")
                        {
                            lastReport = DateTime.Now;
                            var sp = meter.Speed;
                            var p = new DownloadProgress
                            {
                                Stage = string.IsNullOrEmpty(status) ? "正在下载模型" : status,
                                Detail = tag,
                                Done = sumDone,
                                Total = sumTotal,
                                SpeedBps = sp
                            };
                            if (sp > 0 && sumTotal > sumDone) p.EtaSeconds = (int)((sumTotal - sumDone) / sp);
                            if (report != null) report(p);
                        }
                    }
                }
            }
        }

        /// <summary>发一个空 prompt 让 ollama 把模型加载进内存。成功返回 null, 失败返回错误文字。</summary>
        public static async Task<string> PreloadModelAsync(string baseUrl, string tag, int timeoutSec, CancellationToken ct)
        {
            var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan };
            var req = new HttpRequestMessage(HttpMethod.Post, baseUrl.TrimEnd('/') + "/api/generate");
            req.Content = new StringContent(
                "{\"model\":" + JsonString(tag) + ",\"prompt\":\"\",\"keep_alive\":\"10m\"}",
                Encoding.UTF8, "application/json");
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(30, timeoutSec)));
                try
                {
                    using (var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token))
                    {
                        var text = await resp.Content.ReadAsStringAsync();
                        if (!resp.IsSuccessStatusCode)
                            return "HTTP " + (int)resp.StatusCode + ": " + text;
                        var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(text);
                        if (d == null) return null;
                        object err;
                        if (d.TryGetValue("error", out err) && err != null) return err.ToString();
                        return null;
                    }
                }
                catch (OperationCanceledException)
                {
                    if (ct.IsCancellationRequested) throw;
                    return "加载超时 (" + timeoutSec + " 秒), 模型可能太大或磁盘太慢。";
                }
                catch (Exception ex) { return ex.Message; }
            }
        }

        /// <summary>把本地 .gguf 导入成 ollama 模型 (ollama create)。只在服务已经跑着时调用。</summary>
        public static void ImportGguf(string ollamaExe, string host, string name, string ggufPath,
            Action<DownloadProgress> report)
        {
            var mf = Path.Combine(Path.GetTempPath(), "Modelfile-" + Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(mf, "FROM \"" + ggufPath + "\"\n", new UTF8Encoding(false));
            try
            {
                var psi = new ProcessStartInfo(ollamaExe, "create " + name + " -f \"" + mf + "\"")
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                    WorkingDirectory = Path.GetDirectoryName(ollamaExe) ?? Environment.CurrentDirectory
                };
                var restore = new List<KeyValuePair<string, string>>();
                ProcEnv.Set(psi, "OLLAMA_HOST", host, restore);
                Process p;
                try { p = Process.Start(psi); }
                finally { ProcEnv.Restore(restore); }
                using (p)
                {
                    var so = p.StandardOutput.ReadToEndAsync();
                    var se = p.StandardError.ReadToEndAsync();
                    if (report != null)
                        report(new DownloadProgress { Stage = "正在导入 GGUF (要复制一份模型, 可能要几分钟)", Detail = name });
                    if (!p.WaitForExit(3600 * 1000))
                    {
                        try { p.Kill(); } catch { }
                        throw new IOException("导入超时 (超过 1 小时)。");
                    }
                    try { Task.WaitAll(new Task[] { so, se }, 5000); } catch { }
                    var all = (so.Result ?? "") + (se.Result ?? "");
                    if (p.ExitCode != 0)
                        throw new IOException("导入失败: " + Tail(all, 400));
                    if (report != null)
                        report(new DownloadProgress { Stage = "✓ 导入完成", Detail = name, Done = 1, Total = 1 });
                }
            }
            finally { try { File.Delete(mf); } catch { } }
        }

        private static string Tail(string s, int n)
        {
            if (string.IsNullOrEmpty(s)) return "(没有输出)";
            s = s.Trim();
            return s.Length <= n ? s : s.Substring(s.Length - n);
        }

        internal static string JsonString(string s)
        {
            if (s == null) return "\"\"";
            var sb = new StringBuilder("\"");
            foreach (var ch in s)
            {
                if (ch == '"' || ch == '\\') sb.Append('\\').Append(ch);
                else if (ch == '\n') sb.Append("\\n");
                else if (ch == '\r') sb.Append("\\r");
                else if (ch == '\t') sb.Append("\\t");
                else sb.Append(ch);
            }
            return sb.Append('"').ToString();
        }

        private static string GetStr(Dictionary<string, object> d, string k)
        {
            object v;
            return d.TryGetValue(k, out v) && v != null ? v.ToString() : "";
        }

        private static long GetLong(Dictionary<string, object> d, string k)
        {
            object v;
            if (!d.TryGetValue(k, out v) || v == null) return 0;
            long n;
            return long.TryParse(v.ToString(), out n) ? n : 0;
        }
    }

    /// <summary>
    /// 临时 ollama 服务: 只用来在**设置页**下载 / 导入模型, 用完立刻关掉。
    ///
    /// v3.3 起"启动服务"只在主界面那一个按钮上, 设置页不再启动主服务。
    /// 但 ollama 的 /api/pull 和 `ollama create` 必须有服务端在跑, 所以这里
    /// 单独拉一个随机端口的 serve 进程, 下完就 Dispose 掉 —— 主服务没被碰过。
    /// </summary>
    public sealed class OllamaTempServer : IDisposable
    {
        private Process proc;
        public string BaseUrl { get; private set; }

        private OllamaTempServer() { }

        public static async Task<OllamaTempServer> StartAsync(string ollamaExe, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(ollamaExe) || !File.Exists(ollamaExe))
                throw new FileNotFoundException("找不到 ollama.exe, 请先在设置里下载或指定引擎目录。");

            var port = FreePort();
            var host = "127.0.0.1:" + port;
            var psi = new ProcessStartInfo(ollamaExe, "serve")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(ollamaExe) ?? Environment.CurrentDirectory
            };
            var restore = new List<KeyValuePair<string, string>>();
            ProcEnv.Set(psi, "OLLAMA_HOST", host, restore);
            Process p;
            try { p = Process.Start(psi); }
            finally { ProcEnv.Restore(restore); }

            var s = new OllamaTempServer { proc = p, BaseUrl = "http://" + host };
            // 必须把输出读走, 否则管道写满子进程会卡死
            p.OutputDataReceived += (a, b) => { };
            p.ErrorDataReceived += (a, b) => { };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();

            var http = new HttpClient(new HttpClientHandler { UseProxy = false })
            {
                Timeout = TimeSpan.FromSeconds(3)
            };
            for (int i = 0; i < 40; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (p.HasExited)
                    throw new InvalidOperationException("临时 ollama 服务启动失败, 退出码 " + p.ExitCode + "。");
                try
                {
                    using (var r = await http.GetAsync(s.BaseUrl + "/", ct))
                        if (r.IsSuccessStatusCode) return s;
                }
                catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
                catch { }
                try { await Task.Delay(500, ct); } catch (OperationCanceledException) { throw; }
            }
            s.Dispose();
            throw new TimeoutException("临时 ollama 服务 20 秒内没起来。");
        }

        private static int FreePort()
        {
            var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            l.Start();
            var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        public void Dispose()
        {
            var p = proc;
            proc = null;
            if (p == null) return;
            try { if (!p.HasExited) { p.Kill(); p.WaitForExit(5000); } }
            catch { }
            try { p.Dispose(); } catch { }
        }
    }

    /// <summary>
    /// ollama 引擎下载器: 不下整个 1.74GB 的 zip, 而是先读 zip 末尾的中央目录 (几 KB),
    /// 按显卡只挑需要的文件用 HTTP Range 逐个取, 支持断点续传、逐块重试、多个镜像轮换。
    /// </summary>
    public class OllamaInstaller
    {
        public const string FallbackTag = "v0.40.21";
        private const string AssetName = "ollama-windows-amd64.zip";
        private const int ChunkSize = 4 * 1024 * 1024;

        private readonly HttpClient http;

        public OllamaInstaller()
        {
            // GitHub / 镜像都要求 TLS 1.2+, 老机器上默认可能只开 1.0/1.1
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("LLMDeck/3.4");
        }

        private class MirrorPicker
        {
            public List<string> Urls = new List<string>();
            public int Index = 0;
            public string Current { get { return Urls[Index]; } }
            public void Next() { Index = (Index + 1) % Urls.Count; }
        }

        private class ZipEntry
        {
            public string Name = "";
            public long Comp, Uncomp, Offset;
            public int Method;
            public uint Crc;
        }

        /// <summary>下载源: 直连排第一 (通的话最快), 后面是镜像。GitHub 在国内经常 502, 镜像又不稳, 所以要轮换 + 重试。</summary>
        public static List<string> BuildUrls(string tag)
        {
            var direct = "https://github.com/ollama/ollama/releases/download/" + tag + "/" + AssetName;
            return new List<string>
            {
                direct,
                "https://gh-proxy.com/" + direct,
                "https://ghfast.top/" + direct
            };
        }

        public async Task<string> ResolveTagAsync(CancellationToken ct)
        {
            try
            {
                var req = new HttpRequestMessage(HttpMethod.Get,
                    "https://api.github.com/repos/ollama/ollama/releases/latest");
                req.Headers.Accept.ParseAdd("application/vnd.github+json");
                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    cts.CancelAfter(20000);
                    using (var resp = await http.SendAsync(req, cts.Token))
                    {
                        if (!resp.IsSuccessStatusCode) return FallbackTag;
                        var json = await resp.Content.ReadAsStringAsync();
                        var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
                        object tag;
                        if (d != null && d.TryGetValue("tag_name", out tag) && tag != null)
                        {
                            var s = tag.ToString();
                            if (!string.IsNullOrWhiteSpace(s)) return s;
                        }
                    }
                }
            }
            catch { }
            return FallbackTag;
        }

        /// <summary>下载引擎到 destDir。variant 决定取 zip 里的哪些目录。</summary>
        public async Task InstallAsync(string destDir, OllamaVariant variant,
            Action<DownloadProgress> report, CancellationToken ct)
        {
            Directory.CreateDirectory(destDir);
            var concrete = OllamaSetup.Resolve(variant);

            Send(report, new DownloadProgress { Stage = "正在查询 ollama 最新版本..." });
            var tag = await ResolveTagAsync(ct);

            var mp = new MirrorPicker { Urls = BuildUrls(tag) };
            long total = 0;
            foreach (var u in mp.Urls)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    mp.Index = mp.Urls.IndexOf(u);
                    total = await GetTotalSizeAsync(mp, ct);
                    if (total > 0) break;
                }
                catch (OperationCanceledException) { throw; }
                catch { }
            }
            if (total <= 0)
                throw new IOException("下载源都连不上 (GitHub 和镜像都不通)。\n"
                    + "请检查网络, 或自己下载 ollama 后把目录填到「引擎目录」里。");

            Send(report, new DownloadProgress { Stage = "正在读取安装包目录 (" + tag + ")...", Detail = "源: " + ShortUrl(mp.Current) });
            var entries = await ReadEntriesAsync(mp, total, ct);

            var wanted = new List<ZipEntry>();
            foreach (var e in entries) if (Want(e.Name, concrete)) wanted.Add(e);
            long wantBytes = 0;
            foreach (var e in wanted) wantBytes += e.Comp;

            Send(report, new DownloadProgress
            {
                Stage = "方案: " + OllamaSetup.VariantTitle(concrete),
                Detail = wanted.Count + " 个文件",
                Done = 0,
                Total = wantBytes
            });

            var meter = new SpeedMeter();
            long done = 0;
            var lastReport = DateTime.MinValue;
            Action<long> onBytes = n =>
            {
                done += n;
                meter.Add(n);
                if ((DateTime.Now - lastReport).TotalMilliseconds < 250) return;
                lastReport = DateTime.Now;
                var sp = meter.Speed;
                var p = new DownloadProgress
                {
                    Stage = "正在下载 " + OllamaSetup.VariantTitle(concrete),
                    Done = done,
                    Total = wantBytes,
                    SpeedBps = sp
                };
                if (sp > 0 && wantBytes > done) p.EtaSeconds = (int)((wantBytes - done) / sp);
                Send(report, p);
            };

            foreach (var e in wanted)
            {
                ct.ThrowIfCancellationRequested();
                await DownloadEntryAsync(mp, e, destDir, onBytes, report, ct);
            }

            var exe = Path.Combine(destDir, "ollama.exe");
            if (!File.Exists(exe)) throw new IOException("下载完成但没找到 ollama.exe, 安装包结构可能变了。");

            Send(report, new DownloadProgress
            {
                Stage = "✓ 下载完成",
                Detail = OllamaSetup.VariantTitle(concrete),
                Done = wantBytes,
                Total = wantBytes
            });
        }

        private static bool Want(string name, OllamaVariant v)
        {
            if (name.EndsWith("/")) return false;
            bool c12 = name.StartsWith("lib/ollama/cuda_v12/", StringComparison.OrdinalIgnoreCase);
            bool c13 = name.StartsWith("lib/ollama/cuda_v13/", StringComparison.OrdinalIgnoreCase);
            bool vk = name.StartsWith("lib/ollama/vulkan/", StringComparison.OrdinalIgnoreCase);
            if (c12) return v == OllamaVariant.Cuda12;
            if (c13) return v == OllamaVariant.Cuda13;
            if (vk) return v == OllamaVariant.Vulkan;
            return true;
        }

        private static void Send(Action<DownloadProgress> report, DownloadProgress p)
        {
            if (report == null) return;
            try { report(p); } catch { }
        }

        private static string ShortUrl(string url)
        {
            if (string.IsNullOrEmpty(url)) return "";
            return url.Length <= 60 ? url : url.Substring(0, 57) + "...";
        }

        // ---------- HTTP Range ----------
        private async Task<long> GetTotalSizeAsync(MirrorPicker mp, CancellationToken ct)
        {
            var req = new HttpRequestMessage(HttpMethod.Get, mp.Current);
            req.Headers.Range = new RangeHeaderValue(0, 0);
            using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                cts.CancelAfter(25000);
                using (var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token))
                {
                    if (resp.StatusCode != HttpStatusCode.PartialContent)
                        throw new IOException("该源不支持断点续传 (HTTP " + (int)resp.StatusCode + ")");
                    var cr = resp.Content.Headers.ContentRange;
                    if (cr == null || cr.Length == null) throw new IOException("拿不到文件大小");
                    return cr.Length.Value;
                }
            }
        }

        /// <summary>取 [a, b] 这一段。同一源失败两次就换下一个源。</summary>
        private async Task<byte[]> FetchRangeAsync(MirrorPicker mp, long a, long b, CancellationToken ct)
        {
            Exception last = null;
            int fails = 0;
            int maxTries = mp.Urls.Count * 2 + 2;
            for (int attempt = 0; attempt < maxTries; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var req = new HttpRequestMessage(HttpMethod.Get, mp.Current);
                    req.Headers.Range = new RangeHeaderValue(a, b);
                    using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        cts.CancelAfter(90000);
                        using (var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token))
                        {
                            if (resp.StatusCode != HttpStatusCode.PartialContent)
                                throw new IOException("该源不支持断点续传 (HTTP " + (int)resp.StatusCode + ")");
                            var data = await resp.Content.ReadAsByteArrayAsync();
                            var want = (int)(b - a + 1);
                            if (data.Length != want)
                                throw new IOException("返回长度不对: " + data.Length + " ≠ " + want);
                            return data;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    if (ct.IsCancellationRequested) throw;
                    last = new IOException("读取超时");
                    fails++;
                }
                catch (Exception ex)
                {
                    last = ex;
                    fails++;
                }
                if (fails >= 2) { mp.Next(); fails = 0; }
                try { await Task.Delay(1200, ct); } catch (OperationCanceledException) { throw; }
            }
            throw new IOException("下载失败: " + (last == null ? "未知错误" : last.Message));
        }

        // ---------- zip 目录解析 ----------
        private async Task<List<ZipEntry>> ReadEntriesAsync(MirrorPicker mp, long total, CancellationToken ct)
        {
            int tailLen = (int)Math.Min(131072, total);
            var tail = await FetchRangeAsync(mp, total - tailLen, total - 1, ct);
            int eocd = -1;
            for (int i = tail.Length - 22; i >= 0; i--)
            {
                if (tail[i] == 'P' && tail[i + 1] == 'K' && tail[i + 2] == 5 && tail[i + 3] == 6) { eocd = i; break; }
            }
            if (eocd < 0)
                throw new IOException("安装包结构不对 (找不到目录索引), 下载源可能返回了错误页面。");
            long cdSize = BitConverter.ToUInt32(tail, eocd + 12);
            long cdOff = BitConverter.ToUInt32(tail, eocd + 16);
            if (cdSize <= 0 || cdOff <= 0 || cdOff + cdSize > total)
                throw new IOException("安装包目录索引越界, 可能是不完整的镜像。");

            var cd = await FetchRangeAsync(mp, cdOff, cdOff + cdSize - 1, ct);
            var list = new List<ZipEntry>();
            int p = 0;
            while (p + 46 <= cd.Length && cd[p] == 'P' && cd[p + 1] == 'K' && cd[p + 2] == 1 && cd[p + 3] == 2)
            {
                var e = new ZipEntry();
                e.Method = BitConverter.ToUInt16(cd, p + 10);
                e.Crc = BitConverter.ToUInt32(cd, p + 16);
                e.Comp = BitConverter.ToUInt32(cd, p + 20);
                e.Uncomp = BitConverter.ToUInt32(cd, p + 24);
                int nameLen = BitConverter.ToUInt16(cd, p + 28);
                int extraLen = BitConverter.ToUInt16(cd, p + 30);
                int cmtLen = BitConverter.ToUInt16(cd, p + 32);
                e.Offset = BitConverter.ToUInt32(cd, p + 42);
                e.Name = Encoding.UTF8.GetString(cd, p + 46, nameLen);
                list.Add(e);
                p += 46 + nameLen + extraLen + cmtLen;
            }
            if (list.Count == 0) throw new IOException("安装包目录是空的, 镜像可能有问题。");
            return list;
        }

        // ---------- 单个文件 ----------
        private async Task DownloadEntryAsync(MirrorPicker mp, ZipEntry e, string destDir,
            Action<long> onBytes, Action<DownloadProgress> report, CancellationToken ct)
        {
            var root = Path.GetFullPath(destDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(Path.Combine(destDir, e.Name.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return;   // 防路径穿越
            Directory.CreateDirectory(Path.GetDirectoryName(full));

            // 已经下好且大小对得上就跳过 (重跑时不用重新下)
            if (File.Exists(full) && new FileInfo(full).Length == e.Uncomp) return;

            var part = full + ".part";
            for (int attempt = 0; attempt < 2; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    await FetchEntryBytesAsync(mp, e, part, onBytes, report, ct);
                    Inflate(part, full, e.Method);
                    if (new FileInfo(full).Length != e.Uncomp)
                        throw new IOException("解压后大小不对: " + e.Name);
                    if (e.Crc != 0 && Crc32OfFile(full) != e.Crc)
                        throw new IOException("校验和不匹配: " + e.Name);
                    try { File.Delete(part); } catch { }
                    return;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    try { if (File.Exists(full)) File.Delete(full); } catch { }
                    try { if (File.Exists(part)) File.Delete(part); } catch { }
                    if (attempt == 1)
                        throw new IOException("下载 " + e.Name + " 失败: " + ex.Message);
                }
            }
        }

        private async Task FetchEntryBytesAsync(MirrorPicker mp, ZipEntry e, string part,
            Action<long> onBytes, Action<DownloadProgress> report, CancellationToken ct)
        {
            long have = File.Exists(part) ? new FileInfo(part).Length : 0;
            if (have > e.Comp) { try { File.Delete(part); } catch { } have = 0; }

            var hdr = await FetchRangeAsync(mp, e.Offset, e.Offset + 29, ct);
            if (hdr.Length < 30 || hdr[0] != 'P' || hdr[1] != 'K' || hdr[2] != 3 || hdr[3] != 4)
                throw new IOException("文件头损坏: " + e.Name);
            int nameLen = BitConverter.ToUInt16(hdr, 26);
            int extraLen = BitConverter.ToUInt16(hdr, 28);
            long dataOff = e.Offset + 30 + nameLen + extraLen;

            using (var fs = new FileStream(part, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
            {
                fs.SetLength(have);
                fs.Seek(have, SeekOrigin.Begin);
                long pos = have;
                while (pos < e.Comp)
                {
                    ct.ThrowIfCancellationRequested();
                    long end = Math.Min(pos + ChunkSize, e.Comp) - 1;
                    var buf = await FetchRangeAsync(mp, dataOff + pos, dataOff + end, ct);
                    await fs.WriteAsync(buf, 0, buf.Length, ct);
                    pos += buf.Length;
                    if (onBytes != null) onBytes(buf.Length);
                }
                await fs.FlushAsync(ct);
            }
        }

        private static void Inflate(string part, string dest, int method)
        {
            if (method == 0)
            {
                File.Copy(part, dest, true);
                return;
            }
            using (var src = File.OpenRead(part))
            using (var ds = new DeflateStream(src, CompressionMode.Decompress))
            using (var dst = File.Create(dest))
            {
                var buf = new byte[81920];
                int n;
                while ((n = ds.Read(buf, 0, buf.Length)) > 0) dst.Write(buf, 0, n);
            }
        }

        // ---------- CRC32 (校验下载有没有被镜像弄坏) ----------
        private static readonly uint[] CrcTable = MakeCrcTable();

        private static uint[] MakeCrcTable()
        {
            var t = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                t[i] = c;
            }
            return t;
        }

        public static uint Crc32OfFile(string path)
        {
            using (var fs = File.OpenRead(path))
            {
                uint crc = 0xFFFFFFFF;
                var buf = new byte[81920];
                int n;
                while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                    for (int i = 0; i < n; i++) crc = CrcTable[(crc ^ buf[i]) & 0xFF] ^ (crc >> 8);
                return crc ^ 0xFFFFFFFF;
            }
        }
    }
}
