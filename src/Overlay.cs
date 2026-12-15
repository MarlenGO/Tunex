using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Tunex
{
    // ---------------------------------------------------------------- Оверлей: маленькое окошко поверх игр — скорость интернета и ОЗУ
    // Нагрузка: выключен — ничего (нет окна, нет таймера, клавиша не зарегистрирована);
    // включён, но скрыт — только зарегистрированная клавиша; показан — один таймер раз в секунду.
    static class Overlay
    {
        // Горячие клавиши на выбор: Ctrl + Shift + F9 и F10 уже заняты замером FPS и разбором лагов
        public static readonly string[] KeyNames = { "Ctrl + Shift + F8", "Ctrl + Shift + F7", "Ctrl + Shift + F11", "Ctrl + Shift + F12", "Ctrl + Shift + O", "Alt + Shift + O" };
        static readonly uint[] KeyMods = { 0x6, 0x6, 0x6, 0x6, 0x6, 0x5 };      // 0x1 Alt, 0x2 Ctrl, 0x4 Shift
        static readonly uint[] KeyCodes = { 0x77, 0x76, 0x7A, 0x7B, 0x4F, 0x4F };
        public static readonly string[] CornerNames = { "Слева сверху", "Справа сверху", "Слева снизу", "Справа снизу" };

        static OverlayForm form;   // создаётся при первом показе и дальше переиспользуется

        public static int KeyIndex(string name) { int i = Array.IndexOf(KeyNames, name); return i < 0 ? 0 : i; }
        public static uint Mods(string name) { return KeyMods[KeyIndex(name)] | 0x4000; }   // 0x4000 — без автоповтора
        public static uint Vk(string name) { return KeyCodes[KeyIndex(name)]; }

        public static bool Visible { get { return form != null && form.Visible; } }
        public static bool Running { get { return form != null && form.TimerOn; } }
        public static bool Created { get { return form != null; } }

        public static void Toggle()
        {
            if (!App.Manager.State.OverlayOn) return;
            if (Visible) Hide(); else Show();
        }

        public static void Show()
        {
            if (form == null) form = new OverlayForm();
            form.ShowOverlay();
        }

        public static void Hide() { if (form != null) form.HideOverlay(); }

        // Настройки поменялись: положение и прозрачность — сразу; выключили — окно закрыть и освободить
        public static void Apply()
        {
            if (!App.Manager.State.OverlayOn)
            {
                if (form != null) { form.HideOverlay(); form.Dispose(); form = null; }
                return;
            }
            if (form != null && form.Visible) form.ShowOverlay();
        }

        public static int FormHeight { get { return form != null ? form.Height : 0; } }

        // Поставить окно в угол экрана, где сейчас игра (окно на переднем плане), иначе основного экрана.
        // Общее для оверлея сети/ОЗУ и оверлея чата; shift — сдвиг от угла, чтобы окна в одном углу не накрывали друг друга
        public static void Place(Form f, int corner, int shift)
        {
            Screen scr = Screen.PrimaryScreen;
            try { IntPtr fg = GetForegroundWindow(); if (fg != IntPtr.Zero) scr = Screen.FromHandle(fg); } catch { }
            Rectangle wa = scr.Bounds;
            int m = Theme.S(16);
            int c = Math.Max(0, Math.Min(3, corner));
            int x = c % 2 == 0 ? wa.Left + m : wa.Right - f.Width - m;
            int y = c < 2 ? wa.Top + m + shift : wa.Bottom - f.Height - m - Theme.S(40) - shift;
            f.Location = new Point(x, y);
        }

        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();

        // ---- Расчёты (вынесены сюда, чтобы их проверяла самопроверка)

        // Скорость в битах в секунду по двум замерам счётчика байтов
        public static double BitsPerSec(long before, long after, double seconds)
        {
            if (seconds <= 0 || after < before) return 0;   // счётчик сбросился (переподключение) — пропускаем секунду
            return (after - before) * 8.0 / seconds;
        }

        // 850 Кбит/с, 12,4 Мбит/с, 140 Мбит/с, 1,2 Гбит/с
        public static string Rate(double bps)
        {
            CultureInfo ru = CultureInfo.GetCultureInfo("ru-RU");
            if (bps < 1000) return "0 Кбит/с";
            if (bps < 1e6) return Math.Round(bps / 1e3).ToString(ru) + " Кбит/с";
            if (bps < 1e9) { double m = bps / 1e6; return (m < 100 ? m.ToString("0.0", ru) : Math.Round(m).ToString(ru)) + " Мбит/с"; }
            return (bps / 1e9).ToString("0.0", ru) + " Гбит/с";
        }

        // Занято / всего ГБ и процент
        public static string Ram(ulong total, ulong avail, out float pct)
        {
            if (total == 0) { pct = 0; return "—"; }
            ulong used = total - Math.Min(avail, total);
            pct = used * 100f / total;
            CultureInfo ru = CultureInfo.GetCultureInfo("ru-RU");
            return (used / 1073741824.0).ToString("0.0", ru) + " / " + Math.Round(total / 1073741824.0).ToString(ru) + " ГБ";
        }

        // Виртуальные адаптеры (WSL, Hyper-V, виртуальные машины, VPN) повторяют трафик настоящего — не считаем их
        public static bool Counted(NetworkInterface n)
        {
            if (n.OperationalStatus != OperationalStatus.Up) return false;
            NetworkInterfaceType t = n.NetworkInterfaceType;
            if (t == NetworkInterfaceType.Loopback || t == NetworkInterfaceType.Tunnel || t == NetworkInterfaceType.Unknown) return false;
            string d = (n.Description + " " + n.Name).ToLowerInvariant();
            foreach (string v in new[] { "virtual", "hyper-v", "vethernet", "vmware", "virtualbox", "wsl", "loopback", "tap-", "wireguard", "wintun", "vpn", "bluetooth" })
                if (d.Contains(v)) return false;
            return true;
        }
    }

    class OverlayForm : Form
    {
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        NetworkInterface[] nics = new NetworkInterface[0];
        DateTime nicsAt = DateTime.MinValue;
        long lastRx = -1, lastTx = -1;
        DateTime lastAt;
        double down, up;
        ulong ramTotal, ramAvail;
        readonly Native.MEMORYSTATUSEX mem = new Native.MEMORYSTATUSEX();

        // Speedtest — только по кнопке
        bool testing, hoverBtn;
        string testText = "Скорость не замерялась", testStage;
        Color testColor;
        int dots;

        public bool TimerOn { get { return timer.Enabled; } }

        public OverlayForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            BackColor = Theme.Bg;
            Size = new Size(Theme.S(270), Theme.S(168));
            testColor = Theme.Text3;
            timer.Interval = 1000;
            timer.Tick += delegate { Sample(); if (testing) dots = (dots + 1) % 4; Invalidate(); };
        }

        // Не забирать фокус у игры, не появляться в Alt + Tab
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x80 | 0x8;   // WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW, WS_EX_TOPMOST
                return cp;
            }
        }
        const int WM_MOUSEACTIVATE = 0x21, MA_NOACTIVATE = 3;
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_MOUSEACTIVATE) { m.Result = (IntPtr)MA_NOACTIVATE; return; }   // клик по кнопке не уводит фокус из игры
            base.WndProc(ref m);
        }

        public void ShowOverlay()
        {
            AppState s = App.Manager.State;
            Opacity = Math.Max(60, Math.Min(100, s.OverlayOpacity)) / 100.0;
            Overlay.Place(this, s.OverlayCorner, 0);
            lastRx = -1; down = up = 0;
            Sample();
            if (!Visible) Show();
            TopMost = true;
            timer.Start();
            Invalidate();
        }

        public void HideOverlay()
        {
            timer.Stop();
            Hide();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }

        void Sample()
        {
            // Список адаптеров — раз в 10 секунд (подключили кабель, сменили Wi-Fi), счётчики — каждую секунду
            DateTime now = DateTime.Now;
            if ((now - nicsAt).TotalSeconds >= 10)
            {
                List<NetworkInterface> l = new List<NetworkInterface>();
                try { foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces()) if (Overlay.Counted(n)) l.Add(n); } catch { }
                if (l.Count != nics.Length) lastRx = -1;   // набор адаптеров сменился — начать счёт заново
                nics = l.ToArray(); nicsAt = now;
            }
            long rx = 0, tx = 0;
            for (int i = 0; i < nics.Length; i++)
            {
                try { IPv4InterfaceStatistics st = nics[i].GetIPv4Statistics(); rx += st.BytesReceived; tx += st.BytesSent; } catch { }
            }
            if (lastRx >= 0)
            {
                double sec = (now - lastAt).TotalSeconds;
                down = Overlay.BitsPerSec(lastRx, rx, sec);
                up = Overlay.BitsPerSec(lastTx, tx, sec);
            }
            lastRx = rx; lastTx = tx; lastAt = now;

            if (Native.GlobalMemoryStatusEx(mem)) { ramTotal = mem.ullTotalPhys; ramAvail = mem.ullAvailPhys; }
        }

        Rectangle ButtonRect { get { int h = Theme.S(30); return new Rectangle(Theme.S(14), Height - Theme.S(14) - h, Theme.S(104), h); } }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool h = ButtonRect.Contains(e.Location) && !testing;
            if (h != hoverBtn) { hoverBtn = h; Cursor = h ? Cursors.Hand : Cursors.Default; Invalidate(); }
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (hoverBtn) { hoverBtn = false; Invalidate(); } }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left || testing || !ButtonRect.Contains(e.Location)) return;
            testing = true; testStage = "Пинг"; hoverBtn = false; Cursor = Cursors.Default;
            Invalidate();
            ThreadPool.QueueUserWorkItem(delegate
            {
                LoadResult r;
                try
                {
                    r = LoadTest.Run(delegate(string stage)
                    {
                        string st = stage.StartsWith("Скачиваю") ? "Загрузка" : stage.StartsWith("Отправляю") ? "Отдача" : "Пинг";
                        try { BeginInvoke(new Action(delegate { testStage = st; })); } catch { }
                    });
                }
                catch (Exception ex) { r = new LoadResult(); r.Error = ex.Message; }
                try { BeginInvoke(new Action(delegate { Finish(r); })); } catch { }
            });
        }

        void Finish(LoadResult r)
        {
            testing = false;
            if (r.Error != null || r.Idle == null) { testText = "Не получилось: нет связи с сервером проверки"; testColor = Theme.Orange; }
            else
            {
                string d = r.Down != null && r.Down.Mbps > 0 ? Overlay.Rate(r.Down.Mbps * 1e6) : "—";
                string u = r.Up != null && r.Up.Mbps > 0 ? Overlay.Rate(r.Up.Mbps * 1e6) : "—";
                testText = "↓ " + d + "   ↑ " + u + "   пинг " + NetPing.Ms(r.Idle.Median);
                testColor = Theme.Text;
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Theme.Smooth(g);
            Theme.PaintBackdrop(g, this, ClientRectangle);
            RectangleF card = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Theme.PaintCard(g, card, Theme.CardRadius);
            int p = Theme.S(14), w = Width - p * 2;

            // Интернет
            int y = p;
            Theme.DrawText(g, "Интернет", Theme.FontSmall, Theme.Text2, new Rectangle(p, y, w, Theme.S(18)), TextFormatFlags.VerticalCenter);
            y += Theme.S(20);
            int half = w / 2;
            Theme.DrawText(g, "↓ " + Overlay.Rate(down), Theme.FontBodyBold, Theme.Accent, new Rectangle(p, y, half, Theme.S(22)), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            Theme.DrawText(g, "↑ " + Overlay.Rate(up), Theme.FontBodyBold, Theme.Text, new Rectangle(p + half, y, half, Theme.S(22)), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

            // Память
            y += Theme.S(28);
            float pct;
            string ram = Overlay.Ram(ramTotal, ramAvail, out pct);
            Theme.DrawText(g, "ОЗУ", Theme.FontSmall, Theme.Text2, new Rectangle(p, y, Theme.S(40), Theme.S(18)), TextFormatFlags.VerticalCenter);
            Theme.DrawText(g, ram + " · " + App.Pct(pct), Theme.FontSmallBold, Theme.Text, new Rectangle(p + Theme.S(40), y, w - Theme.S(40), Theme.S(18)), TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
            y += Theme.S(22);
            RectangleF bar = new RectangleF(p, y, w, Theme.S(5));
            Theme.FillRound(g, Theme.CardInner, bar, bar.Height / 2);
            Color rc = pct >= 90 ? Theme.Red : pct >= 80 ? Theme.Orange : Theme.Accent;
            if (pct > 1) Theme.FillRound(g, rc, new RectangleF(bar.X, bar.Y, bar.Width * Math.Min(1f, pct / 100f), bar.Height), bar.Height / 2);

            // Speedtest: кнопка и результат рядом
            Rectangle br = ButtonRect;
            Theme.FillRound(g, testing ? Theme.CardInner : hoverBtn ? Theme.Blend(Theme.Accent, Color.White, 0.12f) : Theme.Accent, br, br.Height / 2f);
            Theme.DrawText(g, testing ? testStage + new string('.', dots) : "Speedtest", Theme.FontSmallBold, testing ? Theme.Text2 : Theme.OnAccent, br, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            Rectangle tr = new Rectangle(br.Right + Theme.S(10), br.Y - Theme.S(6), Width - br.Right - Theme.S(10) - p, br.Height + Theme.S(12));
            Theme.DrawText(g, testing ? "Около 20 секунд, интернет будет занят" : testText, Theme.FontSmall, testing ? Theme.Text3 : testColor, tr,
                TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis);
        }
    }
}
