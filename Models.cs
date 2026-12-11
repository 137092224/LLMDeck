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
        public int Context = 4096;          // 上下文长度 (tokens)
        public int Ngl = 999;               // GPU 卸载层数, 999 = 全部
        public bool MoeEnabled = true;      // 启用 MoE 优化
        public int NCpuMoe = 20;            // 前 N 层专家放内存, 其余放显卡 (0-40)
        public bool MtpEnabled = true;      // 启用 MTP 推测解码
        public int MtpNMax = 1;             // 推测深度 1-3
        public int Threads = 16;            // CPU 线程数, 16 = 自动
        public int BatchSize = 2048;        // -b
        public int UBatch = 128;            // -ub
        public int MaxConcurrent = 2;       // -np / --parallel
        public bool AutoLowerConfig = true; // 内存不足时自动降低配置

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

        public static ProfileParams ForProfile(string profile)
        {
            if (profile == "performance") return Performance();
            if (profile == "efficiency") return Efficiency();
            return Standard();
        }

        /// <summary>性能: 全部层卸载 + MoE 部分放内存 + MTP 深度 2, 单并发 (吞吐优先)。</summary>
        public static ProfileParams Performance()
        {
            var p = new ProfileParams();
            p.Context = 4096;
            p.Ngl = 999;
            p.MoeEnabled = true;
            p.NCpuMoe = 20;
            p.MtpEnabled = true;
            p.MtpNMax = 2;      // 3070 实测深度 2 最好, 深度 4 明显掉速, 绝不默认 4
            p.Threads = 16;
            p.BatchSize = 2048;
            p.UBatch = 256;
            p.MaxConcurrent = 1; // 单并发: 每会话拿满 4096 上下文, 不被平分
            p.AutoLowerConfig = false;
            return p;
        }

        /// <summary>标准: 混合卸载 + MTP 深度 1, 2 并发 (推荐, 兼顾速度与多会话)。</summary>
        public static ProfileParams Standard()
        {
            var p = new ProfileParams();
            p.Context = 4096;
            p.Ngl = 999;
            p.MoeEnabled = true;
            p.NCpuMoe = 20;     // 部分卸载比 -cmoe (全放内存) 实测快约 60%
            p.MtpEnabled = true;
            p.MtpNMax = 1;
            p.Threads = 16;
            p.BatchSize = 2048;
            p.UBatch = 128;
            p.MaxConcurrent = 2;
            p.AutoLowerConfig = true;
            return p;
        }

        /// <summary>效率: 只卸载 20 层, 关掉 MoE 与 MTP, 单并发 (最省显存与内存, 最稳)。</summary>
        public static ProfileParams Efficiency()
        {
            var p = new ProfileParams();
            p.Context = 4096;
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
