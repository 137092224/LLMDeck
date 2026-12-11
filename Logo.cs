using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Qwen4Deploy
{
    /// <summary>
    /// 程序 logo: 圆角方块 + 白色 Q 字环 + 中心一颗琥珀色圆点。
    /// 纯 GDI+ 现画, 不依赖任何外部图片资源, 所以交叉编译和单文件分发都不受影响。
    /// </summary>
    public static class Logo
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private static Icon cachedIcon;

        /// <summary>画一张指定边长的 logo 位图 (透明底)。调用方负责释放。</summary>
        public static Bitmap GetBitmap(int size)
        {
            if (size < 8) size = 8;
            var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                var full = new RectangleF(0, 0, size, size);
                using (var path = RoundedRect(full, size * 0.22f))
                using (var bg = new SolidBrush(Color.FromArgb(15, 118, 110)))
                {
                    g.FillPath(bg, path);
                }

                // Q 的环
                float pad = size * 0.19f;
                var ring = new RectangleF(pad, pad, size - pad * 2, size - pad * 2);
                float penW = size * 0.10f;
                using (var pen = new Pen(Color.White, penW))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    g.DrawEllipse(pen, ring);

                    // Q 的尾巴: 从环的右下角往外拉一小段
                    float tx = ring.Right - ring.Width * 0.16f;
                    float ty = ring.Bottom - ring.Height * 0.16f;
                    g.DrawLine(pen, tx - ring.Width * 0.06f, ty - ring.Height * 0.06f,
                        tx + ring.Width * 0.20f, ty + ring.Height * 0.20f);
                }

                // 中心圆点: 一颗"被激活的专家"
                float dot = size * 0.17f;
                float c = size / 2f;
                using (var dotBrush = new SolidBrush(Color.FromArgb(255, 196, 61)))
                {
                    g.FillEllipse(dotBrush, c - dot / 2f, c - dot / 2f, dot, dot);
                }
            }
            return bmp;
        }

        /// <summary>窗口图标 / 托盘图标共用, 只建一次。</summary>
        public static Icon GetIcon()
        {
            if (cachedIcon != null) return cachedIcon;
            var bmp = GetBitmap(64);
            try
            {
                var h = bmp.GetHicon();
                try
                {
                    // Clone 一份托管副本, 然后立刻销毁原生句柄, 避免句柄泄漏
                    cachedIcon = (Icon)Icon.FromHandle(h).Clone();
                }
                finally
                {
                    DestroyIcon(h);
                }
            }
            finally
            {
                bmp.Dispose();
            }
            return cachedIcon;
        }

        private static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = radius * 2f;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}
