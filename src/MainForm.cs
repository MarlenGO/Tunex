using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading;
using System.Windows.Forms;

namespace Tunex
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Theme.Init();
            SysInfo.InitFast();
            Catalog.Build();
            string[] args = Environment.GetCommandLineArgs();
            if (args.Length >= 3 && args[1] == "--selftest") { SelfTest.Run(args[2]); return; }
            Updater.CleanupOld();
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e)
            {
                if (App.Form != null) App.Error("Ошибка: " + e.Exception.Message);
            };
            // Одна копия: Tunex мог остаться в трее. Своя папка состояния (TUNEX_STATE_DIR) — для проверок, там можно несколько
            System.Threading.Mutex one = null;
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TUNEX_STATE_DIR")))
            {
                bool mine;
                one = new System.Threading.Mutex(true, "Local\\Tunex.SingleInstance", out mine);
                // Перезапуск от администратора: старая копия ещё закрывается — подождать её
                if (!mine) { try { mine = one.WaitOne(4000); } catch (System.Threading.AbandonedMutexException) { mine = true; } }
                if (!mine) { MainForm.PostMessage((IntPtr)0xFFFF, MainForm.ShowMessage, IntPtr.Zero, IntPtr.Zero); return; }
            }
            Application.Run(new MainForm());
            GC.KeepAlive(one);
        }
    }

    // ---------------------------------------------------------------- Кнопка «Бэкап · сегодня 14:32» в заголовке окна
    class BackupButton : BufferedControl
    {
        string label = "Бэкап";
        bool hover;

        public BackupButton() { Cursor = Cursors.Hand; Fit(); }

        public void SetTime(BackupFile b)
        {
            label = b == null ? "Бэкап" : "Бэкап · " + Backups.Short(b.When);
            Fit(); Invalidate();
        }

        void Fit() { Size = new Size(Theme.S(42) + Theme.Measure(label, Theme.FontSmallBold).Width, Theme.S(28)); }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Theme.Smooth(g);
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            // gw-pill: маленькая круглая кнопка с серой заливкой
            Theme.FillRound(g, hover ? Theme.CardHover : Theme.CardInner, r, r.Height / 2);
            Theme.Glyph(g, Icons.Save, Theme.FontIconSmall, Theme.Accent, new Rectangle(Theme.S(10), 0, Theme.S(18), Height));
            Theme.DrawText(g, label, Theme.FontSmallBold, Theme.Text, new Rectangle(Theme.S(32), 0, Width - Theme.S(38), Height), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    // ---------------------------------------------------------------- Заголовок окна
    class TitleBar : BufferedControl
    {
        readonly Form form;
        int hoverBtn = -1;
        public Pill AdminPill;
        public BackupButton Backup;

        public TitleBar(Form f)
        {
            form = f; Height = Theme.S(52);
            Backup = new BackupButton();
            Backup.Click += delegate { App.Form.Navigate("backup"); };
            Controls.Add(Backup);
            AdminPill = new Pill(SysInfo.IsAdmin ? "Администратор" : "Без прав администратора", SysInfo.IsAdmin ? Theme.Green : Theme.Orange);
            if (!SysInfo.IsAdmin) { AdminPill.Cursor = Cursors.Hand; AdminPill.Click += delegate { App.Form.RestartAsAdmin(); }; }
            Controls.Add(AdminPill);
        }

        // Маленькие кнопки окна: 28×24, с промежутком
        int BtnW { get { return Theme.S(28); } }
        int BtnGap { get { return Theme.S(6); } }
        Rectangle Btn(int i)
        {
            int h = Theme.S(24), right = Width - Theme.S(10);
            return new Rectangle(right - (BtnW + BtnGap) * (3 - i) + BtnGap, (Height - h) / 2, BtnW, h);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (AdminPill != null) AdminPill.Location = new Point(Btn(0).Left - AdminPill.Width - Theme.S(12), (Height - AdminPill.Height) / 2);
            if (Backup != null && AdminPill != null) Backup.Location = new Point(AdminPill.Left - Backup.Width - Theme.S(10), (Height - Backup.Height) / 2);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = -1;
            for (int i = 0; i < 3; i++) if (Btn(i).Contains(e.Location)) h = i;
            if (h != hoverBtn) { hoverBtn = h; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hoverBtn = -1; Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            for (int i = 0; i < 3; i++) if (Btn(i).Contains(e.Location)) return;
            if (e.Clicks == 2) { ToggleMax(); return; }
            Native.ReleaseCapture();
            Native.SendMessage(form.Handle, Native.WM_NCLBUTTONDOWN, (IntPtr)Native.HTCAPTION, IntPtr.Zero);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            if (Btn(0).Contains(e.Location)) form.WindowState = FormWindowState.Minimized;
            else if (Btn(1).Contains(e.Location)) ToggleMax();
            else if (Btn(2).Contains(e.Location)) form.Close();
        }

        void ToggleMax()
        {
            ((MainForm)form).ToggleMaximize();
        }

        protected override void OnPaintBackground(PaintEventArgs e) { Theme.PaintChrome(e.Graphics, ClientRectangle); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Theme.Smooth(g);
            // Логотип — тот же рисунок, что и в app.ico, и название заглавными буквами
            int x = Theme.S(24), ls = Theme.S(22);
            Logo.Draw(g, new RectangleF(x, (Height - ls) / 2f, ls, ls));
            Theme.Smooth(g);
            Theme.DrawText(g, "TUNEX", Theme.FontLogo, Theme.Text, new Rectangle(x + ls + Theme.S(10), 0, Theme.S(200), Height), TextFormatFlags.VerticalCenter);

            string[] glyphs = { Icons.Min, form.WindowState == FormWindowState.Maximized ? Icons.Restore : Icons.Max, Icons.Close };
            for (int i = 0; i < 3; i++)
            {
                Rectangle r = Btn(i);
                if (i == hoverBtn) Theme.FillRound(g, i == 2 ? Theme.Red : Theme.CardInner, new RectangleF(r.X, r.Y, r.Width, r.Height), r.Height / 2f);
                Theme.Glyph(g, glyphs[i], Theme.FontIconTiny, i == hoverBtn ? (i == 2 ? Color.White : Theme.Text) : Theme.Text2, r);
            }
        }
    }

    // ---------------------------------------------------------------- Разделы меню, внутри которых вкладки
    static class Nav
    {
        public class Group
        {
            public string Key, Title, Last; public string[] Pages, Labels;
            public Group(string key, string title, string[] pages, string[] labels) { Key = key; Title = title; Pages = pages; Labels = labels; }
        }

        public static readonly Group[] Groups = {
            new Group("play", "Перед игрой", new string[] { "prep", "ping", "netload" }, new string[] { "Разгрузка", "Пинг", "Пинг под нагрузкой" }),
            new Group("measure", "Замеры", new string[] { "fps", "lag" }, new string[] { "FPS", "Разбор лагов" }),
            new Group("tools", "Инструменты", new string[] { "care", "boot", "mouse", "display", "nvidia" }, new string[] { "Очистка диска", "Автозагрузка", "Мышь", "Экран", "NVIDIA" }),
        };

        public static Group ByKey(string key) { foreach (Group g in Groups) if (g.Key == key) return g; return null; }
        public static Group Of(string page) { foreach (Group g in Groups) if (Array.IndexOf(g.Pages, page) >= 0) return g; return null; }
    }

    // ---------------------------------------------------------------- Боковое меню: значок и подпись
    class NavItem : BufferedControl
    {
        public string Key, Glyph; public bool Active; bool hover;
        public NavItem(string key, string glyph, string text)
        {
            Key = key; Glyph = glyph; Text = text; Height = Theme.S(42); Cursor = Cursors.Hand; Font = Theme.FontBody;
        }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Theme.Smooth(g);
            RectangleF r = new RectangleF(Theme.Sf(12), Theme.Sf(3), Width - Theme.Sf(24), Height - Theme.Sf(6));
            // Выбранный раздел — мягкий фон цвета акцента, значок и подпись тем же цветом
            if (Active) Theme.FillRound(g, Theme.AccentSoft, r, Theme.ButtonRadius);
            else if (hover) Theme.FillRound(g, Theme.CardInner, r, Theme.ButtonRadius);
            Color c = Active ? Theme.Accent : hover ? Theme.Text : Theme.Text2;
            int gx = (int)r.X + Theme.S(10);
            Theme.Glyph(g, Glyph, Theme.FontIcon, c, new Rectangle(gx, 0, Theme.S(22), Height));
            Theme.DrawText(g, Text, Active ? Theme.FontBodyBold : Theme.FontBody, Active ? Theme.Accent : hover ? Theme.Text : Theme.Text2,
                new Rectangle(gx + Theme.S(32), 0, (int)r.Right - gx - Theme.S(36), Height), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    class Sidebar : BufferedControl
    {
        public readonly List<NavItem> Items = new List<NavItem>();
        readonly List<NavItem> bottom = new List<NavItem>();
        readonly List<int> separators = new List<int>();
        public event Action<string> Selected;
        int y = Theme.S(10);

        public Sidebar() { Width = Theme.S(212); BackColor = Theme.Sidebar; }

        NavItem Make(string key, string glyph, string text)
        {
            NavItem n = new NavItem(key, glyph, text);
            n.Click += delegate { if (Selected != null) Selected(n.Key); };
            Items.Add(n); Controls.Add(n);
            return n;
        }

        public void AddItem(string key, string glyph, string text)
        {
            NavItem n = Make(key, glyph, text);
            n.SetBounds(0, y, Width, n.Height);
            n.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            y += n.Height;
        }

        // Пункты внизу меню (журнал, оформление, настройки) — прижаты к нижнему краю
        public void AddBottomItem(string key, string glyph, string text) { bottom.Add(Make(key, glyph, text)); PerformLayout(); }

        public void AddSeparator() { separators.Add(y + Theme.S(6)); y += Theme.S(12); }

        int BottomTop { get { return Height - Theme.S(34) - bottom.Count * Theme.S(42); } }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int by = BottomTop;
            foreach (NavItem n in bottom) { n.SetBounds(0, by, Width, n.Height); by += n.Height; }
        }

        public void SetActive(string key) { foreach (NavItem n in Items) { n.Active = n.Key == key; n.Invalidate(); } }

        protected override void OnPaintBackground(PaintEventArgs e) { Theme.PaintChrome(e.Graphics, ClientRectangle); }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (Pen pen = new Pen(Theme.Border))
            {
                foreach (int s in separators) e.Graphics.DrawLine(pen, Theme.S(22), s, Width - Theme.S(22), s);
                if (bottom.Count > 0) { int s = BottomTop - Theme.S(8); e.Graphics.DrawLine(pen, Theme.S(22), s, Width - Theme.S(22), s); }
            }
            Theme.DrawText(e.Graphics, "Версия " + Theme.Version, Theme.FontSmall, Theme.Text3,
                new Rectangle(Theme.S(34), Height - Theme.S(28), Width - Theme.S(40), Theme.S(20)), TextFormatFlags.Left);
        }
    }

    // ---------------------------------------------------------------- Панель «Применить»
    class PendingBar : BufferedControl
    {
        public readonly FlatButton ApplyBtn, CancelBtn;
        public string Info = "", Sub = "";

        public PendingBar()
        {
            Height = Theme.S(78); BackColor = Theme.Bg;
            ApplyBtn = new FlatButton("Применить", true, Icons.Check);
            CancelBtn = new FlatButton("Отменить", false);
            Controls.Add(ApplyBtn); Controls.Add(CancelBtn);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (ApplyBtn == null || CancelBtn == null) return;
            int m = Theme.S(20);
            ApplyBtn.Location = new Point(Width - m - Theme.S(16) - ApplyBtn.Width, (Height - ApplyBtn.Height) / 2);
            CancelBtn.Location = new Point(ApplyBtn.Left - Theme.S(10) - CancelBtn.Width, ApplyBtn.Top);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Theme.Smooth(g);
            RectangleF r = new RectangleF(Theme.Sf(20), Theme.Sf(8), Width - Theme.Sf(40), Height - Theme.Sf(16));
            Theme.FillRound(g, Theme.Pop, r, Theme.CardRadius);
            Theme.DrawRound(g, Theme.Alpha(Theme.Accent, 110), r, Theme.CardRadius, 1f);
            int x = Theme.S(40);
            Theme.DrawText(g, Info, Theme.FontBodyBold, Theme.Text, new Rectangle(x, Theme.S(18), CancelBtn.Left - x, Theme.S(22)), TextFormatFlags.EndEllipsis);
            Theme.DrawText(g, Sub, Theme.FontSmall, Theme.Text2, new Rectangle(x, Theme.S(41), CancelBtn.Left - x, Theme.S(20)), TextFormatFlags.EndEllipsis);
        }
    }

    // ---------------------------------------------------------------- Главное окно
    class MainForm : Form
    {
        readonly TitleBar title;
        readonly Sidebar sidebar;
        readonly Panel content;
        readonly Toast toast;
        readonly ModalOverlay modal = new ModalOverlay();
        readonly Dictionary<string, Func<Page>> factories = new Dictionary<string, Func<Page>>();
        readonly Dictionary<string, Page> pages = new Dictionary<string, Page>();
        readonly SensorService sensors = new SensorService();
        readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer();
        Page current; string currentKey; int gameTick;
        NotifyIcon tray;          // значок в трее: Tunex работает в фоне после закрытия окна
        bool exiting;             // «Выход» из меню трея или завершение программы — не прятать в трей
        string trayPage;          // раздел, который был открыт, когда окно спрятали

        public MainForm()
        {
            App.Form = this;
            App.Manager = new TweakManager(AppState.Load(), sensors);
            // Новый дизайн: цвет акцента прежнего дизайна заменяется зелёным «Графита»
            if (App.Manager.State.Design < Theme.Design)
            {
                App.Manager.State.Accent = null; App.Manager.State.Design = Theme.Design;
                try { App.Manager.State.Save(); } catch { }
            }
            Color accent;
            Theme.Accent = Theme.TryHex(App.Manager.State.Accent, out accent) ? accent : Color.Empty;
            Theme.SetMode(App.Manager.State.ThemeMode);

            Text = Theme.AppName;
            FormBorderStyle = FormBorderStyle.None;
            BackColor = Theme.Frame;
            Padding = new Padding(1);
            Size = new Size(Theme.S(1180), Theme.S(780));
            MinimumSize = new Size(Theme.S(860), Theme.S(560));
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            content = new Panel(); content.Dock = DockStyle.Fill; content.BackColor = Theme.Bg;
            sidebar = new Sidebar(); sidebar.Dock = DockStyle.Left;
            title = new TitleBar(this); title.Dock = DockStyle.Top; title.BackColor = Theme.Sidebar;
            Controls.Add(content); Controls.Add(sidebar); Controls.Add(title);

            toast = new Toast();
            content.Controls.Add(toast);
            Controls.Add(modal);
            KeyPreview = true;
            KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Escape && modal.IsOpen) CloseModal(); };
            modal.Closed += delegate { RefreshCurrent(); };
            Resize += delegate { if (modal.IsOpen) modal.Bounds = ClientRectangle; };

            factories["home"] = delegate { return new HomePage(); };
            factories["tune"] = delegate { return new OptimizePage(); };
            factories["pc"] = delegate { return new PcPage(); };
            factories["display"] = delegate { return new DisplayPage(); };
            factories["nvidia"] = delegate { return new NvidiaPage(); };
            factories["journal"] = delegate { return new JournalPage(); };
            factories["look"] = delegate { return new LookPage(); };
            factories["backup"] = delegate { return new BackupPage(); };
            factories["settings"] = delegate { return new SettingsPage(); };
            factories["fps"] = delegate { return new FpsPage(); };
            factories["prep"] = delegate { return new PlayPage("prep"); };
            factories["ping"] = delegate { return new PlayPage("ping"); };
            factories["netload"] = delegate { return new PlayPage("load"); };
            factories["lag"] = delegate { return new LagPage(); };
            factories["care"] = delegate { return new CarePage("care"); };
            factories["boot"] = delegate { return new CarePage("boot"); };
            factories["mouse"] = delegate { return new CarePage("mouse"); };

            sidebar.AddItem("home", Icons.Home, "Главная");
            sidebar.AddItem("tune", Icons.Speed, "Оптимизация");
            sidebar.AddItem("play", Icons.Play, "Перед игрой");
            sidebar.AddItem("pc", Icons.Cpu, "Оценка ПК");
            sidebar.AddItem("measure", Icons.Fps, "Замеры");
            sidebar.AddItem("tools", Icons.Repair, "Инструменты");
            sidebar.AddBottomItem("journal", Icons.History, "Журнал");
            sidebar.AddBottomItem("look", Icons.Palette, "Оформление");
            sidebar.AddBottomItem("settings", Icons.Settings, "Настройки");
            sidebar.Selected += Navigate;


            tick.Interval = 1000;
            tick.Tick += delegate
            {
                App.Manager.CheckObservations();
                try { FpsMeter.Tick(); } catch { }
                if (current != null) current.OnTick();
                if (++gameTick % 3 == 0) { try { WatchGames(); } catch { } }
                if (gameTick % 15 == 0 && Visible) UpdateBackupButton();
            };

            FpsMeter.Finished += delegate(FpsRun r, string err)
            {
                if (err != null) { ShowToast("Замер FPS: " + err, Theme.Red, 8000); return; }
                ShowToast("Замер готов: " + r.Game + " — в среднем " + FpsPage.Fps(r.Avg) + " FPS, 1% низкие " + FpsPage.Fps(r.Low1) + ".", Theme.Green, 8000);
                if (!Visible) trayPage = "fps"; else if (currentKey != "fps") Navigate("fps");
            };

            Application.AddMessageFilter(new EdgeResizer(this));
            CreateTray();
            sensors.Start();
            LagRecorder.Start();
            ThreadPool.QueueUserWorkItem(delegate { SysInfo.LoadHardware(); });
            ThreadPool.QueueUserWorkItem(delegate { try { PresentMon.CleanupSessions(); } catch { } });   // записи FPS после аварийного выхода
            try { QuietMode.End(); } catch { }   // «Не беспокоить» остался включён после аварийного выхода
            // Первый запуск: запомнить «как было до Tunex»; потом показать время последнего бэкапа
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { Backups.EnsureOriginal(); } catch { }
                try { if (IsHandleCreated) BeginInvoke(new Action(UpdateBackupButton)); } catch { }
            });
            Shown += delegate { UpdateBackupButton(); AfterUpdate(); AutoUpdate(); };
            string start = "home";
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 1; i < args.Length - 1; i++) if (args[i] == "--page" && (factories.ContainsKey(args[i + 1]) || Nav.ByKey(args[i + 1]) != null || Array.IndexOf(OptimizePage.Sections, args[i + 1]) >= 0)) start = args[i + 1];
            Navigate(start);
            tick.Start();
            // Для проверки интерфейса: --tweak <id>, --wizard, --bench
            for (int i = 1; i < args.Length; i++)
            {
                string a = args[i], next = i + 1 < args.Length ? args[i + 1] : null;
                if (a == "--tweak" && next != null) Shown += delegate { ShowTweak(Catalog.Resolve(next), null); };
                if (a == "--wizard") Shown += delegate { StartWizard(); };
                if (a == "--bench") Shown += delegate { RunBench(); };
                if (a == "--overlay") Shown += delegate { if (App.Manager.State.OverlayOn) Overlay.Show(); };
                if (a == "--bottom") Shown += delegate
                {
                    // Каждые 4 с в течение 32 с — страницы вроде «Оценки ПК» и пинга заполняются в фоне
                    System.Windows.Forms.Timer t = new System.Windows.Forms.Timer(); t.Interval = 4000;
                    int ticks = 0;
                    t.Tick += delegate { if (++ticks >= 8) t.Dispose(); if (current != null) { current.AutoScrollPosition = new Point(0, current.DisplayRectangle.Height); current.Invalidate(true); } };
                    t.Start();
                };
                if (a == "--fpssummary") Shown += delegate
                {
                    List<FpsRun> l = App.Manager.State.FpsRuns;
                    if (l.Count > 0) ShowCard(new FpsSummaryDialog(l[l.Count - 1]));
                };
            }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.Style |= 0x20000;      // WS_MINIMIZEBOX — сворачивание по клику на панели задач
                cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int v = 2; Native.DwmSetWindowAttribute(Handle, 33, ref v, 4);   // скруглённые углы Windows 11
            int dark = Theme.Dark ? 1 : 0; Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
            RegisterSlot(Hotkeys.Slot.Fps);   // замер FPS, по умолчанию Ctrl + Shift + F9
            RegisterSlot(Hotkeys.Slot.Lag);   // разбор лага, по умолчанию Ctrl + Shift + F10
            ApplyOverlayHotkey();
            ApplyChatHotkey();
            try { ChangeWindowMessageFilterEx(Handle, ShowMessage, 1, IntPtr.Zero); } catch { }
        }

        static readonly int HotkeyFps = Hotkeys.Id(Hotkeys.Slot.Fps), HotkeyLag = Hotkeys.Id(Hotkeys.Slot.Lag), HotkeyOverlay = Hotkeys.Id(Hotkeys.Slot.Overlay),
            HotkeyChat = Hotkeys.Id(Hotkeys.Slot.Chat), HotkeyScreen = Hotkeys.Id(Hotkeys.Slot.Screen);
        public static bool OverlayHotkeyOk = true, ChatHotkeyOk = true, ScreenHotkeyOk = true, FpsHotkeyOk = true;
        bool hotkeysSuspended;

        // Нужна ли клавиша сейчас: FPS и лаг — всегда, остальные — когда их функция включена
        public static bool SlotActive(Hotkeys.Slot s)
        {
            AppState st = App.Manager.State;
            switch (s)
            {
                case Hotkeys.Slot.Overlay: return st.OverlayOn;
                case Hotkeys.Slot.Chat: return st.ChatOn;
                case Hotkeys.Slot.Screen: return st.ChatOn && ChatModule.ScreenMode(st);
                default: return true;
            }
        }

        bool RegisterSlot(Hotkeys.Slot s)
        {
            if (!IsHandleCreated) return true;
            int id = Hotkeys.Id(s);
            UnregisterHotKey(Handle, id);
            bool ok = true;
            if (!hotkeysSuspended && SlotActive(s))
            {
                string k = Hotkeys.Get(App.Manager.State, s);
                ok = RegisterHotKey(Handle, id, Hotkeys.Mods(k), Hotkeys.Vk(k));
            }
            if (!hotkeysSuspended) SetSlotOk(s, ok);
            return ok;
        }

        static void SetSlotOk(Hotkeys.Slot s, bool ok)
        {
            switch (s)
            {
                case Hotkeys.Slot.Fps: FpsHotkeyOk = ok; break;
                case Hotkeys.Slot.Lag: LagHotkeyOk = ok; break;
                case Hotkeys.Slot.Overlay: OverlayHotkeyOk = ok; break;
                case Hotkeys.Slot.Chat: ChatHotkeyOk = ok; break;
                default: ScreenHotkeyOk = ok; break;
            }
        }

        // Пока поле «нажми сочетание» ждёт нажатия, клавиши Tunex отпущены — иначе занятое сочетание сработало бы вместо записи
        public void SuspendHotkeys(bool on)
        {
            if (hotkeysSuspended == on) return;
            hotkeysSuspended = on;
            foreach (Hotkeys.Slot s in Hotkeys.All) RegisterSlot(s);
        }

        // Новое сочетание из настроек: применяется сразу. Ошибка — текст для пользователя, прежнее сочетание остаётся
        public string ChangeHotkey(Hotkeys.Slot s, string combo)
        {
            AppState st = App.Manager.State;
            string err = Hotkeys.TryChange(Handle, st, s, combo, SlotActive(s) && !hotkeysSuspended);
            if (err != null) return err;
            st.Save();
            SetSlotOk(s, true);
            return null;
        }

        // Чат-переводчик: выключен — клавиши не регистрируются и лог не читается; включён — клавиши перевода и (в режиме лога) чтение лога
        public void ApplyChatHotkey()
        {
            if (!IsHandleCreated) return;
            RegisterSlot(Hotkeys.Slot.Chat);
            RegisterSlot(Hotkeys.Slot.Screen);
            ChatModule.Ui = this;
            ChatModule.Apply();
        }

        // Сообщение «покажись» от второй копии Tunex
        public static readonly int ShowMessage = RegisterWindowMessage("Tunex.Show");
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int RegisterWindowMessage(string name);
        [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ChangeWindowMessageFilterEx(IntPtr h, int msg, uint action, IntPtr info);

        // Оверлей выключен — клавиша не регистрируется вовсе; включён — регистрируется выбранная
        public void ApplyOverlayHotkey()
        {
            if (!IsHandleCreated) return;
            RegisterSlot(Hotkeys.Slot.Overlay);
            Overlay.Apply();
        }
        public static bool LagHotkeyOk = true;
        DateTime lagLast = DateTime.MinValue;

        // Игра, о которой речь: из списка «Мои игры» или окно на переднем плане
        public string CurrentGame()
        {
            if (runningGame != null) return runningGame;
            try
            {
                int pid = FpsMeter.ForegroundPid();
                if (pid > 0 && pid != System.Diagnostics.Process.GetCurrentProcess().Id)
                    using (System.Diagnostics.Process p = System.Diagnostics.Process.GetProcessById(pid))
                    {
                        string n = p.ProcessName;
                        if (!n.Equals("explorer", StringComparison.OrdinalIgnoreCase) && !FpsCapture.IsNotGame(n + ".exe")) return n;
                    }
            }
            catch { }
            return null;
        }

        void CaptureLag()
        {
            if ((DateTime.Now - lagLast).TotalSeconds < 3) return;   // двойное нажатие — один разбор
            lagLast = DateTime.Now;
            string game = CurrentGame();
            System.Threading.ThreadPool.QueueUserWorkItem(delegate { try { Console.Beep(660, 90); System.Threading.Thread.Sleep(40); Console.Beep(990, 90); } catch { } });
            LagHistory.Capture(game, delegate(LagMoment m)
            {
                if (m == null) { ShowToast("Tunex только что запустился и ещё ничего не записал. Подождите несколько секунд.", Theme.Orange, 6000); return; }
                LagCause c = m.Main;
                ShowToast("Лаг разобран: " + (c != null ? c.Title : "") + ". Подробности — в «Разборе лагов».", c != null ? LagPage.Level(c) : Theme.Accent, 7000);
            });
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);

        public void ShowCard(Control c) { modal.Open(this, c); }

        // Смена темы «Стекло»: светлая, тёмная или как в Windows — перекрашиваем окно и пересобираем разделы
        public void SetThemeMode(string mode)
        {
            Theme.SetMode(mode);
            App.Manager.State.ThemeMode = mode;
            App.Manager.State.Accent = Theme.ToHex(Theme.Accent);
            App.Manager.State.Save();
            if (title.AdminPill != null) title.AdminPill.Tint = SysInfo.IsAdmin ? Theme.Green : Theme.Orange;
            int dark = Theme.Dark ? 1 : 0; Native.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
            BackColor = Theme.Frame; content.BackColor = Theme.Bg; title.BackColor = Theme.Sidebar; sidebar.BackColor = Theme.Sidebar; modal.BackColor = Theme.Bg;
            RebuildPages();
        }

        void RebuildPages()
        {
            BeginInvoke(new Action(delegate
            {
                string key = currentKey;
                content.SuspendLayout();
                foreach (Page p in new List<Page>(pages.Values)) { content.Controls.Remove(p); p.Dispose(); }
                pages.Clear(); current = null; currentKey = null;
                Navigate(key ?? "home");
                content.ResumeLayout();
                sidebar.Invalidate(true); title.Invalidate(true); Invalidate(true);
            }));
        }

        // Изменение размера окна без рамки: ловим мышь у краёв окна, даже если там дочерний элемент
        class EdgeResizer : IMessageFilter
        {
            readonly MainForm f;
            public EdgeResizer(MainForm form) { f = form; }

            int HitCode()
            {
                if (f.WindowState != FormWindowState.Normal || !f.ContainsFocus && Form.ActiveForm != f) return 0;
                Point p = f.PointToClient(Cursor.Position);
                int b = Theme.S(6);
                if (p.X < -1 || p.Y < -1 || p.X > f.Width || p.Y > f.Height) return 0;
                bool l = p.X < b, r = p.X >= f.Width - b, t = p.Y < b, bt = p.Y >= f.Height - b;
                if (t && l) return 13; if (t && r) return 14; if (bt && l) return 16; if (bt && r) return 17;
                if (l) return 10; if (r) return 11; if (t) return 12; if (bt) return 15;
                return 0;
            }

            public bool PreFilterMessage(ref Message m)
            {
                if (m.Msg != 0x200 && m.Msg != 0x201) return false; // WM_MOUSEMOVE, WM_LBUTTONDOWN
                int ht = HitCode();
                if (ht == 0) return false;
                Cursor c = ht == 10 || ht == 11 ? Cursors.SizeWE : ht == 12 || ht == 15 ? Cursors.SizeNS : ht == 13 || ht == 17 ? Cursors.SizeNWSE : Cursors.SizeNESW;
                Cursor.Current = c;
                if (m.Msg == 0x201)
                {
                    Native.ReleaseCapture();
                    Native.SendMessage(f.Handle, Native.WM_NCLBUTTONDOWN, (IntPtr)ht, IntPtr.Zero);
                    return true;
                }
                return false;
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312 && m.WParam.ToInt32() == HotkeyLag) { CaptureLag(); return; }   // разбор лага
            if (m.Msg == 0x0312 && m.WParam.ToInt32() == HotkeyScreen) { ScreenTranslate.Hotkey(); return; }   // перевод чата по снимку экрана
            if (m.Msg == 0x0312 && m.WParam.ToInt32() == HotkeyOverlay) { Overlay.Toggle(); return; }   // оверлей поверх игры
            if (m.Msg == 0x0312 && m.WParam.ToInt32() == HotkeyChat) { QuickTranslateForm.Open(); return; }   // быстрый перевод своей реплики
            if (m.Msg == ShowMessage && ShowMessage != 0) { ShowFromTray(); return; }   // запустили Tunex ещё раз
            if (m.Msg == 0x0312 && m.WParam.ToInt32() == HotkeyFps)   // WM_HOTKEY: замер FPS прямо из игры
            {
                string err = FpsMeter.Hotkey();
                if (err != null) ShowToast("Замер FPS не начался: " + err, Theme.Red, 8000);
                if (current != null) current.OnTick();
                return;
            }
            base.WndProc(ref m);
            if (m.Msg == Native.WM_NCHITTEST && WindowState == FormWindowState.Normal)
            {
                Point p = PointToClient(new Point(m.LParam.ToInt32() & 0xFFFF, (short)(m.LParam.ToInt32() >> 16)));
                int b = Theme.S(6);
                bool l = p.X < b, r = p.X >= Width - b, t = p.Y < b, bt = p.Y >= Height - b;
                if (t && l) m.Result = (IntPtr)13; else if (t && r) m.Result = (IntPtr)14;
                else if (bt && l) m.Result = (IntPtr)16; else if (bt && r) m.Result = (IntPtr)17;
                else if (l) m.Result = (IntPtr)10; else if (r) m.Result = (IntPtr)11;
                else if (t) m.Result = (IntPtr)12; else if (bt) m.Result = (IntPtr)15;
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Padding = WindowState == FormWindowState.Maximized ? new Padding(0) : new Padding(1);
            if (title != null) title.Invalidate();
        }

        public void ToggleMaximize()
        {
            if (WindowState == FormWindowState.Maximized) WindowState = FormWindowState.Normal;
            else
            {
                Rectangle wa = Screen.FromHandle(Handle).WorkingArea, sb = Screen.FromHandle(Handle).Bounds;
                MaximizedBounds = new Rectangle(wa.X - sb.X, wa.Y - sb.Y, wa.Width, wa.Height);
                WindowState = FormWindowState.Maximized;
            }
        }

        // Сменить цвет акцента: все страницы пересоздаются, чтобы взять новый цвет
        public void SetAccent(Color c)
        {
            Theme.SetAccent(c);
            App.Manager.State.Accent = Theme.ToHex(c);
            App.Manager.State.Save();
            RebuildPages();
        }

        public void Navigate(string key)
        {
            // Бывшие отдельные разделы — теперь части страницы «Оптимизация»
            if (Array.IndexOf(OptimizePage.Sections, key) >= 0)
            {
                Navigate("tune");
                OptimizePage op = current as OptimizePage;
                if (op != null) { string k = key; if (IsHandleCreated) BeginInvoke(new Action(delegate { op.JumpTo(k); })); else Shown += delegate { op.JumpTo(k); }; }
                return;
            }
            // Раздел меню с вкладками — открыть ту вкладку, где были в прошлый раз
            Nav.Group grp = Nav.ByKey(key);
            if (grp != null) key = grp.Last ?? grp.Pages[0];
            grp = Nav.Of(key);
            if (grp != null) grp.Last = key;
            if (key == currentKey)
            {
                // Повторный клик по «Оптимизации» — назад к плиткам
                OptimizePage cur = current as OptimizePage;
                if (cur != null && cur.InSection) cur.JumpTo(null);
                return;
            }
            Page p;
            if (!pages.TryGetValue(key, out p))
            {
                p = factories[key]();
                p.Dock = DockStyle.Fill;
                pages[key] = p;
                content.Controls.Add(p);
                p.SendToBack();
            }
            if (current != null) current.Visible = false;
            current = p; currentKey = key;
            p.Visible = true;
            p.OnShow();
            p.FitWidths();
            sidebar.SetActive(grp != null ? grp.Key : key);
            toast.BringToFront();
        }

        // ---------------------------------------------------------------- Окно настройки, мастер, проверка
        public void ShowTweak(Tweak t, Control from)
        {
            modal.Open(this, new TweakDialog(t, 0, 0));
        }

        public void CloseModal() { if (modal.IsOpen) modal.CloseModal(); }

        // Первый запуск новой версии после автообновления
        void AfterUpdate()
        {
            AppState s = App.Manager.State;
            if (s.PendingVersion == null) return;
            Version v = Updater.Parse(s.PendingVersion);
            if (v != null && v <= Updater.Current)
            {
                ShowToast("Tunex обновлён до версии " + Theme.Version + ".", Theme.Green, 6000);
                s.PendingVersion = null; s.Save();
            }
        }

        // Тихое автообновление: раз в несколько часов при запуске
        void AutoUpdate()
        {
            AppState s = App.Manager.State;
            if (s.NoAutoUpdate || !Updater.Configured || !Updater.Due(s)) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                ReleaseInfo r; bool installed;
                Updater.CheckAndInstall(s, out r, out installed);
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        s.Save();
                        if (installed) ShowToast("Скачана новая версия Tunex " + r.Version.ToString(2) + " — она откроется при следующем запуске.", Theme.Green, 6000);
                    }));
                }
                catch { }
            });
        }

        public void UpdateBackupButton()
        {
            BackupFile b = null;
            try { b = Backups.Latest(); } catch { }
            title.Backup.SetTime(b);
            title.PerformLayout();
        }

        public void RefreshCurrent() { if (current != null) current.OnShow(); }

        public void RunBench() { modal.Open(this, new BenchDialog()); }

        public void StartWizard()
        {
            List<Tweak> list = new List<Tweak>();
            bool skippedAdmin = false;
            foreach (KeyValuePair<string, Tweak> kv in Catalog.All)
            {
                Tweak t = kv.Value;
                if (t.Rec != Recommend.All || kv.Key == "session") continue;
                TweakState s = TweakState.Of(t);
                if (!s.Available || s.On) continue;
                if (s.AdminBlocked) { skippedAdmin = true; continue; }
                list.Add(t);
            }
            if (list.Count == 0)
            {
                ShowToast(skippedAdmin ? "Остались только настройки, которым нужны права администратора. Перезапустите программу от администратора."
                                       : "Все рекомендованные настройки уже включены.", skippedAdmin ? Theme.Orange : Theme.Green, 6000);
                return;
            }
            WizardStep(list, 0);
        }

        void WizardStep(List<Tweak> list, int i)
        {
            if (i >= list.Count)
            {
                CloseModal();
                ShowToast("Пошаговая настройка завершена. Изменения можно откатить в «Журнале».", Theme.Green, 6000);
                RefreshCurrent();
                return;
            }
            TweakDialog d = new TweakDialog(list[i], i + 1, list.Count);
            d.WizardAnswer = delegate(bool apply)
            {
                if (!apply) { WizardStep(list, i + 1); return; }
                d.Enabled = false;
                ApplyTweak(list[i], true, delegate { WizardStep(list, i + 1); });
            };
            modal.Open(this, d);
        }

        // Применить настройку: подтверждение → (раз в день) бэкап → в фоне → журнал
        public void ApplyTweak(Tweak t, bool on, Action done)
        {
            if (on && t.ConfirmText != null && !DarkDialog.Ask(this, t.Title, t.ConfirmText, "Продолжить", "Отмена")) { done(); return; }
            Action go = delegate
            {
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { Backups.AutoDaily(); } catch { }   // раз в день — бэкап перед первым изменением
                    JournalEntry e;
                    string err = App.Manager.ApplyToggleWork(t, on, out e);
                    BeginInvoke(new Action(delegate
                    {
                        if (err != null) App.Error(t.Title + ": " + err);
                        else
                        {
                            App.Manager.CommitFromUi(e);
                            ShowToast((on ? "Включено: " : "Выключено: ") + t.Title + ". "
                                + (t.NeedsReboot ? "Заработает после перезагрузки." : "Слежу за системой минуту — результат на «Главной»."), Theme.Green, 5000);
                        }
                        if (!modal.IsOpen) RefreshCurrent();
                        done();
                    }));
                });
            };

            go();
        }

        // ---------------------------------------------------------------- Слежение за играми
        string runningGame; int watchTick; DateTime gameStarted;
        public static string RunningGame { get { return App.Form != null ? App.Form.runningGame : null; } }
        FpsSession gameFps;   // запись FPS за всю игру для «Итога после игры»

        void RebuildCurrentFps()
        {
            Page p;
            if (pages.TryGetValue("fps", out p)) { content.Controls.Remove(p); pages.Remove("fps"); p.Dispose(); }
            current = null; currentKey = null;
            Navigate("fps");
        }

        void WatchGames()
        {
            AppState st = App.Manager.State;
            bool lower = st.Flags.Contains("lowerbg"), mem = st.Flags.Contains("cleanmem");
            bool unload = st.Flags.Contains("unload"), quiet = st.Flags.Contains("quiet");
            if (!lower && !mem && !unload && !quiet && !st.GameSummary && st.Unloaded.Count == 0 && runningGame == null) return;
            string g = BackgroundPriority.RunningGame(st.Games);
            if (gameFps != null && g != null) gameFps.Sample();
            if (g != null && runningGame == null)
            {
                runningGame = g; gameStarted = DateTime.Now;
                if (st.GameSummary && gameFps == null) gameFps = FpsSession.TryStart(g + ".exe");
                if (!lower && !mem && !unload && !quiet) return;
                int n = lower ? BackgroundPriority.Lower() : 0;
                List<string> calm = quiet ? QuietMode.Begin() : new List<string>();
                string game = g;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    // Сначала закрыть лишние программы, потом чистить память — так освободится больше
                    List<ClosedApp> closed = new List<ClosedApp>(); long unloadedMem = 0;
                    if (unload)
                    {
                        try
                        {
                            List<AppGroup> pick = new List<AppGroup>();
                            foreach (AppGroup a in Unload.Scan()) if (Unload.Picked(a)) pick.Add(a);
                            List<string> failed = new List<string>();
                            if (pick.Count > 0) closed = Unload.Close(pick, failed);
                            foreach (AppGroup a in pick) if (!failed.Contains(a.Name)) unloadedMem += a.Memory;
                        }
                        catch { }
                    }
                    long freed = 0; string err = mem && SysInfo.IsAdmin ? MemoryTools.Clean(out freed) : null;
                    string msg = "Запущена игра " + game + ".";
                    if (closed.Count > 0) msg += " Закрыл до конца игры: " + Names(closed) + " (" + Unload.Size(unloadedMem) + ").";
                    if (lower) msg += " Фоновые программы притормозил: " + n + ".";
                    if (mem && err == null && SysInfo.IsAdmin) msg += " Освободил память: " + (freed >> 20) + " МБ.";
                    if (calm.Count > 0) msg += " Не беспокоить: " + string.Join(" и ", calm.ToArray()) + " подождут.";
                    BeginInvoke(new Action(delegate
                    {
                        st.Unloaded.AddRange(closed); st.Save();
                        ShowToast(msg, Theme.Accent, 7000);
                    }));
                });
            }
            else if (g != null && lower && ++watchTick % 10 == 0) BackgroundPriority.Lower(); // новые фоновые процессы
            else if (g == null && runningGame != null)
            {
                runningGame = null;
                if (gameFps != null)
                {
                    FpsSession s = gameFps; gameFps = null;
                    ThreadPool.QueueUserWorkItem(delegate
                    {
                        FpsRun r = null;
                        try { r = s.Finish(); } catch { }
                        if (r == null) return;
                        try
                        {
                            BeginInvoke(new Action(delegate
                            {
                                FpsHistory.Add(r);
                                ShowFromTray();
                                if (!modal.IsOpen) ShowCard(new FpsSummaryDialog(r));
                                if (currentKey == "fps") RebuildCurrentFps();
                            }));
                        }
                        catch { }
                    });
                }
                List<string> back = new List<string>();
                int lags = LagHistory.Since(gameStarted);
                if (lags > 0) back.Add("отмечено лагов: " + lags + ", разбор — в «Разборе лагов»");
                if (BackgroundPriority.Active) { BackgroundPriority.RestoreAll(); back.Add("фоновые программы работают как обычно"); }
                if (QuietMode.Active) { QuietMode.End(); back.Add("уведомления и обновления снова включены"); }
                if (st.Unloaded.Count > 0)
                {
                    List<ClosedApp> list = new List<ClosedApp>(st.Unloaded);
                    st.Unloaded.Clear(); st.Save();
                    back.Add("открываю " + Names(list));
                    ThreadPool.QueueUserWorkItem(delegate { try { Unload.Restore(list); } catch { } });
                }
                if (back.Count > 0) ShowToast("Игра закрыта: " + string.Join("; ", back.ToArray()) + ".", Theme.Accent, 6000);
            }
        }

        static string Names(List<ClosedApp> l)
        {
            List<string> n = new List<string>();
            foreach (ClosedApp c in l) if (!n.Contains(c.Name)) n.Add(c.Name);
            return string.Join(", ", n.ToArray());
        }

        public void ShowToast(string text, Color tint, int ms) { toast.ShowText(text, tint, ms); }

        public void RestartAsAdmin()
        {
            try
            {
                ProcessStartInfo si = new ProcessStartInfo(Application.ExecutablePath);
                si.UseShellExecute = true; si.Verb = "runas";
                Process.Start(si);
                Application.Exit();
            }
            catch (Win32Exception) { } // пользователь нажал «Нет» в UAC
        }

        // ---------------------------------------------------------------- Трей: окно закрыто, Tunex работает в фоне
        void CreateTray()
        {
            tray = new NotifyIcon();
            tray.Icon = Icon ?? SystemIcons.Application;
            tray.Text = Theme.AppName;
            tray.Visible = true;
            ContextMenuStrip m = new ContextMenuStrip();
            m.Renderer = new DarkRenderer();
            m.ShowImageMargin = false;
            m.Font = Theme.FontBody;
            m.BackColor = Theme.Pop;
            ToolStripItem open = m.Items.Add("Открыть Tunex");
            open.Click += delegate { ShowFromTray(); };
            ToolStripItem ov = m.Items.Add("Показать или скрыть оверлей");
            ov.Click += delegate { Overlay.Toggle(); };
            ToolStripItem quit = m.Items.Add("Выход");
            quit.Click += delegate { exiting = true; Close(); };
            foreach (ToolStripItem it in m.Items) { it.ForeColor = Theme.Text; it.Padding = new Padding(Theme.S(8), Theme.S(6), Theme.S(8), Theme.S(6)); }
            m.Opening += delegate { ov.Visible = App.Manager.State.OverlayOn; };
            tray.ContextMenuStrip = m;
            tray.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowFromTray(); };
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing && !App.Manager.State.NoTray)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            base.OnFormClosing(e);
        }

        // Спрятать окно и выгрузить все разделы: в фоне остаются только трей, горячие клавиши, запись для «Разбора лагов»,
        // слежение за играми и автообновление — как и раньше
        void HideToTray()
        {
            CloseModal();
            Hide();
            trayPage = currentKey;
            current = null; currentKey = null;
            content.SuspendLayout();
            foreach (Page p in pages.Values) { content.Controls.Remove(p); p.Dispose(); }
            pages.Clear();
            content.ResumeLayout();
            try { Displays.ReleaseAll(); } catch { }
            GC.Collect();
            if (!App.Manager.State.TrayHintShown)
            {
                App.Manager.State.TrayHintShown = true; App.Manager.State.Save();
                try { tray.ShowBalloonTip(5000, "Tunex работает в фоне", "Значок — в трее рядом с часами. Полностью закрыть Tunex можно через его меню или в «Настройках».", ToolTipIcon.Info); } catch { }
            }
        }

        public void ShowFromTray()
        {
            if (!Visible) { Show(); Navigate(trayPage ?? "home"); }
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            tick.Stop();
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            try { Overlay.Hide(); } catch { }
            try { foreach (Hotkeys.Slot s in Hotkeys.All) UnregisterHotKey(Handle, Hotkeys.Id(s)); } catch { }
            try { ChatModule.Stop(); } catch { }
            try { ScreenTranslate.Close(); } catch { }
            LagRecorder.Stop();
            FpsMeter.Shutdown();
            if (gameFps != null) { try { gameFps.Finish(); } catch { } gameFps = null; }
            BackgroundPriority.RestoreAll();
            try { QuietMode.End(); } catch { }
            sensors.Dispose();
            Displays.ReleaseAll();
            App.Manager.State.Save();
            base.OnFormClosed(e);
        }
    }
}
