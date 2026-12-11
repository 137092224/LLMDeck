using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Qwen4Deploy
{
    /// <summary>
    /// 统一的界面外观库 (v3.3 界面重做)。
    ///
    /// 以前每个窗口各写各的颜色和坐标, 改一处要动好几处, 也不好看。
    /// 现在所有窗口都从这里取: 配色、字体、圆角卡片、按钮、输入框、主题切换、整体缩放。
    ///
    /// 主题: 只给"标注了角色的控件"上色 (Tag 里存角色常量), 没标注的保持创建时的颜色,
    /// 这样状态徽章、彩色按钮这些"有自己语义颜色"的控件不会被主题冲掉。
    /// </summary>
    public static class UiKit
    {
        public static bool Dark = false;

        // ---------- 配色 ----------
        public static Color AppBg { get { return Dark ? Color.FromArgb(22, 24, 29) : Color.FromArgb(242, 245, 249); } }
        public static Color CardBg { get { return Dark ? Color.FromArgb(33, 36, 43) : Color.White; } }
        public static Color Border { get { return Dark ? Color.FromArgb(56, 61, 70) : Color.FromArgb(224, 229, 236); } }
        public static Color Text { get { return Dark ? Color.FromArgb(233, 237, 242) : Color.FromArgb(28, 37, 47); } }
        public static Color SubText { get { return Dark ? Color.FromArgb(148, 158, 170) : Color.FromArgb(104, 116, 130); } }
        public static Color Accent { get { return Color.FromArgb(13, 116, 108); } }
        public static Color AccentDark { get { return Color.FromArgb(9, 92, 86); } }
        public static Color AccentSoft { get { return Dark ? Color.FromArgb(22, 54, 52) : Color.FromArgb(226, 244, 241); } }
        public static Color Success { get { return Color.FromArgb(42, 132, 82); } }
        public static Color SuccessSoft { get { return Dark ? Color.FromArgb(24, 52, 36) : Color.FromArgb(222, 243, 228); } }
        public static Color Danger { get { return Color.FromArgb(200, 54, 54); } }
        public static Color DangerSoft { get { return Dark ? Color.FromArgb(62, 28, 28) : Color.FromArgb(251, 229, 229); } }
        public static Color Warn { get { return Color.FromArgb(176, 116, 25); } }
        public static Color WarnSoft { get { return Dark ? Color.FromArgb(58, 46, 22) : Color.FromArgb(255, 243, 214); } }
        public static Color InputBg { get { return Dark ? Color.FromArgb(42, 46, 54) : Color.FromArgb(248, 250, 252); } }
        public static Color NavBg { get { return Dark ? Color.FromArgb(28, 31, 37) : Color.FromArgb(250, 251, 253); } }
        public static Color Hover { get { return Dark ? Color.FromArgb(48, 53, 62) : Color.FromArgb(238, 242, 247); } }
        public static Color LogBg { get { return Dark ? Color.FromArgb(12, 13, 16) : Color.FromArgb(22, 24, 29); } }
        public static Color LogText { get { return Color.FromArgb(214, 221, 230); } }

        // ---------- 字体 ----------
        public const string Family = "Microsoft YaHei";
        public static Font Body { get { return new Font(Family, 9F); } }
        public static Font Small { get { return new Font(Family, 8.2F); } }
        public static Font H1 { get { return new Font(Family, 16F, FontStyle.Bold); } }
        public static Font H2 { get { return new Font(Family, 12F, FontStyle.Bold); } }
        public static Font H3 { get { return new Font(Family, 10F, FontStyle.Bold); } }
        public static Font Mono { get { return new Font("Consolas", 9F); } }

        // ---------- 主题角色 (存进控件 Tag) ----------
        public const string RAppBg = "appbg";
        public const string RCard = "card";
        public const string RText = "text";
        public const string RSub = "sub";
        public const string RInput = "input";
        public const string RNav = "nav";
        public const string RNavActive = "navactive";
        public const string RBtn = "btn";
        public const string RBtnPrimary = "btnprimary";
        public const string RBtnDanger = "btndanger";

        // ---------- 圆角 ----------
        public static GraphicsPath RoundPath(Rectangle r, int radius)
        {
            var p = new GraphicsPath();
            if (radius <= 0) { p.AddRectangle(r); return p; }
            int d = radius * 2;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Round(Control c, int radius)
        {
            if (c == null || c.Width <= 0 || c.Height <= 0) return;
            try
            {
                using (var p = RoundPath(new Rectangle(0, 0, c.Width, c.Height), radius))
                    c.Region = new Region(p);
            }
            catch { }
        }

        // ---------- 控件工厂 ----------
        public static CardPanel Card(Control parent, int x, int y, int w, int h, string title)
        {
            var c = new CardPanel { Location = new Point(x, y), Size = new Size(w, h), Tag = RCard };
            if (!string.IsNullOrEmpty(title))
                c.Controls.Add(new Label
                {
                    Text = title, Location = new Point(16, 12), Size = new Size(w - 32, 24),
                    Font = H3, ForeColor = Text, Tag = RText
                });
            if (parent != null) parent.Controls.Add(c);
            return c;
        }

        public static Label Head(Control parent, string text, int x, int y, int w)
        {
            var l = new Label { Text = text, Location = new Point(x, y), Size = new Size(w, 32), Font = H2, ForeColor = Text, Tag = RText };
            if (parent != null) parent.Controls.Add(l);
            return l;
        }

        public static Label Title(Control parent, string text, int x, int y, int w)
        {
            var l = new Label { Text = text, Location = new Point(x, y), Size = new Size(w, 24), Font = H3, ForeColor = Text, Tag = RText };
            if (parent != null) parent.Controls.Add(l);
            return l;
        }

        /// <summary>灰色小字说明。</summary>
        public static Label Note(Control parent, string text, int x, int y, int w, int h = 20)
        {
            var l = new Label { Text = text, Location = new Point(x, y), Size = new Size(w, h), Font = Small, ForeColor = SubText, Tag = RSub };
            if (parent != null) parent.Controls.Add(l);
            return l;
        }

        public static Label Field(Control parent, string text, int x, int y, int w = 200)
        {
            var l = new Label { Text = text, Location = new Point(x, y), Size = new Size(w, 22), ForeColor = Text, Tag = RText };
            if (parent != null) parent.Controls.Add(l);
            return l;
        }

        public static TextBox Input(Control parent, int x, int y, int w)
        {
            var t = new TextBox
            {
                Location = new Point(x, y), Size = new Size(w, 24),
                BorderStyle = BorderStyle.FixedSingle, BackColor = InputBg, ForeColor = Text, Tag = RInput
            };
            if (parent != null) parent.Controls.Add(t);
            return t;
        }

        public static ComboBox Pick(Control parent, int x, int y, int w)
        {
            var c = new ComboBox
            {
                Location = new Point(x, y), Size = new Size(w, 24),
                DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat,
                BackColor = InputBg, ForeColor = Text, Tag = RInput
            };
            if (parent != null) parent.Controls.Add(c);
            return c;
        }

        public static CheckBox Check(Control parent, string text, int x, int y, int w = 320)
        {
            var c = new CheckBox { Text = text, Location = new Point(x, y), Size = new Size(w, 24), ForeColor = Text, Tag = RText };
            if (parent != null) parent.Controls.Add(c);
            return c;
        }

        public static NumericUpDown Num(Control parent, int x, int y, int w, decimal min, decimal max)
        {
            var n = new NumericUpDown
            {
                Location = new Point(x, y), Size = new Size(w, 24),
                Minimum = min, Maximum = max, BorderStyle = BorderStyle.FixedSingle,
                BackColor = InputBg, ForeColor = Text, Tag = RInput
            };
            if (parent != null) parent.Controls.Add(n);
            return n;
        }

        public static Button Btn(Control parent, string text, int x, int y, int w, int h = 28)
        {
            var b = NewButton(text, w, h, CardBg, Text, Border, 1, Hover);
            b.Tag = RBtn;
            b.Location = new Point(x, y);
            if (parent != null) parent.Controls.Add(b);
            return b;
        }

        public static Button PrimaryBtn(Control parent, string text, int x, int y, int w, int h = 32)
        {
            var b = NewButton(text, w, h, Accent, Color.White, Accent, 0, AccentDark);
            b.Tag = RBtnPrimary;
            b.Location = new Point(x, y);
            if (parent != null) parent.Controls.Add(b);
            return b;
        }

        public static Button DangerBtn(Control parent, string text, int x, int y, int w, int h = 32)
        {
            var b = NewButton(text, w, h, Danger, Color.White, Danger, 0, Color.FromArgb(168, 42, 42));
            b.Tag = RBtnDanger;
            b.Location = new Point(x, y);
            if (parent != null) parent.Controls.Add(b);
            return b;
        }

        private static Button NewButton(string text, int w, int h, Color bg, Color fg, Color border, int borderSize, Color hover)
        {
            var b = new Button
            {
                Text = text, Size = new Size(w, h), FlatStyle = FlatStyle.Flat,
                Font = Body, Cursor = Cursors.Hand, UseVisualStyleBackColor = false,
                BackColor = bg, ForeColor = fg
            };
            b.FlatAppearance.BorderSize = borderSize;
            b.FlatAppearance.BorderColor = border;
            b.FlatAppearance.MouseOverBackColor = hover;
            b.FlatAppearance.CheckedBackColor = bg;
            Round(b, 6);
            b.Resize += (s, e) => Round(b, 6);
            return b;
        }

        /// <summary>彩色小徽章 (状态 / CUDA 可用 这类)。</summary>
        public static Label Badge(Control parent, string text, int x, int y, int w, int h, Color bg, Color fg)
        {
            var l = new Label
            {
                Text = text, Location = new Point(x, y), Size = new Size(w, h),
                BackColor = bg, ForeColor = fg, TextAlign = ContentAlignment.MiddleCenter,
                Font = H3
            };
            if (parent != null) parent.Controls.Add(l);
            return l;
        }

        // ---------- 主题 ----------
        /// <summary>按控件 Tag 里的角色重新上色; 没标注的控件保持原色, 只递归进去。</summary>
        public static void ApplyTheme(Control root)
        {
            if (root == null) return;
            foreach (Control c in root.Controls)
            {
                var role = c.Tag as string;
                if (role != null)
                {
                    switch (role)
                    {
                        case RAppBg: c.BackColor = AppBg; break;
                        case RCard:
                            if (c is CardPanel) c.Invalidate(); else c.BackColor = CardBg;
                            break;
                        case RText: c.ForeColor = Text; break;
                        case RSub: c.ForeColor = SubText; break;
                        case RInput: c.BackColor = InputBg; c.ForeColor = Text; break;
                        case RNav: c.BackColor = NavBg; break;
                        case RNavActive: c.BackColor = AccentSoft; break;
                        case RBtn:
                            c.BackColor = CardBg; c.ForeColor = Text;
                            var fb = c as Button;
                            if (fb != null) { fb.FlatAppearance.BorderColor = Border; fb.FlatAppearance.MouseOverBackColor = Hover; }
                            break;
                        case RBtnPrimary:
                            c.BackColor = Accent; c.ForeColor = Color.White;
                            var fp = c as Button;
                            if (fp != null) fp.FlatAppearance.MouseOverBackColor = AccentDark;
                            break;
                        case RBtnDanger:
                            c.BackColor = Danger; c.ForeColor = Color.White;
                            break;
                    }
                }
                if (c.HasChildren) ApplyTheme(c);
            }
        }

        // ---------- 整体缩放 ----------
        private static readonly Dictionary<Control, Rectangle> baseBounds = new Dictionary<Control, Rectangle>();
        private static readonly Dictionary<Control, Font> baseFonts = new Dictionary<Control, Font>();
        private static readonly Dictionary<CardPanel, int> baseRadius = new Dictionary<CardPanel, int>();

        /// <summary>在 100% 状态下记录所有控件的原始位置/大小/字体, 之后可以随便缩放。</summary>
        public static void CaptureScale(Control root)
        {
            Walk(root, c =>
            {
                if (!baseBounds.ContainsKey(c)) baseBounds[c] = c.Bounds;
                if (!baseFonts.ContainsKey(c)) baseFonts[c] = c.Font;
                var card = c as CardPanel;
                if (card != null && !baseRadius.ContainsKey(card)) baseRadius[card] = card.Radius;
            });
        }

        /// <summary>按 f 倍还原/放大。永远基于 CaptureScale 记下来的原始值, 反复调用不会累积误差。</summary>
        public static void ApplyScale(Control root, double f)
        {
            if (f < 1.0 || f > 1.5) f = 1.0;
            Walk(root, c =>
            {
                Rectangle b;
                if (baseBounds.TryGetValue(c, out b))
                    c.Bounds = new Rectangle(
                        (int)Math.Round(b.X * f), (int)Math.Round(b.Y * f),
                        (int)Math.Round(b.Width * f), (int)Math.Round(b.Height * f));
                Font bf;
                if (baseFonts.TryGetValue(c, out bf) && bf != null)
                    c.Font = new Font(bf.FontFamily, (float)(bf.Size * f), bf.Style);
                var card = c as CardPanel;
                int r;
                if (card != null && baseRadius.TryGetValue(card, out r)) card.Radius = (int)Math.Round(r * f);
            });
        }

        /// <summary>窗体关闭时清掉缓存, 免得静态字典一直拿着已释放的控件。</summary>
        public static void ReleaseScale(Control root)
        {
            var dead = new List<Control>();
            Walk(root, c => dead.Add(c));
            foreach (var c in dead)
            {
                baseBounds.Remove(c);
                baseFonts.Remove(c);
                var card = c as CardPanel;
                if (card != null) baseRadius.Remove(card);
            }
        }

        private static void Walk(Control root, Action<Control> act)
        {
            if (root == null) return;
            foreach (Control c in root.Controls)
            {
                act(c);
                if (c.HasChildren) Walk(c, act);
            }
        }
    }

    /// <summary>圆角卡片: 自绘圆角矩形 + 细边框, 主题切换时自动跟着换色。</summary>
    public class CardPanel : Panel
    {
        private int radius = 10;

        public int Radius
        {
            get { return radius; }
            set { radius = value < 0 ? 0 : value; ApplyRegion(); Invalidate(); }
        }

        public CardPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            if (r.Width <= 1 || r.Height <= 1) return;
            using (var path = UiKit.RoundPath(r, radius))
            using (var fill = new SolidBrush(UiKit.CardBg))
            using (var pen = new Pen(UiKit.Border))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ApplyRegion();
        }

        private void ApplyRegion()
        {
            if (Width <= 0 || Height <= 0) return;
            try
            {
                using (var path = UiKit.RoundPath(new Rectangle(0, 0, Width, Height), radius))
                    Region = new Region(path);
            }
            catch { }
        }
    }

    /// <summary>
    /// 引擎选择卡片: 上面一行引擎名, 下面一行说明。选中时用主题色描边 + 浅色底。
    /// </summary>
    public class EngineTile : Panel
    {
        public string EngineId = "";
        private bool selected;
        private readonly Label lblName, lblDesc;

        public event EventHandler Picked;

        public EngineTile(string id, string title, string desc)
        {
            EngineId = id;
            Size = new Size(208, 62);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;

            lblName = new Label
            {
                Text = title, Location = new Point(14, 9), Size = new Size(180, 22),
                Font = UiKit.H3, Cursor = Cursors.Hand, BackColor = Color.Transparent
            };
            lblDesc = new Label
            {
                Text = desc, Location = new Point(14, 33), Size = new Size(184, 20),
                Font = UiKit.Small, ForeColor = UiKit.SubText, Cursor = Cursors.Hand, BackColor = Color.Transparent
            };
            Controls.Add(lblName);
            Controls.Add(lblDesc);
            foreach (var c in new Control[] { this, lblName, lblDesc })
                c.Click += (s, e) => { if (Picked != null) Picked(this, EventArgs.Empty); };
        }

        public bool Selected
        {
            get { return selected; }
            set
            {
                selected = value;
                lblName.ForeColor = value ? UiKit.Accent : UiKit.Text;
                Invalidate();
            }
        }

        public void RefreshTheme()
        {
            lblName.ForeColor = selected ? UiKit.Accent : UiKit.Text;
            lblDesc.ForeColor = UiKit.SubText;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            if (r.Width <= 1 || r.Height <= 1) return;
            using (var path = UiKit.RoundPath(r, 8))
            using (var fill = new SolidBrush(selected ? UiKit.AccentSoft : UiKit.CardBg))
            using (var pen = new Pen(selected ? UiKit.Accent : UiKit.Border, selected ? 2f : 1f))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            try
            {
                using (var path = UiKit.RoundPath(new Rectangle(0, 0, Width, Height), 8))
                    Region = new Region(path);
            }
            catch { }
        }
    }
}
