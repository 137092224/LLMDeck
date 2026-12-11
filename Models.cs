using System;

namespace Qwen4Deploy
{
    /// <summary>
    /// 一个 API 密钥条目: 名称 + 密钥 + 是否启用。
    /// 名称只给用户看, 用来区分"这个密钥给了谁", 不会传给 llama-server。
    /// </summary>
    public class ApiKeyEntry
    {
        public string Name = "";
        public string Key = "";
        public bool Enabled = true;

        public ApiKeyEntry() { }

        public ApiKeyEntry(string name, string key, bool enabled)
        {
            Name = name ?? "";
            Key = key ?? "";
            Enabled = enabled;
        }

        public ApiKeyEntry Clone()
        {
            return new ApiKeyEntry(Name, Key, Enabled);
        }

        /// <summary>勾选且填了密钥才算可用。</summary>
        public bool IsUsable { get { return Enabled && !string.IsNullOrWhiteSpace(Key); } }
    }

    /// <summary>
    /// 一个运行预设的全部推理参数。性能 / 标准 / 效率三档各存一份, 互不影响:
    /// 用户在某一档里改的参数只属于那一档, 切到别的档再切回来还在。
    /// </summary>
    public class ProfileParams
    {
        // v3.5 起: 这些字段值就是"高"档在小显存机器上的出厂默认 (见截图那套配置)。
        public int Context = 32768;         // 上下文长度 (tokens), 144 KB
        public int Ngl = 999;               // GPU 卸载层数, 999 = 全部
        public bool MoeEnabled = true;      // 启用 MoE 优化
        public int NCpuMoe = 40;            // 前 N 层专家放内存, 其余放显卡 (0-40)
        public bool MtpEnabled = true;      // 启用 MTP 推测解码
        public int MtpNMax = 1;             // 推测深度 1-3
        public int Threads = 16;            // CPU 线程数, 16 = 自动
        public int BatchSize = 2048;        // -b
        public int UBatch = 256;            // -ub
        public int MaxConcurrent = 1;       // -np / --parallel, 小显存单并发
        public bool AutoLowerConfig = false;// 内存不足时自动降低配置

        public ProfileParams Clone()
        {
            var p = new ProfileParams();
            p.CopyFrom(this);
            return p;
        }

        public void CopyFrom(ProfileParams o)
        {
            if (o == null) return;
            Context = o.Context;
            Ngl = o.Ngl;
            MoeEnabled = o.MoeEnabled;
            NCpuMoe = o.NCpuMoe;
            MtpEnabled = o.MtpEnabled;
            MtpNMax = o.MtpNMax;
            Threads = o.Threads;
            BatchSize = o.BatchSize;
            UBatch = o.UBatch;
            MaxConcurrent = o.MaxConcurrent;
            AutoLowerConfig = o.AutoLowerConfig;
        }

        /// <summary>坏值钳制: 损坏或过期的配置绝不能产生非法参数。</summary>
        public void Clamp()
        {
            if (Context != 4096 && Context != 8192 && Context != 16384
                && Context != 32768 && Context != 65536 && Context != 131072) Context = 4096;
            if (Ngl < 0 || Ngl > 999) Ngl = 999;
            if (NCpuMoe < 0) NCpuMoe = 0;
            if (NCpuMoe > 40) NCpuMoe = 40;
            if (MtpNMax < 1) MtpNMax = 1;
            if (MtpNMax > 3) MtpNMax = 3;
            if (Threads < 1 || Threads > 32) Threads = 16;
            if (BatchSize < 1 || BatchSize > 8192) BatchSize = 2048;
            if (UBatch < 1 || UBatch > 4096) UBatch = 128;
            if (MaxConcurrent < 1 || MaxConcurrent > 16) MaxConcurrent = 2;
        }

        /// <summary>
        /// 大显存门槛: >= 20GB (RTX 3090/4090/5090 等) 认为能把 35B-A3B 的专家层全部放进显卡,
        /// 此时没必要再分流到内存 —— 分流反而要走 PCIe, 更慢。
        /// </summary>
        public const double BigVramGb = 20.0;

        /// <summary>按显存自适应生成默认值。vramGb <= 0 表示未知, 按小显存保守配置。</summary>
        public static ProfileParams ForProfile(string profile, double vramGb = 0)
        {
            if (profile == "performance") return Performance(vramGb);
            if (profile == "efficiency") return Efficiency(vramGb);
            return Standard(vramGb);
        }

        /// <summary>
        /// 高 (原"性能"): 小显存 = 你的截图那套 (专家 40 层放内存, 单并发)。
        /// 大显存 (5090 等): 专家全部放显卡 (NCpuMoe=0), 双并发, 上下文拉满, MTP 深度 2。
        /// </summary>
        public static ProfileParams Performance(double vramGb = 0)
        {
            var p = new ProfileParams();   // 字段初值即小显存基准 (=截图那套)
            if (vramGb >= BigVramGb)
            {
                p.NCpuMoe = 0;             // 专家全放显卡, 不走 PCIe, 5090 上最快
                p.MaxConcurrent = 2;       // 显存够, 开双并发提升吞吐
                p.Context = 65536;         // 288 KB, 大显存喂得饱
                p.MtpNMax = 2;             // 算力强, 推测解码深度 2 更赚
            }
            return p;
        }

        /// <summary>
        /// 中 (原"标准"): 兼顾速度与多会话。大显存时专家也全放显卡, 并发提到 3。
        /// </summary>
        public static ProfileParams Standard(double vramGb = 0)
        {
            var p = new ProfileParams();
            p.Context = 16384;
            p.NCpuMoe = 20;     // 小显存: 部分卸载比 -cmoe (全放内存) 实测快约 60%
            p.UBatch = 128;
            p.MaxConcurrent = 2;
            p.AutoLowerConfig = true;
            if (vramGb >= BigVramGb)
            {
                p.NCpuMoe = 0;
                p.Context = 32768;
                p.MaxConcurrent = 3;
                p.AutoLowerConfig = false;
            }
            return p;
        }

        /// <summary>
        /// 低 (原"效率"): 最省最稳。大显存时仍保守, 只把卸载层数拉满、上下文适度放大。
        /// </summary>
        public static ProfileParams Efficiency(double vramGb = 0)
        {
            var p = new ProfileParams();
            p.Context = 8192;
            p.Ngl = 20;
            p.MoeEnabled = false;
            p.NCpuMoe = 0;
            p.MtpEnabled = false;
            p.MtpNMax = 1;
            p.Threads = 8;
            p.BatchSize = 1024;
            p.UBatch = 128;
            p.MaxConcurrent = 1;
            p.AutoLowerConfig = true;
            if (vramGb >= BigVramGb)
            {
                p.Ngl = 999;       // 显卡够大, 全卸载也不占多少, 速度反而更好
                p.Context = 16384;
            }
            return p;
        }
    }

    /// <summary>一键检查的单项结果。</summary>
    public class CheckItem
    {
        public string Title = "";
        public bool Ok = false;
        public string Detail = "";

        public CheckItem() { }

        public CheckItem(string title, bool ok, string detail)
        {
            Title = title ?? "";
            Ok = ok;
            Detail = detail ?? "";
        }
    }
}
