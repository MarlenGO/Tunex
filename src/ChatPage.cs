using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace Tunex
{
    // ---------------------------------------------------------------- «Настройки» → «Чат-переводчик»
    static class ChatSettings
    {
        public static void Build(Page page)
        {
            AppState st = App.Manager.State;
            page.Add(new SectionLabel("Чат-переводчик"));
            Card c = page.Add(new Card());

            ToggleSwitch on = new ToggleSwitch();
            on.Checked = st.ChatOn;
            SettingRow onRow = c.Add(new SettingRow("Включить чат-переводчик", "Переводит чат Deadlock и показывает его поверх игры.", on));
            onRow.Glyph = Icons.Network; onRow.GlyphColor = Theme.Accent;

            SegmentSwitch mode = new SegmentSwitch(new string[] { "Снимок экрана", "Лог игры" }, ChatModule.ScreenMode(st) ? 0 : 1);
            SettingRow modeRow = c.Add(new SettingRow("Как читать чат", null, mode));
            modeRow.Glyph = Icons.Display; modeRow.GlyphColor = Theme.Text2;

            DarkDropdown lang = new DarkDropdown();
            lang.Items.AddRange(ChatModule.LangNames);
            lang.SelectedIndex = ChatModule.LangIndex(st.ChatLang);
            SettingRow langRow = c.Add(new SettingRow("Переводить на", null, lang));
            langRow.Glyph = Icons.Search; langRow.GlyphColor = Theme.Text2;

            SegmentSwitch prov = new SegmentSwitch(ChatModule.ProviderNames, st.ChatProvider == "claude" ? 1 : 0);
            SettingRow provRow = c.Add(new SettingRow("Сервис перевода", null, prov));
            provRow.Glyph = Icons.Network; provRow.GlyphColor = Theme.Text2;

            DarkTextBox key = new DarkTextBox(Theme.S(240), "Вставьте ключ и нажмите Enter");
            key.Box.UseSystemPasswordChar = true;
            SettingRow keyRow = c.Add(new SettingRow(KeyTitle(), KeyText(), key));
            keyRow.Glyph = Icons.Shield; keyRow.GlyphColor = Theme.Text2;

            HotkeyBox screenKey = new HotkeyBox(Hotkeys.Slot.Screen, Hotkeys.Get(st, Hotkeys.Slot.Screen));
            SettingRow screenRow = c.Add(new SettingRow("Перевести экран", "Снимок экрана → перевод сообщений с иконками героев. Ещё раз — скрыть.", screenKey));
            screenRow.Glyph = Icons.Display; screenRow.GlyphColor = Theme.Text2;

            HotkeyBox hot = new HotkeyBox(Hotkeys.Slot.Chat, Hotkeys.Get(st, Hotkeys.Slot.Chat));
            SettingRow hotRow = c.Add(new SettingRow("Перевести свою реплику", "Окно для своего сообщения: Enter — английский перевод в буфер обмена, Esc — закрыть.", hot));
            hotRow.Glyph = Icons.Settings; hotRow.GlyphColor = Theme.Text2;

            DarkDropdown spot = new DarkDropdown();
            spot.Items.AddRange(ScreenTranslate.SpotNames);
            spot.SelectedIndex = Math.Max(0, Math.Min(ScreenTranslate.SpotNames.Length - 1, st.ChatPanelSpot));
            SettingRow spotRow = c.Add(new SettingRow("Где показывать перевод", "Непрозрачность — как у оверлея выше.", spot));
            spotRow.Glyph = Icons.Display; spotRow.GlyphColor = Theme.Text2;

            DarkDropdown corner = new DarkDropdown();
            corner.Items.AddRange(Overlay.CornerNames);
            corner.SelectedIndex = Math.Max(0, Math.Min(3, st.ChatCorner));
            SettingRow cornerRow = c.Add(new SettingRow("Где показывать чат", "Непрозрачность — как у оверлея выше.", corner));
            cornerRow.Glyph = Icons.Display; cornerRow.GlyphColor = Theme.Text2;

            FlatButton find = new FlatButton("Найти Deadlock автоматически", false, Icons.Search);
            FlatButton pick = new FlatButton("Выбрать", false);
            SettingRow dirRow = c.Add(new SettingRow("Папка Deadlock", DirText(), new ButtonPair(find, pick)));
            dirRow.Glyph = Icons.Game; dirRow.GlyphColor = Theme.Text2; dirRow.Full = true;

            ChatPatternRow pat = c.Add(new ChatPatternRow());

            SettingRow stRow = c.Add(new SettingRow("Статус", ChatModule.Status(), null));
            stRow.Glyph = Icons.Info; stRow.GlyphColor = Theme.Text2; stRow.Full = true;
            c.ShowFooter = true;

            // Строки только своего режима: снимок экрана — без папки игры и шаблона; лог — без клавиши экрана и места панели
            RowBase[] screenOnly = { screenRow, spotRow };
            RowBase[] logOnly = { provRow, cornerRow, dirRow, pat };
            Action showMode = delegate
            {
                bool scr = ChatModule.ScreenMode(st);
                foreach (RowBase r in screenOnly) { r.Hidden = !scr; r.Visible = scr; }
                foreach (RowBase r in logOnly) { r.Hidden = scr; r.Visible = !scr; }
                c.Footer = scr ? "Deadlock должен быть в режиме «Окно без рамки» — в полноэкранном снимок выходит чёрным. Одно нажатие — примерно $0,0005 из кредитов Claude API."
                    : "Добавь -condebug в Launch Options Deadlock в Steam (Свойства игры → Launch Options), иначе игра не будет писать чат в файл.";
            };
            showMode();

            Action relayout = delegate { keyRow.Title = KeyTitle(); keyRow.Description = KeyText(); dirRow.Description = DirText(); stRow.Description = ChatModule.Status(); showMode(); c.Relayout(); c.Invalidate(true); };

            // Новое сочетание применяется сразу; занято — сообщение, остаётся прежнее
            Func<Hotkeys.Slot, Func<string, bool>> picked = delegate(Hotkeys.Slot slot)
            {
                return delegate(string combo)
                {
                    string err = App.Form.ChangeHotkey(slot, combo);
                    if (err != null) { App.Error(err); return false; }
                    App.Toast("Готово: " + combo, Theme.Green);
                    relayout();
                    return true;
                };
            };
            screenKey.Picked += picked(Hotkeys.Slot.Screen);
            hot.Picked += picked(Hotkeys.Slot.Chat);

            Action busyKeys = delegate
            {
                if (!st.ChatOn) return;
                if (!MainForm.ChatHotkeyOk) App.Error("Клавиши " + Hotkeys.Get(st, Hotkeys.Slot.Chat) + " заняты другой программой — задайте другие.");
                else if (ChatModule.ScreenMode(st) && !MainForm.ScreenHotkeyOk) App.Error("Клавиши " + Hotkeys.Get(st, Hotkeys.Slot.Screen) + " заняты другой программой — задайте другие.");
            };

            on.CheckedChanged += delegate
            {
                st.ChatOn = on.Checked; st.Save();
                App.Form.ApplyChatHotkey();
                if (!st.ChatOn) ScreenTranslate.Close();
                App.Toast(on.Checked ? "Чат-переводчик включён" : "Чат-переводчик выключен", Theme.Green);
                busyKeys();
                relayout();
            };
            mode.Changed += delegate(int i)
            {
                st.ChatMode = i == 0 ? null : "log"; st.Save();
                ChatModule.Translator.ClearCache();   // своя реплика теперь может идти через другой сервис
                if (i == 1) ScreenTranslate.Close();
                App.Form.ApplyChatHotkey();
                busyKeys();
                relayout();
            };
            spot.SelectedIndexChanged += delegate { st.ChatPanelSpot = spot.SelectedIndex; st.Save(); };
            lang.SelectedIndexChanged += delegate { st.ChatLang = ChatModule.Langs[lang.SelectedIndex]; st.Save(); };
            Action saveKey = delegate
            {
                string k = key.Text.Trim();
                if (k.Length == 0) return;
                try
                {
                    if (ChatModule.IsClaude(st)) st.ChatClaudeKey = ChatModule.Protect(k); else st.ChatKey = ChatModule.Protect(k);
                    st.Save(); ChatModule.Translator.ClearCache();
                    App.Toast("Ключ " + ChatModule.ProviderName(st) + " сохранён в зашифрованном виде", Theme.Green);
                }
                catch (Exception ex) { App.Error("Не удалось зашифровать ключ: " + ex.Message); }
                key.Text = "";
                relayout();
            };
            prov.Changed += delegate(int i)
            {
                st.ChatProvider = ChatModule.Providers[i]; st.Save();
                ChatModule.Translator.ClearCache();   // переводы другого сервиса не смешиваем
                relayout();
            };
            key.Submit += saveKey;
            key.Box.LostFocus += delegate { saveKey(); };
            corner.SelectedIndexChanged += delegate { st.ChatCorner = corner.SelectedIndex; st.Save(); ChatOverlay.Apply(); };
            find.Click += delegate
            {
                find.Enabled = false;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    string d = null;
                    try { d = ChatModule.FindDeadlock(SteamLib.Libraries()); } catch { }
                    try
                    {
                        find.BeginInvoke(new Action(delegate
                        {
                            find.Enabled = true;
                            if (d == null) { App.Error(SteamLib.Present ? "Deadlock не найден в библиотеках Steam — выберите папку вручную." : "Steam не найден — выберите папку Deadlock вручную."); return; }
                            SetDir(st, d); relayout();
                            App.Toast("Deadlock найден: " + d, Theme.Green);
                        }));
                    }
                    catch { }
                });
            };
            pick.Click += delegate
            {
                using (FolderBrowserDialog f = new FolderBrowserDialog())
                {
                    f.Description = "Папка Deadlock (в ней есть папка game)";
                    if (!string.IsNullOrEmpty(st.ChatGameDir) && Directory.Exists(st.ChatGameDir)) f.SelectedPath = st.ChatGameDir;
                    if (f.ShowDialog(App.Form) != DialogResult.OK) return;
                    SetDir(st, f.SelectedPath); relayout();
                }
            };

            // Статус обновляется раз в секунду, пока раздел открыт
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 1000;
            t.Tick += delegate
            {
                string s = ChatModule.Status();
                if (s != stRow.Description) { stRow.Description = s; c.Relayout(); stRow.Invalidate(); }
            };
            t.Start();
            stRow.Disposed += delegate { t.Dispose(); };
        }

        static void SetDir(AppState st, string dir)
        {
            st.ChatGameDir = dir; st.ChatLogPath = null; st.Save();
            ChatModule.Apply();
        }

        static string KeyTitle() { return "Ключ " + ChatModule.ProviderName(App.Manager.State) + " API"; }

        static string KeyText()
        {
            AppState st = App.Manager.State;
            if (!string.IsNullOrEmpty(ChatModule.StoredKey(st))) return "Сохранён в зашифрованном виде. Вставьте новый, чтобы заменить.";
            if (ChatModule.ScreenMode(st)) return "Не задан. Ключ Anthropic (sk-ant-…): platform.claude.com → API Keys.";
            return "Не задан — чат будет без перевода. Ключ: " + (ChatModule.IsClaude(st) ? "platform.claude.com → API Keys." : "aistudio.google.com → Get API key.");
        }

        static string DirText()
        {
            AppState st = App.Manager.State;
            if (string.IsNullOrEmpty(st.ChatGameDir)) return "Не выбрана";
            string log = ChatModule.LogPath(st, false);
            return st.ChatGameDir + (log != null ? "\nЛог: " + log : "\nЛог появится после запуска игры с -condebug");
        }
    }

    // Переключатель на несколько вариантов: «Gemini | Claude». Выбранный — подсвечен цветом акцента
    class SegmentSwitch : BufferedControl
    {
        readonly string[] items;
        int selected, hover = -1;
        public event Action<int> Changed;

        public SegmentSwitch(string[] items, int selected)
        {
            this.items = items; this.selected = selected;
            Font = Theme.FontBodyBold; Cursor = Cursors.Hand;
            int w = 0;
            foreach (string s in items) w = Math.Max(w, Theme.Measure(s, Font).Width + Theme.S(32));
            Size = new Size(w * items.Length + Theme.S(8), Theme.S(36));
        }

        public int Selected { get { return selected; } }

        Rectangle Item(int i)
        {
            int w = (Width - Theme.S(8)) / items.Length;
            return new Rectangle(Theme.S(4) + i * w, Theme.S(4), w, Height - Theme.S(8));
        }

        int At(Point p) { for (int i = 0; i < items.Length; i++) if (Item(i).Contains(p)) return i; return -1; }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int h = At(e.Location); if (h != hover) { hover = h; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            int i = At(e.Location);
            if (!Enabled || i < 0 || i == selected) return;
            selected = i; Invalidate();
            if (Changed != null) Changed(i);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Theme.Smooth(g);
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Theme.FillRound(g, Theme.CardInner, r, Theme.Sf(10));
            for (int i = 0; i < items.Length; i++)
            {
                Rectangle it = Item(i);
                if (i == selected) Theme.FillRound(g, Theme.AccentDeep, it, Theme.Sf(7));
                else if (i == hover) Theme.FillRound(g, Theme.CardHover, it, Theme.Sf(7));
                Theme.DrawText(g, items[i], Font, i == selected ? Color.White : Theme.Text2, it, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }
    }

    // Две кнопки рядом — вместо одного элемента справа в строке настроек
    class ButtonPair : BufferedControl
    {
        public ButtonPair(params FlatButton[] buttons)
        {
            int x = 0;
            foreach (FlatButton b in buttons)
            {
                b.FitWidth(); b.Location = new Point(x, 0);
                Controls.Add(b);
                x += b.Width + Theme.S(8);
            }
            Size = new Size(Math.Max(1, x - Theme.S(8)), Theme.S(36));
        }
    }

    // ---------------------------------------------------------------- Шаблон разбора чата: редактор, проверка на логе, сброс
    class ChatPatternRow : RowBase
    {
        static Font mono;
        readonly TextBox box = new TextBox();
        readonly FlatButton save, test, reset;
        string result;
        Color resultColor = Theme.Text2;
        static int Pad { get { return Theme.S(18); } }
        int BoxHeight { get { return Theme.S(76); } }

        public ChatPatternRow()
        {
            box.Multiline = true; box.WordWrap = true; box.AcceptsReturn = true; box.ScrollBars = ScrollBars.None;
            box.BorderStyle = BorderStyle.None;
            box.BackColor = Theme.Field; box.ForeColor = Theme.Text;
            if (mono == null) mono = new Font("Consolas", 9.5f);
            box.Font = mono;
            box.Text = ChatModule.Pattern(App.Manager.State);
            box.GotFocus += delegate { Invalidate(); };
            box.LostFocus += delegate { Invalidate(); Save(false); };
            Controls.Add(box);

            save = new FlatButton("Сохранить шаблон", true, Icons.Save);
            test = new FlatButton("Проверить на логе", false, Icons.Search);
            reset = new FlatButton("Сбросить к стандартному шаблону", false, Icons.Undo);
            foreach (FlatButton b in new FlatButton[] { save, test, reset }) { b.FitWidth(); Controls.Add(b); }
            save.Click += delegate { Save(true); };
            test.Click += delegate { Test(); };
            reset.Click += delegate
            {
                ChatModule.ResetPattern(App.Manager.State); App.Manager.State.Save();
                box.Text = ChatModule.DefaultPattern;
                SetResult("Вернул стандартный шаблон.", Theme.Text2);
            };
        }

        // Сохранить, если шаблон изменился и он правильный. Применяется к чтению чата сразу, без перезапуска
        void Save(bool explicitly)
        {
            AppState st = App.Manager.State;
            string text = box.Text.Trim();
            if (!explicitly && text == ChatModule.Pattern(st)) return;
            string err;
            if (ChatModule.Compile(text, out err) == null) { SetResult(err + ". Шаблон не сохранён — пока работает прежний.", Theme.Orange); return; }
            st.ChatPattern = text == ChatModule.DefaultPattern ? null : text;
            st.Save();
            SetResult("Шаблон сохранён и уже применяется.", Theme.Green);
        }

        // Последние ~50 строк текущего console.log → регулярка из поля → найденные имя и сообщение
        void Test()
        {
            string text = box.Text;
            AppState st = App.Manager.State;
            test.Enabled = false;
            SetResult("Читаю лог…", Theme.Text2);
            ThreadPool.QueueUserWorkItem(delegate
            {
                string msg; Color col;
                try { msg = Check(st, text, out col); } catch (Exception ex) { msg = "Не получилось прочитать лог: " + ex.Message; col = Theme.Orange; }
                try { BeginInvoke(new Action(delegate { test.Enabled = true; SetResult(msg, col); })); } catch { }
            });
        }

        public static string Check(AppState st, string pattern, out Color col)
        {
            col = Theme.Orange;
            string err;
            Regex re = ChatModule.Compile(pattern, out err);
            if (re == null) return err + ".";
            string path = ChatModule.LogPath(st, true);
            if (path == null)
                return string.IsNullOrEmpty(st.ChatGameDir) ? "Лог не найден: сначала укажите папку Deadlock."
                    : "Лог не найден: нет файла " + ChatModule.DefaultLog(st.ChatGameDir) + ". Запустите игру с -condebug и напишите что-нибудь в чат.";
            List<string> lines = ChatModule.LastLines(path, 50);
            if (lines.Count == 0) return "Лог пустой: " + path;
            StringBuilder sb = new StringBuilder();
            int n = 0;
            foreach (string l in lines)
            {
                string name, m;
                if (!ChatModule.Parse(re, l, out name, out m)) continue;
                n++;
                if (n <= 8) sb.AppendLine((name.Length > 0 ? name : "(без имени)") + " — " + m);
            }
            if (n == 0)
            {
                sb.AppendLine("В последних " + lines.Count + " строках лога совпадений нет. Последние строки — по ним можно поправить шаблон:");
                for (int i = Math.Max(0, lines.Count - 4); i < lines.Count; i++) sb.AppendLine(Cut(lines[i]));
                return sb.ToString().TrimEnd();
            }
            col = Theme.Green;
            return "Совпадений: " + n + " из " + lines.Count + " последних строк" + (n > 8 ? " (показаны первые 8)" : "") + ":\n" + sb.ToString().TrimEnd();
        }

        static string Cut(string s) { s = s.Trim(); return s.Length > 140 ? s.Substring(0, 140) + "…" : s; }

        void SetResult(string s, Color c)
        {
            result = s; resultColor = c;
            Card card = Parent as Card;
            if (card != null) card.Relayout();
            Invalidate();
        }

        int TitleHeight { get { return Theme.Measure("Ag", Theme.FontBodyBold).Height; } }
        int TextLeft { get { return Pad + Theme.S(30); } }

        public override int MeasureHeight(int width)
        {
            int h = Pad + TitleHeight + Theme.S(10) + BoxHeight + Theme.S(12) + Theme.S(36);
            if (!string.IsNullOrEmpty(result)) h += Theme.S(10) + Theme.Measure(result, Theme.FontSmall, width - TextLeft - Pad).Height;
            return h + Pad;
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (reset == null) return;   // ещё в конструкторе: кнопки не созданы
            int y = Pad + TitleHeight + Theme.S(10);
            box.SetBounds(TextLeft + Theme.S(10), y + Theme.S(8), Width - TextLeft - Pad - Theme.S(20), BoxHeight - Theme.S(16));
            y += BoxHeight + Theme.S(12);
            int x = TextLeft;
            foreach (FlatButton b in new FlatButton[] { save, test, reset }) { b.Location = new Point(x, y); x += b.Width + Theme.S(8); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Theme.Smooth(g);
            Theme.Glyph(g, Icons.Search, Theme.FontIcon, Theme.Text2, new Rectangle(Pad - Theme.S(2), Pad - Theme.S(3), Theme.S(22), Theme.S(24)));
            Theme.DrawText(g, "Шаблон парсинга чата (regex)", Theme.FontBodyBold, Theme.Text, new Rectangle(TextLeft, Pad, Width - TextLeft - Pad, TitleHeight), TextFormatFlags.Left);
            int y = Pad + TitleHeight + Theme.S(10);
            RectangleF f = new RectangleF(TextLeft + 0.5f, y + 0.5f, Width - TextLeft - Pad - 1.5f, BoxHeight - 1.5f);
            Theme.FillRound(g, Theme.Field, f, Theme.Sf(10));
            Theme.DrawRound(g, box.Focused ? Theme.Accent : Theme.FieldEdge, f, Theme.Sf(10), 1f);
            if (!string.IsNullOrEmpty(result))
            {
                int ry = y + BoxHeight + Theme.S(12) + Theme.S(36) + Theme.S(10);
                Theme.DrawText(g, result, Theme.FontSmall, resultColor, new Rectangle(TextLeft, ry, Width - TextLeft - Pad, Height - ry), TextFormatFlags.WordBreak);
            }
        }
    }
}
