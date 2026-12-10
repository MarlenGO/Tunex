using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace Tunex
{
    // ---------------------------------------------------------------- Плитки «Оптимизации» с анимированными рисунками
    // Рисунки — код GDI+, без картинок. Анимация идёт одним общим таймером (20 кадров в секунду) и только у плиток,
    // которые видно на экране в активном окне: свёрнутое окно, трей, другая программа, другой раздел или прокрутка — ни одного кадра.
    static class TileAnim
    {
        static readonly List<HeroTile> tiles = new List<HeroTile>();
        static readonly Timer timer = new Timer();
        static readonly Stopwatch clock = Stopwatch.StartNew();
        static int frame;

        static TileAnim()
        {
            timer.Interval = 33;   // 30 кадров в секунду — вентилятор крутится плавно
            // Вентилятор — каждый кадр (30 в секунду), остальным рисункам хватает 15
            timer.Tick += delegate
            {
                frame++;
                foreach (HeroTile t in tiles.ToArray()) if ((t.Art == TileArt.Fan || frame % 2 == 0) && OnScreen(t)) t.DrawFrame();
            };
        }

        public static float Time { get { return (float)clock.Elapsed.TotalSeconds; } }

        public static void Add(HeroTile t) { if (!tiles.Contains(t)) tiles.Add(t); if (!timer.Enabled) timer.Start(); }
        public static void Remove(HeroTile t) { tiles.Remove(t); if (tiles.Count == 0) timer.Stop(); }

        static bool OnScreen(Control c)
        {
            if (!c.Visible || !c.IsHandleCreated) return false;
            Form f = c.FindForm();
            if (f == null || !f.Visible || f.WindowState == FormWindowState.Minimized) return false;
            if (Form.ActiveForm != f) return false;   // окно не в фокусе (например, идёт игра) — рисунки замирают
            Control page = c.Parent;
            while (page != null && !(page is Page)) page = page.Parent;
            if (page == null) return true;
            Rectangle view = page.RectangleToScreen(page.ClientRectangle);
            return view.IntersectsWith(c.RectangleToScreen(c.ClientRectangle));
        }
    }

    enum TileArt { Chip, Fan, Switches, Ram, Ports, Pulse }

    class HeroTile : BufferedControl
    {
        public readonly TileArt Art;
        public string Title, Badge, Chip, Stat, StatSub;
        public Color ChipColor;
        public List<bool> States = new List<bool>();   // для рисунков с переключателями и портами
        public readonly FlatButton Open;

        public HeroTile(TileArt art, string title, string button)
        {
            Art = art; Title = title;
            ChipColor = Theme.Green;
            Open = new FlatButton(button, false);
            Open.Height = Theme.S(40);
            Controls.Add(Open);
        }

        static int Pad { get { return Theme.S(18); } }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); TileAnim.Add(this); }
        protected override void OnHandleDestroyed(EventArgs e) { TileAnim.Remove(this); base.OnHandleDestroyed(e); }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (Open != null) Open.SetBounds(Pad, Height - Pad - Open.Height, Width - Pad * 2, Open.Height);
        }

        Rectangle ArtRect
        {
            get
            {
                int top = Theme.S(54);
                int bottom = (Open != null ? Open.Top : Height) - Theme.S(12) - (Stat != null ? Theme.S(46) : 0);
                return new Rectangle(0, top, Width, Math.Max(Theme.S(40), bottom - top));
            }
        }

        // Неподвижная часть плитки (карточка, подписи, крепление) рисуется один раз в картинку.
        // Кадр анимации собирается в отдельной картинке и выводится прямо в окно плитки, без WM_PAINT:
        // иначе страница с WS_EX_COMPOSITED перерисовывала бы под ней весь фон в каждом кадре
        Bitmap still; string stillKey;

        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); DropStill(); }
        void DropStill()
        {
            if (still != null) { still.Dispose(); still = null; }
        }
        protected override void Dispose(bool disposing) { if (disposing) DropStill(); base.Dispose(disposing); }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        string StillKey
        {
            get
            {
                string st = ""; foreach (bool b in States) st += b ? "1" : "0";
                return Title + "|" + Badge + "|" + Chip + "|" + ChipColor.ToArgb() + "|" + Stat + "|" + StatSub + "|" + Theme.Accent.ToArgb() + "|" + Theme.Dark + "|" + Theme.Bg.ToArgb() + "|" + st;
            }
        }

        bool EnsureStill()
        {
            if (Width < 2 || Height < 2) return false;
            string key = StillKey;
            if (still != null && key == stillKey) return true;
            DropStill();
            still = new Bitmap(Width, Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);   // без альфа-канала: иначе текст GDI выходит размытым
            using (Graphics sg = Graphics.FromImage(still))
            {
                using (SolidBrush b = new SolidBrush(Theme.Bg)) sg.FillRectangle(b, 0, 0, Width, Height);
                PaintStill(sg);
            }
            stillKey = key;
            return true;
        }

        // live = false — неподвижная основа рисунка (в картинку плитки), true — то, что движется (в каждом кадре)
        void RenderArt(Graphics g, Rectangle art, bool live)
        {
            Theme.Smooth(g);
            if (live) g.PixelOffsetMode = PixelOffsetMode.HighSpeed;
            g.SetClip(new Rectangle(1, art.Y, Width - 2, art.Height));
            RectangleF box = new RectangleF(art.X + Theme.Sf(40), art.Y + Theme.Sf(4), art.Width - Theme.Sf(80), art.Height - Theme.Sf(8));
            TileArtist.Draw(Art, g, box, TileAnim.Time, States, live);
            g.ResetClip();
        }

        static readonly BufferedGraphicsContext buffers = new BufferedGraphicsContext();

        public void DrawFrame()
        {
            if (still == null || stillKey != StillKey) { Invalidate(); return; }
            Rectangle art = ArtRect;
            if (art.Width < 2 || art.Height < 2) return;
            using (Graphics target = CreateGraphics())
            using (BufferedGraphics bg = buffers.Allocate(target, art))
            {
                Graphics g = bg.Graphics;
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(still, art, art, GraphicsUnit.Pixel);
                g.CompositingMode = CompositingMode.SourceOver;
                RenderArt(g, art, true);
                bg.Render();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (!EnsureStill()) return;
            Graphics g = e.Graphics;
            g.DrawImage(still, e.ClipRectangle, e.ClipRectangle, GraphicsUnit.Pixel);
            Rectangle art = ArtRect;
            if (e.ClipRectangle.IntersectsWith(art)) RenderArt(g, art, true);
            Labels(g, true);
        }

        // Неподвижная основа: карточка, рамки меток, крепление и основа рисунка (без текста)
        void PaintStill(Graphics g)
        {
            Theme.Smooth(g);
            RectangleF card = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Theme.PaintCard(g, card, Theme.CardRadius);
            Labels(g, false);
            Rail(g, ArtRect);
            RenderArt(g, ArtRect, false);
        }

        // Текст рисуется прямо в окно, а не в картинку: текст Windows (ClearType) в картинке выходит размытым
        void Labels(Graphics g, bool text)
        {
            if (text) Theme.DrawText(g, Title, Theme.FontCellTitle, Theme.Text, new Rectangle(Pad, Pad, Width - Pad * 2, Theme.S(24)), TextFormatFlags.EndEllipsis);
            int x = Width - Pad;
            if (Badge != null) x = DrawBox(g, Badge, Theme.Text, false, x, text) - Theme.S(6);
            if (Chip != null) DrawBox(g, Chip, ChipColor, true, x, text);
            if (Stat != null && text)
            {
                int sy = (Open != null ? Open.Top : Height) - Theme.S(12) - Theme.S(42);
                Theme.DrawText(g, StatSub ?? "", Theme.FontSmall, Theme.Text2, new Rectangle(Pad, sy, Width - Pad * 2, Theme.S(16)), TextFormatFlags.EndEllipsis);
                Theme.DrawText(g, Stat, Theme.FontBig, Theme.Text, new Rectangle(Pad - Theme.S(1), sy + Theme.S(14), Width - Pad * 2, Theme.S(30)), TextFormatFlags.EndEllipsis);
            }
        }

        // Метка в рамке («3 / 4») или цветная («Норма»); возвращает левый край
        int DrawBox(Graphics g, string text, Color c, bool tinted, int right, bool textPass)
        {
            Size s = Theme.Measure(text, Theme.FontSmallBold);
            Rectangle r = new Rectangle(right - s.Width - Theme.S(16), Pad - Theme.S(3), s.Width + Theme.S(16), Theme.S(26));
            if (textPass) { Theme.DrawText(g, text, Theme.FontSmallBold, c, r, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter); return r.X; }
            RectangleF rf = new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1);
            if (tinted) Theme.FillRound(g, Theme.Alpha(c, 34), rf, Theme.Sf(6));
            else { Theme.FillRound(g, Theme.Dark ? Theme.Field : Theme.CardInner, rf, Theme.Sf(6)); Theme.DrawRound(g, Theme.CardEdge, rf, Theme.Sf(6), 1f); }
            return r.X;
        }

        // Крепление: две трубки через всю плитку и скобы по краям, на них «висит» рисунок
        void Rail(Graphics g, Rectangle art)
        {
            float cy = art.Y + art.Height / 2f;
            Color tube = TileArtist.Dark ? Color.FromArgb(36, 38, 42) : Color.FromArgb(222, 225, 229);
            Color edge = TileArtist.Dark ? Color.FromArgb(48, 51, 56) : Color.FromArgb(206, 210, 215);
            float h = Theme.Sf(7);
            foreach (float dy in new float[] { -Theme.Sf(6), Theme.Sf(6) })
            {
                RectangleF r = new RectangleF(0, cy + dy - h / 2, Width, h);
                using (LinearGradientBrush b = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), Theme.Blend(tube, Color.White, 0.06f), tube, 90f))
                    g.FillRectangle(b, r);
                using (Pen p = new Pen(edge)) g.DrawLine(p, r.X, r.Bottom, r.Right, r.Bottom);
            }
            foreach (float bx in new float[] { Theme.Sf(26), Width - Theme.Sf(34) })
            {
                RectangleF br = new RectangleF(bx, cy - Theme.Sf(15), Theme.Sf(9), Theme.Sf(30));
                TileArtist.Metal(g, br, Theme.Sf(2.5f), 0.08f);
            }
        }
    }

    // Сетка плиток: три в ряд на широком окне, две — на узком
    class TileBoard : BufferedControl
    {
        readonly List<HeroTile> tiles = new List<HeroTile>();
        int lastWidth = -1;

        public HeroTile Add(HeroTile t) { tiles.Add(t); Controls.Add(t); Relayout(); return t; }

        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); if (Width != lastWidth) { lastWidth = Width; Relayout(); } }

        void Relayout()
        {
            if (Width <= 0) return;
            int gap = Theme.S(14);
            int cols = Width >= Theme.S(900) ? 3 : 2;
            int w = (Width - gap * (cols - 1)) / cols;
            int h = Theme.S(292);
            for (int i = 0; i < tiles.Count; i++)
            {
                int c = i % cols, r = i / cols;
                int x = c * (w + gap);
                tiles[i].SetBounds(x, r * (h + gap), c == cols - 1 ? Width - x : w, h);
            }
            int rows = (tiles.Count + cols - 1) / cols;
            int total = rows * h + Math.Max(0, rows - 1) * gap;
            if (Height != total) Height = total;
        }

        public void RefreshTiles() { foreach (HeroTile t in tiles) t.Invalidate(); }
    }


    // ---------------------------------------------------------------- Рисунки
    // Каждый рисунок в два слоя: основа (live = false) рисуется один раз, движущиеся детали (live = true) — в каждом кадре
    static class TileArtist
    {
        public static bool Dark { get { return Theme.Dark; } }
        static Color Body { get { return Color.FromArgb(32, 34, 37); } }
        static Color BodyLight { get { return Color.FromArgb(48, 51, 55); } }
        static Color Edge { get { return Color.FromArgb(64, 68, 73); } }
        static Color Deep { get { return Color.FromArgb(15, 16, 18); } }
        static Color Idle { get { return Color.FromArgb(60, 64, 69); } }
        static Color Glow { get { return Theme.Accent; } }

        public static void Draw(TileArt art, Graphics g, RectangleF box, float t, List<bool> states, bool live)
        {
            switch (art)
            {
                case TileArt.Chip: Chip(g, box, t, live); break;
                case TileArt.Fan: Fan(g, box, t, live); break;
                case TileArt.Switches: Switches(g, box, t, states, live); break;
                case TileArt.Ram: Ram(g, box, t, live); break;
                case TileArt.Ports: Ports(g, box, t, states, live); break;
                case TileArt.Pulse: Pulse(g, box, t, live); break;
            }
        }

        static float Wave(float t, float speed, float phase) { return 0.5f + 0.5f * (float)Math.Sin(t * speed + phase); }

        public static void Metal(Graphics g, RectangleF r, float rad, float shine)
        {
            using (GraphicsPath p = Theme.RoundPath(r, rad))
            {
                using (LinearGradientBrush b = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), Theme.Blend(BodyLight, Color.White, shine), Body, 90f))
                    g.FillPath(b, p);
                using (Pen pen = new Pen(Edge, 1f)) g.DrawPath(pen, p);
            }
        }

        static void Shadow(Graphics g, RectangleF r, float rad)
        {
            for (int i = 3; i >= 1; i--)
            {
                RectangleF s = new RectangleF(r.X - i * 1.5f, r.Y + i * 2.5f, r.Width + i * 3, r.Height + i * 2);
                Theme.FillRound(g, Color.FromArgb(Dark ? 34 : 14, 0, 0, 0), s, rad + i * 2);
            }
        }

        // Светящаяся линия: широкий полупрозрачный ореол и яркая середина
        static void GlowLine(Graphics g, PointF[] pts, Color c, float w, bool closed)
        {
            using (Pen p = new Pen(Theme.Alpha(c, 50 * c.A / 255), w * 4))
            {
                p.LineJoin = LineJoin.Round; p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                if (closed) g.DrawPolygon(p, pts); else g.DrawLines(p, pts);
            }
            using (Pen p = new Pen(c, w)) { p.LineJoin = LineJoin.Round; if (closed) g.DrawPolygon(p, pts); else g.DrawLines(p, pts); }
        }

        static void GlowDot(Graphics g, PointF c, float r, Color col)
        {
            using (SolidBrush b = new SolidBrush(Theme.Alpha(col, col.A / 4))) g.FillEllipse(b, c.X - r * 2.6f, c.Y - r * 2.6f, r * 5.2f, r * 5.2f);
            using (SolidBrush b = new SolidBrush(Theme.Alpha(col, col.A / 3))) g.FillEllipse(b, c.X - r * 1.6f, c.Y - r * 1.6f, r * 3.2f, r * 3.2f);
            using (SolidBrush b = new SolidBrush(col)) g.FillEllipse(b, c.X - r, c.Y - r, r * 2, r * 2);
        }

        // 1. Процессор в шестиграннике: пульсирующая кромка и бегущий блик по кристаллу
        static void Chip(Graphics g, RectangleF box, float t, bool live)
        {
            float R = Math.Min(box.Width, box.Height) * 0.5f;
            PointF c = new PointF(box.X + box.Width / 2, box.Y + box.Height / 2);
            PointF[] hex = new PointF[6], inner = new PointF[6];
            for (int i = 0; i < 6; i++)
            {
                double a = Math.PI / 180 * (-90 + 60 * i);
                hex[i] = new PointF(c.X + R * (float)Math.Cos(a), c.Y + R * (float)Math.Sin(a));
                inner[i] = new PointF(c.X + R * 0.84f * (float)Math.Cos(a), c.Y + R * 0.84f * (float)Math.Sin(a));
            }
            float q = R * 0.86f, d = q * 0.56f;
            RectangleF chip = new RectangleF(c.X - q / 2, c.Y - q / 2, q, q);
            RectangleF die = new RectangleF(c.X - d / 2, c.Y - d / 2, d, d);

            if (live)
            {
                GlowLine(g, hex, Theme.Alpha(Glow, (int)(140 + 115 * Wave(t, 2.2f, 0))), Theme.Sf(1.6f), true);
                float sweep = (t * 0.45f) % 1.6f - 0.3f;
                if (sweep > -0.25f && sweep < 1.3f)
                {
                    float sx = die.X + die.Width * sweep;
                    GraphicsState st = g.Save();
                    g.SetClip(die, CombineMode.Intersect);
                    using (GraphicsPath band = new GraphicsPath())
                    {
                        band.AddPolygon(new PointF[] { new PointF(sx, die.Y), new PointF(sx + d * 0.22f, die.Y), new PointF(sx - d * 0.1f, die.Bottom), new PointF(sx - d * 0.32f, die.Bottom) });
                        using (SolidBrush bb = new SolidBrush(Color.FromArgb(70, 255, 255, 255))) g.FillPath(bb, band);
                    }
                    g.Restore(st);
                }
                return;
            }

            using (GraphicsPath hp = new GraphicsPath())
            {
                hp.AddPolygon(hex);
                using (LinearGradientBrush b = new LinearGradientBrush(new RectangleF(c.X - R, c.Y - R - 1, R * 2, R * 2 + 2), Color.FromArgb(40, 43, 47), Deep, 90f))
                    g.FillPath(b, hp);
            }
            using (Pen p = new Pen(Theme.Alpha(Glow, 70), Theme.Sf(1f))) g.DrawPolygon(p, inner);
            int pins = 6;
            using (SolidBrush pb = new SolidBrush(Color.FromArgb(120, 125, 132)))
                for (int i = 0; i < pins; i++)
                {
                    float o = chip.X + q * (i + 0.75f) / (pins + 0.5f);
                    float len = q * 0.09f, wd = q * 0.045f;
                    g.FillRectangle(pb, o, chip.Y - len, wd, len);
                    g.FillRectangle(pb, o, chip.Bottom, wd, len);
                    float oy = chip.Y + q * (i + 0.75f) / (pins + 0.5f);
                    g.FillRectangle(pb, chip.X - len, oy, len, wd);
                    g.FillRectangle(pb, chip.Right, oy, len, wd);
                }
            Metal(g, chip, q * 0.08f, 0.04f);
            using (GraphicsPath dp = Theme.RoundPath(die, d * 0.08f))
            {
                using (LinearGradientBrush b = new LinearGradientBrush(new RectangleF(die.X, die.Y - 1, die.Width, die.Height + 2),
                    Theme.Blend(Glow, Color.Black, 0.25f), Theme.Blend(Glow, Color.Black, 0.6f), 90f))
                    g.FillPath(b, dp);
                using (Pen gp = new Pen(Color.FromArgb(40, 0, 0, 0), 1f))
                    for (int i = 1; i < 6; i++)
                    {
                        float o = d * i / 6f;
                        g.DrawLine(gp, die.X + o, die.Y, die.X + o, die.Bottom);
                        g.DrawLine(gp, die.X, die.Y + o, die.Right, die.Y + o);
                    }
                using (Pen ep = new Pen(Theme.Alpha(Glow, 200), 1f)) g.DrawPath(ep, dp);
            }
        }

        // 2. Вентилятор видеокарты: крутятся лопасти, по кольцу бежит зелёная «комета»
        static void Fan(Graphics g, RectangleF box, float t, bool live)
        {
            float R = Math.Min(box.Width, box.Height) * 0.52f;
            PointF c = new PointF(box.X + box.Width / 2, box.Y + box.Height / 2);
            float W = R * 0.78f, h = W * 0.3f;
            int ticks = 56;

            if (live)
            {
                // Горящие деления — только те, что за «кометой»
                float head = (t * 140f) % 360f;
                using (Pen p = new Pen(Glow, Theme.Sf(2f)))
                {
                    p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                    for (int i = 0; i < ticks; i++)
                    {
                        float ang = 360f * i / ticks;
                        float behind = (head - ang + 360f) % 360f;
                        if (behind >= 150f) continue;
                        p.Color = Theme.Blend(Idle, Glow, 1f - behind / 150f);
                        double a = Math.PI / 180 * ang;
                        float r0 = R * 0.84f, r1 = R * 0.94f;
                        g.DrawLine(p, c.X + r0 * (float)Math.Cos(a), c.Y + r0 * (float)Math.Sin(a), c.X + r1 * (float)Math.Cos(a), c.Y + r1 * (float)Math.Sin(a));
                    }
                }
                // Крыльчатка — готовые кадры (объём, блик, размытие движения), в каждом кадре только копируется
                Bitmap rotor = RotorFrame(W, h, (t * 170f) % 360f);
                g.DrawImage(rotor, (int)Math.Round(c.X - rotor.Width / 2f), (int)Math.Round(c.Y - rotor.Height / 2f), rotor.Width, rotor.Height);
                GlowDot(g, c, h * 0.26f, Theme.Alpha(Glow, (int)(170 + 85 * Wave(t, 3f, 0))));
                return;
            }

            RectangleF outer = new RectangleF(c.X - R, c.Y - R, R * 2, R * 2);
            using (LinearGradientBrush b = new LinearGradientBrush(new RectangleF(outer.X, outer.Y - 1, outer.Width, outer.Height + 2), Color.FromArgb(44, 47, 51), Color.FromArgb(22, 24, 27), 90f))
                g.FillEllipse(b, outer);
            using (Pen p = new Pen(Edge, 1f)) g.DrawEllipse(p, outer);
            using (Pen p = new Pen(Idle, Theme.Sf(2f)))
            {
                p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                for (int i = 0; i < ticks; i++)
                {
                    double a = Math.PI / 180 * (360f * i / ticks);
                    float r0 = R * 0.84f, r1 = R * 0.94f;
                    g.DrawLine(p, c.X + r0 * (float)Math.Cos(a), c.Y + r0 * (float)Math.Sin(a), c.X + r1 * (float)Math.Cos(a), c.Y + r1 * (float)Math.Sin(a));
                }
            }
            using (GraphicsPath wp = new GraphicsPath())
            {
                wp.AddEllipse(c.X - W, c.Y - W, W * 2, W * 2);
                using (PathGradientBrush pb = new PathGradientBrush(wp))
                {
                    pb.CenterColor = Theme.Blend(Deep, Glow, 0.12f);
                    pb.SurroundColors = new Color[] { Color.FromArgb(10, 11, 12) };
                    g.FillPath(pb, wp);
                }
            }
        }

        // ---- Крыльчатка: 7 лопастей, поэтому достаточно кадров на 1/7 оборота
        const int RotorFrames = 40;
        static Bitmap[] rotor; static int rotorSize; static Color rotorGlow;

        static Bitmap RotorFrame(float W, float hubR, float rot)
        {
            int size = (int)Math.Ceiling(W * 2) + 6;
            if (rotor == null || rotorSize != size || rotorGlow != Glow)
            {
                if (rotor != null) foreach (Bitmap b in rotor) b.Dispose();
                rotor = new Bitmap[RotorFrames]; rotorSize = size; rotorGlow = Glow;
                float period = 360f / 7;
                for (int i = 0; i < RotorFrames; i++)
                {
                    Bitmap b = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
                    using (Graphics g = Graphics.FromImage(b))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        PaintRotor(g, new PointF(size / 2f, size / 2f), W, hubR, period * i / RotorFrames);
                    }
                    rotor[i] = b;
                }
            }
            float per = 360f / 7, a = rot % per;
            return rotor[Math.Min(RotorFrames - 1, (int)(a / per * RotorFrames))];
        }

        static GraphicsPath BladePath(float W)
        {
            // Широкая изогнутая лопасть с саблевидным концом
            GraphicsPath p = new GraphicsPath();
            float r0 = W * 0.30f, r1 = W * 0.97f;
            p.AddBezier(new PointF(r0, -r0 * 0.42f), new PointF(r1 * 0.42f, -r1 * 0.46f), new PointF(r1 * 0.84f, -r1 * 0.40f), new PointF(r1, -r1 * 0.12f));
            p.AddBezier(new PointF(r1, -r1 * 0.12f), new PointF(r1 * 0.93f, r1 * 0.10f), new PointF(r1 * 0.50f, r1 * 0.14f), new PointF(r0, r0 * 0.46f));
            p.CloseFigure();
            return p;
        }

        static void PaintRotor(Graphics g, PointF c, float W, float hubR, float rot)
        {
            using (GraphicsPath blade = BladePath(W))
            {
                // Размытие движения: бледные следы позади лопастей
                for (int k = 3; k >= 1; k--)
                {
                    GraphicsState gs = g.Save();
                    g.TranslateTransform(c.X, c.Y);
                    g.RotateTransform(rot - k * 3.2f);
                    using (SolidBrush ghost = new SolidBrush(Color.FromArgb(26 - k * 5, 150, 158, 166)))
                        for (int i = 0; i < 7; i++) { g.FillPath(ghost, blade); g.RotateTransform(360f / 7); }
                    g.Restore(gs);
                }

                // Тень под лопастями
                GraphicsState s0 = g.Save();
                g.TranslateTransform(c.X + W * 0.025f, c.Y + W * 0.045f);
                g.RotateTransform(rot);
                using (SolidBrush sh = new SolidBrush(Color.FromArgb(90, 0, 0, 0)))
                    for (int i = 0; i < 7; i++) { g.FillPath(sh, blade); g.RotateTransform(360f / 7); }
                g.Restore(s0);

                // Лопасти: свет падает сверху — у каждой своя яркость по углу, плюс светлая передняя кромка
                GraphicsPath all = new GraphicsPath();
                for (int i = 0; i < 7; i++)
                {
                    float ang = rot + i * 360f / 7;
                    double mid = Math.PI / 180 * (ang - 4);
                    float lit = 0.5f - 0.5f * (float)Math.Sin(mid);      // 1 — лопасть вверху, 0 — внизу
                    GraphicsState st = g.Save();
                    g.TranslateTransform(c.X, c.Y);
                    g.RotateTransform(ang);
                    RectangleF bb = blade.GetBounds();
                    Color baseC = Theme.Blend(Color.FromArgb(40, 43, 47), Color.FromArgb(92, 98, 105), lit);
                    using (LinearGradientBrush lb = new LinearGradientBrush(new RectangleF(bb.X, bb.Y - 1, bb.Width, bb.Height + 2),
                        Theme.Blend(baseC, Color.White, 0.16f), Theme.Blend(baseC, Color.Black, 0.35f), 90f))
                        g.FillPath(lb, blade);
                    using (Pen edge = new Pen(Color.FromArgb((int)(60 + 90 * lit), 205, 212, 220), 1f)) g.DrawPath(edge, blade);
                    g.Restore(st);
                    using (GraphicsPath copy = (GraphicsPath)blade.Clone())
                    using (Matrix m = new Matrix())
                    {
                        m.Translate(c.X, c.Y); m.Rotate(ang);
                        copy.Transform(m);
                        all.AddPath(copy, false);
                    }
                }
                // Неподвижный блик сверху-слева поверх всех лопастей
                GraphicsState s1 = g.Save();
                g.SetClip(all, CombineMode.Intersect);
                using (GraphicsPath hl = new GraphicsPath())
                {
                    hl.AddEllipse(c.X - W * 1.3f, c.Y - W * 1.5f, W * 1.9f, W * 1.6f);
                    using (PathGradientBrush pb = new PathGradientBrush(hl))
                    {
                        pb.CenterColor = Color.FromArgb(46, 255, 255, 255);
                        pb.SurroundColors = new Color[] { Color.FromArgb(0, 255, 255, 255) };
                        g.FillPath(pb, hl);
                    }
                }
                g.Restore(s1);
                all.Dispose();
            }

            // Ступица: металл с бликом и кольцо цвета акцента
            RectangleF hub = new RectangleF(c.X - hubR, c.Y - hubR, hubR * 2, hubR * 2);
            using (SolidBrush sh = new SolidBrush(Color.FromArgb(110, 0, 0, 0))) g.FillEllipse(sh, hub.X - 1.5f, hub.Y + 1.5f, hub.Width + 3, hub.Height + 3);
            using (GraphicsPath hp = new GraphicsPath())
            {
                hp.AddEllipse(hub);
                using (PathGradientBrush pb = new PathGradientBrush(hp))
                {
                    pb.CenterPoint = new PointF(c.X - hubR * 0.35f, c.Y - hubR * 0.4f);
                    pb.CenterColor = Color.FromArgb(96, 102, 110);
                    pb.SurroundColors = new Color[] { Color.FromArgb(22, 24, 27) };
                    g.FillPath(pb, hp);
                }
            }
            using (Pen p = new Pen(Theme.Alpha(Glow, 190), Math.Max(1.2f, hubR * 0.12f))) g.DrawEllipse(p, hub.X + hubR * 0.08f, hub.Y + hubR * 0.08f, hub.Width - hubR * 0.16f, hub.Height - hubR * 0.16f);
            float ir = hubR * 0.52f;
            using (Pen p = new Pen(Color.FromArgb(70, 255, 255, 255), 1f)) g.DrawEllipse(p, c.X - ir, c.Y - ir, ir * 2, ir * 2);
        }

        // 3. Панель переключателей: каждый — настройка раздела; включённые светятся зелёным, остальные — красная лампочка
        static void Switches(Graphics g, RectangleF box, float t, List<bool> states, bool live)
        {
            int n = Math.Max(3, Math.Min(6, states.Count));
            float sw = Math.Min(box.Width / (n + 1.2f), box.Height * 0.52f), gap = sw * 0.16f;
            float sh = Math.Min(box.Height * 0.78f, sw * 1.75f);
            float pw = n * sw + (n - 1) * gap + sw * 0.4f, ph = sh + sw * 0.34f;
            RectangleF panel = new RectangleF(box.X + (box.Width - pw) / 2, box.Y + (box.Height - ph) / 2, pw, ph);
            if (!live)
            {
                Shadow(g, panel, Theme.Sf(6));
                Theme.FillRound(g, Color.FromArgb(22, 24, 26), panel, Theme.Sf(6));
                Theme.DrawRound(g, Edge, panel, Theme.Sf(6), 1f);
            }
            for (int i = 0; i < n; i++)
            {
                bool exists = i < states.Count, on = exists && states[i];
                RectangleF r = new RectangleF(panel.X + sw * 0.2f + i * (sw + gap), panel.Y + (ph - sh) / 2, sw, sh);
                float lr = sw * 0.17f;
                PointF lc = new PointF(r.X + sw / 2, r.Y + sh * 0.72f);
                if (live)
                {
                    // Лампочки «дышат»: красная у выключенных, зелёная риска у включённых
                    if (on) GlowDot(g, new PointF(r.X + sw / 2, r.Y + sh * 0.16f), Theme.Sf(1f), Theme.Alpha(Glow, (int)(110 + 90 * Wave(t, 2f, i))));
                    else if (exists)
                        using (Pen lp = new Pen(Theme.Alpha(Theme.Red, (int)(150 + 105 * Wave(t, 1.6f, i * 0.7f))), Theme.Sf(1.8f)))
                            g.DrawEllipse(lp, lc.X - lr, lc.Y - lr, lr * 2, lr * 2);
                    continue;
                }
                Color top = on ? Color.FromArgb(66, 70, 75) : Color.FromArgb(50, 53, 57);
                Color bottom = on ? Color.FromArgb(44, 47, 51) : Color.FromArgb(30, 32, 35);
                using (GraphicsPath p = Theme.RoundPath(r, Theme.Sf(4)))
                {
                    using (LinearGradientBrush b = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), top, bottom, 90f)) g.FillPath(b, p);
                    using (Pen pen = new Pen(on ? Theme.Alpha(Glow, 120) : Edge, 1f)) g.DrawPath(pen, p);
                }
                float lw = sw * 0.32f;
                using (Pen lp = new Pen(on ? Glow : Color.FromArgb(90, 95, 100), Theme.Sf(2f)))
                {
                    lp.StartCap = LineCap.Round; lp.EndCap = LineCap.Round;
                    g.DrawLine(lp, r.X + (sw - lw) / 2, r.Y + sh * 0.16f, r.X + (sw + lw) / 2, r.Y + sh * 0.16f);
                }
                Color led = !exists ? Color.FromArgb(80, 84, 90) : on ? Color.FromArgb(120, 126, 132) : Theme.Alpha(Theme.Red, 90);
                using (Pen lp = new Pen(led, Theme.Sf(1.8f))) g.DrawEllipse(lp, lc.X - lr, lc.Y - lr, lr * 2, lr * 2);
            }
        }

        // 4. Планка памяти: чипы, золотые контакты и бегущие зелёные полосы подсветки
        static void Ram(Graphics g, RectangleF box, float t, bool live)
        {
            float w = Math.Min(box.Width, box.Height * 2.4f), h = w * 0.36f;
            RectangleF stick = new RectangleF(box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2 - h * 0.05f, w, h);
            if (live)
            {
                for (int i = 0; i < 3; i++)
                {
                    float bx = stick.X + w * (0.6f + i * 0.12f), bw = w * 0.05f;
                    PointF[] band = { new PointF(bx + bw * 1.6f, stick.Y + h * 0.18f), new PointF(bx + bw * 2.6f, stick.Y + h * 0.18f),
                                      new PointF(bx + bw, stick.Bottom - h * 0.18f), new PointF(bx, stick.Bottom - h * 0.18f) };
                    float k = Wave(t, 3f, -i * 0.9f);
                    using (Pen gp = new Pen(Theme.Alpha(Glow, (int)(45 * k)), Theme.Sf(6))) { gp.LineJoin = LineJoin.Round; g.DrawPolygon(gp, band); }
                    using (SolidBrush b = new SolidBrush(Theme.Blend(Theme.Blend(Glow, Color.Black, 0.45f), Glow, k))) g.FillPolygon(b, band);
                }
                return;
            }
            Shadow(g, stick, Theme.Sf(4));
            float ch = h * 0.12f;
            RectangleF pins = new RectangleF(stick.X + w * 0.03f, stick.Bottom - ch * 0.4f, w * 0.94f, ch);
            int count = 34;
            using (SolidBrush gold = new SolidBrush(Color.FromArgb(186, 150, 72)))
                for (int i = 0; i < count; i++)
                {
                    if (i == count * 3 / 5) continue;   // вырез
                    float px = pins.X + pins.Width * i / count;
                    g.FillRectangle(gold, px, pins.Y, pins.Width / count * 0.62f, pins.Height);
                }
            Metal(g, stick, Theme.Sf(4), 0.05f);
            using (Pen fin = new Pen(Color.FromArgb(30, 255, 255, 255), 1f))
                for (int i = 1; i < 18; i++)
                {
                    float fx = stick.X + w * 0.04f + w * 0.5f * i / 18f;
                    g.DrawLine(fin, fx, stick.Y + h * 0.18f, fx, stick.Bottom - h * 0.18f);
                }
        }

        // 5. Сетевой коммутатор: порты с мигающими лампочками и бегущая волна по решётке
        static void Ports(Graphics g, RectangleF box, float t, List<bool> states, bool live)
        {
            float w = Math.Min(box.Width, box.Height * 2.3f), h = w * 0.42f;
            RectangleF dev = new RectangleF(box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h);
            RectangleF grill = new RectangleF(dev.X + w * 0.04f, dev.Y + h * 0.1f, w * 0.92f, h * 0.36f);
            int lines = (int)(grill.Width / Theme.Sf(3.2f));
            int n = 5;
            float pw = w * 0.13f, gap = (w * 0.92f - n * pw) / (n - 1);
            float py = dev.Y + h * 0.56f, ph = h * 0.34f;
            float lw = pw * 0.18f, lh = ph * 0.12f;

            if (live)
            {
                // Волна по решётке — перерисовываются только полоски рядом с ней
                float wave = ((t * 0.32f) % 1.5f - 0.25f) * grill.Width;
                using (Pen p = new Pen(Idle, 1.2f))
                    for (int i = 0; i < lines; i++)
                    {
                        float lx = grill.X + grill.Width * (i + 0.5f) / lines;
                        float dd = Math.Abs(lx - (grill.X + wave)) / (grill.Width * 0.12f);
                        if (dd >= 1) continue;
                        float k = (1 - dd) * (1 - dd);
                        float lh2 = grill.Height * (0.55f + 0.35f * k);
                        p.Color = Theme.Blend(Idle, Glow, k);
                        g.DrawLine(p, lx, grill.Y + (grill.Height - lh2) / 2, lx, grill.Y + (grill.Height + lh2) / 2);
                    }
                int lit = 0; foreach (bool b in states) if (b) lit++;
                for (int i = 0; i < n; i++)
                {
                    RectangleF port = new RectangleF(dev.X + w * 0.04f + i * (pw + gap), py, pw, ph);
                    if (i >= lit + 1) continue;
                    // Лампочки мигают, как при передаче данных: левая — янтарная, правая — зелёная
                    int seed = (int)(t * (6 + i)) * 31 + i * 17;
                    bool blink = ((seed * 1103515245 + 12345) & 0x40000) != 0;
                    using (SolidBrush a = new SolidBrush(Color.FromArgb(blink ? 255 : 140, 255, 176, 58)))
                        g.FillRectangle(a, port.X + pw * 0.08f, port.Y + ph * 0.1f, lw, lh);
                    using (SolidBrush gr = new SolidBrush(Theme.Alpha(Glow, 230)))
                        g.FillRectangle(gr, port.Right - pw * 0.08f - lw, port.Y + ph * 0.1f, lw, lh);
                }
                return;
            }

            foreach (float ex in new float[] { dev.X + w * 0.1f, dev.Right - w * 0.18f })
                Metal(g, new RectangleF(ex, dev.Y - h * 0.16f, w * 0.08f, h * 0.24f), Theme.Sf(2), 0.04f);
            Shadow(g, dev, Theme.Sf(5));
            Metal(g, dev, Theme.Sf(5), 0.05f);
            Theme.FillRound(g, Color.FromArgb(22, 24, 26), grill, Theme.Sf(3));
            using (Pen p = new Pen(Idle, 1.2f))
                for (int i = 0; i < lines; i++)
                {
                    float lx = grill.X + grill.Width * (i + 0.5f) / lines, lh2 = grill.Height * 0.55f;
                    g.DrawLine(p, lx, grill.Y + (grill.Height - lh2) / 2, lx, grill.Y + (grill.Height + lh2) / 2);
                }
            for (int i = 0; i < n; i++)
            {
                RectangleF port = new RectangleF(dev.X + w * 0.04f + i * (pw + gap), py, pw, ph);
                Theme.FillRound(g, Color.FromArgb(10, 11, 12), port, Theme.Sf(2));
                using (Pen p = new Pen(Color.FromArgb(70, 74, 80), 1f)) g.DrawRectangle(p, port.X, port.Y, port.Width, port.Height);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(34, 36, 40)))
                    g.FillRectangle(b, port.X + pw * 0.3f, port.Bottom - ph * 0.28f, pw * 0.4f, ph * 0.22f);
                using (SolidBrush b = new SolidBrush(Color.FromArgb(70, 74, 80)))
                {
                    g.FillRectangle(b, port.X + pw * 0.08f, port.Y + ph * 0.1f, lw, lh);
                    g.FillRectangle(b, port.Right - pw * 0.08f - lw, port.Y + ph * 0.1f, lw, lh);
                }
            }
        }

        // 6. Монитор с бегущей кардиограммой
        static void Pulse(Graphics g, RectangleF box, float t, bool live)
        {
            float w = Math.Min(box.Width * 0.9f, box.Height * 1.55f), h = w * 0.66f;
            RectangleF mon = new RectangleF(box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h);
            RectangleF scr = new RectangleF(mon.X + w * 0.12f, mon.Y + h * 0.14f, w * 0.76f, h * 0.72f);
            if (live)
            {
                int n = 64;
                PointF[] pts = new PointF[n];
                float mid = scr.Y + scr.Height * 0.55f, amp = scr.Height * 0.36f;
                for (int i = 0; i < n; i++)
                {
                    float fx = i / (float)(n - 1);
                    float u = fx * 2.2f + t * 0.55f;
                    u -= (float)Math.Floor(u);
                    float y = 0.03f * (float)Math.Sin(u * 40 + i);
                    if (u > 0.40f && u < 0.44f) y += -0.18f * (float)Math.Sin((u - 0.40f) / 0.04f * Math.PI);
                    else if (u > 0.47f && u < 0.50f) y += 0.25f * ((u - 0.47f) / 0.03f);
                    else if (u >= 0.50f && u < 0.53f) y += 0.25f - 1.25f * ((u - 0.50f) / 0.03f);
                    else if (u >= 0.53f && u < 0.56f) y += -1f + 1.3f * ((u - 0.53f) / 0.03f);
                    else if (u >= 0.56f && u < 0.58f) y += 0.3f - 0.3f * ((u - 0.56f) / 0.02f);
                    else if (u > 0.66f && u < 0.74f) y += -0.22f * (float)Math.Sin((u - 0.66f) / 0.08f * Math.PI);
                    pts[i] = new PointF(scr.X + scr.Width * (0.04f + 0.92f * fx), mid + y * amp);
                }
                GlowLine(g, pts, Glow, Theme.Sf(1.5f), false);
                return;
            }
            Shadow(g, mon, Theme.Sf(10));
            Metal(g, mon, Theme.Sf(10), 0.05f);
            foreach (PointF s in new PointF[] { new PointF(mon.X + w * 0.06f, mon.Y + h * 0.09f), new PointF(mon.Right - w * 0.06f, mon.Y + h * 0.09f),
                                                new PointF(mon.X + w * 0.06f, mon.Bottom - h * 0.09f), new PointF(mon.Right - w * 0.06f, mon.Bottom - h * 0.09f) })
                using (SolidBrush b = new SolidBrush(Color.FromArgb(70, 74, 80))) g.FillEllipse(b, s.X - Theme.Sf(2.5f), s.Y - Theme.Sf(2.5f), Theme.Sf(5), Theme.Sf(5));
            Theme.FillRound(g, Color.FromArgb(8, 10, 10), scr, Theme.Sf(6));
            using (Pen p = new Pen(Color.FromArgb(52, 56, 60), 1f)) using (GraphicsPath sp = Theme.RoundPath(scr, Theme.Sf(6))) g.DrawPath(p, sp);
            using (Pen grid = new Pen(Theme.Alpha(Glow, 14), 1f))
            {
                for (int i = 1; i < 8; i++) g.DrawLine(grid, scr.X + scr.Width * i / 8, scr.Y, scr.X + scr.Width * i / 8, scr.Bottom);
                for (int i = 1; i < 5; i++) g.DrawLine(grid, scr.X, scr.Y + scr.Height * i / 5, scr.Right, scr.Y + scr.Height * i / 5);
            }
        }
    }
}
