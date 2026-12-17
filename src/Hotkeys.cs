using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Tunex
{
    // ---------------------------------------------------------------- Горячие клавиши Tunex: разбор «Ctrl + Shift + R», проверка конфликтов
    // Каждое сочетание хранится в настройках строкой вида «Ctrl + Shift + F9» и меняется в настройках без перезапуска.
    static class Hotkeys
    {
        public const uint Alt = 0x1, Ctrl = 0x2, Shift = 0x4, Win = 0x8, NoRepeat = 0x4000;

        // Все клавиши Tunex: замер FPS, разбор лага, оверлей, перевод своей реплики, перевод экрана
        public enum Slot { Fps, Lag, Overlay, Chat, Screen }
        public static readonly Slot[] All = { Slot.Fps, Slot.Lag, Slot.Overlay, Slot.Chat, Slot.Screen };

        public static string Title(Slot s)
        {
            switch (s)
            {
                case Slot.Fps: return "замер FPS";
                case Slot.Lag: return "разбор лага";
                case Slot.Overlay: return "оверлей";
                case Slot.Chat: return "перевод своей реплики";
                default: return "перевод экрана";
            }
        }

        public static string Default(Slot s)
        {
            switch (s)
            {
                case Slot.Fps: return "Ctrl + Shift + F9";
                case Slot.Lag: return "Ctrl + Shift + F10";
                case Slot.Overlay: return "Ctrl + Shift + F8";
                case Slot.Chat: return "Ctrl + Shift + T";
                default: return "Ctrl + Shift + R";
            }
        }

        public static string Get(AppState st, Slot s)
        {
            string v;
            switch (s)
            {
                case Slot.Fps: v = st.FpsKey; break;
                case Slot.Lag: v = st.LagKey; break;
                case Slot.Overlay: v = st.OverlayKey; break;
                case Slot.Chat: v = st.ChatHotkey; break;
                default: v = st.ChatScreenKey; break;
            }
            uint m, k;
            return Parse(v, out m, out k) ? v : Default(s);   // испорченное значение — сочетание по умолчанию
        }

        public static void Set(AppState st, Slot s, string v)
        {
            switch (s)
            {
                case Slot.Fps: st.FpsKey = v; break;
                case Slot.Lag: st.LagKey = v; break;
                case Slot.Overlay: st.OverlayKey = v; break;
                case Slot.Chat: st.ChatHotkey = v; break;
                default: st.ChatScreenKey = v; break;
            }
        }

        // «Ctrl + Shift + F9» → модификаторы и код клавиши. Нужен хотя бы Ctrl, Alt или Win — иначе клавиша мешала бы печатать
        public static bool Parse(string text, out uint mods, out uint vk)
        {
            mods = 0; vk = 0;
            if (string.IsNullOrEmpty(text)) return false;
            string[] parts = text.Split('+');
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i].Trim();
                bool last = i == parts.Length - 1;
                string u = p.ToUpperInvariant();
                if (!last)
                {
                    if (u == "CTRL" || u == "CONTROL") mods |= Ctrl;
                    else if (u == "ALT") mods |= Alt;
                    else if (u == "SHIFT") mods |= Shift;
                    else if (u == "WIN") mods |= Win;
                    else return false;
                    continue;
                }
                vk = KeyCode(p);
            }
            return vk != 0 && (mods & (Ctrl | Alt | Win)) != 0;
        }

        public static string Format(uint mods, uint vk)
        {
            List<string> p = new List<string>();
            if ((mods & Ctrl) != 0) p.Add("Ctrl");
            if ((mods & Alt) != 0) p.Add("Alt");
            if ((mods & Shift) != 0) p.Add("Shift");
            if ((mods & Win) != 0) p.Add("Win");
            p.Add(KeyName(vk));
            return string.Join(" + ", p.ToArray());
        }

        public static uint Mods(string text) { uint m, k; Parse(text, out m, out k); return m | NoRepeat; }
        public static uint Vk(string text) { uint m, k; Parse(text, out m, out k); return k; }

        // Одно и то же сочетание, как бы оно ни было записано
        public static bool Same(string a, string b)
        {
            uint ma, ka, mb, kb;
            return Parse(a, out ma, out ka) && Parse(b, out mb, out kb) && ma == mb && ka == kb;
        }

        // Какая другая клавиша Tunex уже занимает это сочетание; null — свободно
        public static string Conflict(AppState st, Slot slot, string combo)
        {
            foreach (Slot o in All)
                if (o != slot && Same(Get(st, o), combo)) return Title(o);
            return null;
        }

        // Номер для RegisterHotKey: 0x7F01 FPS, 0x7F02 лаг, 0x7F03 оверлей, 0x7F04 своя реплика, 0x7F05 перевод экрана
        public static int Id(Slot s) { return 0x7F01 + (int)s; }

        // Поменять сочетание: сначала конфликты внутри Tunex, потом — отдаст ли его Windows (не занято ли другой программой).
        // active — функция включена: новое сочетание остаётся зарегистрированным; иначе только проверяется.
        // Не подошло — прежнее сочетание остаётся и снова регистрируется; возвращается понятная причина
        public static string TryChange(IntPtr h, AppState st, Slot s, string combo, bool active)
        {
            uint m, k;
            if (!Parse(combo, out m, out k)) return "Добавьте Ctrl или Alt — без них клавиша мешала бы печатать.";
            string old = Get(st, s);
            if (Same(old, combo)) return null;
            string c = Conflict(st, s, combo);
            if (c != null) return "Сочетание " + combo + " уже занято в Tunex: " + c + ". Оставил прежнее — " + old + ".";
            UnregisterHotKey(h, Id(s));
            bool ok = RegisterHotKey(h, Id(s), m | NoRepeat, k);
            if (!ok)
            {
                if (active) RegisterHotKey(h, Id(s), Mods(old), Vk(old));
                return "Сочетание " + combo + " занято другой программой. Оставил прежнее — " + old + ".";
            }
            if (!active) UnregisterHotKey(h, Id(s));
            Set(st, s, combo);
            return null;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
        [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);

        static string KeyName(uint vk)
        {
            Keys k = (Keys)vk;
            if (k >= Keys.A && k <= Keys.Z) return ((char)vk).ToString();
            if (k >= Keys.D0 && k <= Keys.D9) return ((char)vk).ToString();
            if (k >= Keys.NumPad0 && k <= Keys.NumPad9) return "Num " + (vk - (uint)Keys.NumPad0);
            switch (k)
            {
                case Keys.Oemtilde: return "`";
                case Keys.OemMinus: return "-";
                case Keys.Oemplus: return "=";
                case Keys.OemOpenBrackets: return "[";
                case Keys.OemCloseBrackets: return "]";
                case Keys.OemSemicolon: return ";";
                case Keys.OemQuotes: return "'";
                case Keys.OemPipe: return "\\";
                case Keys.Oemcomma: return ",";
                case Keys.OemPeriod: return ".";
                case Keys.OemQuestion: return "/";
                case Keys.Space: return "Space";
                case Keys.PageUp: return "PageUp";
                case Keys.PageDown: return "PageDown";
            }
            return k.ToString();
        }

        static uint KeyCode(string name)
        {
            if (name.Length == 0) return 0;
            if (name.Length == 1)
            {
                char c = char.ToUpperInvariant(name[0]);
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) return c;
                for (uint v = 0xBA; v <= 0xDE; v++) if (KeyName(v) == name) return v;
                return 0;
            }
            if (name.StartsWith("Num ", StringComparison.OrdinalIgnoreCase))
            {
                int d;
                if (int.TryParse(name.Substring(4), out d) && d >= 0 && d <= 9) return (uint)Keys.NumPad0 + (uint)d;
                return 0;
            }
            Keys k;
            if (!Enum.TryParse(name, true, out k)) return 0;
            uint code = (uint)k;
            if (code == 0 || code > 0xFE) return 0;
            if (IsModifier(k)) return 0;
            return code;
        }

        public static bool IsModifier(Keys k)
        {
            return k == Keys.ControlKey || k == Keys.ShiftKey || k == Keys.Menu || k == Keys.LControlKey || k == Keys.RControlKey
                || k == Keys.LShiftKey || k == Keys.RShiftKey || k == Keys.LMenu || k == Keys.RMenu || k == Keys.LWin || k == Keys.RWin;
        }
    }

    // ---------------------------------------------------------------- Поле «нажми сочетание»: клик — ждёт нажатия, Esc — отмена
    class HotkeyBox : BufferedControl
    {
        public readonly Hotkeys.Slot Slot;
        string text;
        bool capture, hover;
        public event Func<string, bool> Picked;   // новое сочетание; false — не подошло, показать прежнее

        public HotkeyBox(Hotkeys.Slot slot, string current)
        {
            Slot = slot; text = current;
            Font = Theme.FontBody; Cursor = Cursors.Hand;
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
            Size = new Size(Theme.S(200), Theme.S(36));
        }

        public string Value { get { return text; } set { text = value; Invalidate(); } }
        public bool Capturing { get { return capture; } }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (!Enabled) return;
            if (capture) { Stop(); return; }
            Focus();
            capture = true;
            if (App.Form != null) App.Form.SuspendHotkeys(true);   // иначе нажатие занятого Tunex сочетания сработает, а не попадёт сюда
            Invalidate();
        }

        void Stop()
        {
            if (!capture) return;
            capture = false;
            if (App.Form != null) App.Form.SuspendHotkeys(false);
            Invalidate();
        }

        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Stop(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); if (!Enabled) Stop(); }

        protected override bool IsInputKey(Keys keyData) { return capture || base.IsInputKey(keyData); }

        // Alt-сочетания приходят как системные клавиши — их ловим здесь же
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (!capture || (msg.Msg != 0x100 && msg.Msg != 0x104)) return base.ProcessCmdKey(ref msg, keyData);
            Keys key = keyData & Keys.KeyCode;
            if (key == Keys.Escape && (keyData & Keys.Modifiers) == 0) { Stop(); return true; }
            if (Hotkeys.IsModifier(key)) return true;   // ждём основную клавишу
            uint mods = 0;
            if ((keyData & Keys.Control) != 0) mods |= Hotkeys.Ctrl;
            if ((keyData & Keys.Alt) != 0) mods |= Hotkeys.Alt;
            if ((keyData & Keys.Shift) != 0) mods |= Hotkeys.Shift;
            if ((GetKeyState(0x5B) & 0x8000) != 0 || (GetKeyState(0x5C) & 0x8000) != 0) mods |= Hotkeys.Win;
            string combo = Hotkeys.Format(mods, (uint)key);
            uint m2, k2;
            if (!Hotkeys.Parse(combo, out m2, out k2))
            {
                App.Error("Добавьте Ctrl или Alt — без них клавиша мешала бы печатать.");
                return true;
            }
            Stop();
            string before = text;
            text = combo; Invalidate();
            if (Picked != null && !Picked(combo)) { text = before; Invalidate(); }
            return true;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetKeyState(int vk);

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Theme.Smooth(g);
            RectangleF r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Theme.FillRound(g, capture ? Theme.CardInner : hover && Enabled ? Theme.CardHover : Theme.Field, r, Theme.Sf(10));
            Theme.DrawRound(g, capture ? Theme.Accent : Theme.FieldEdge, r, Theme.Sf(10), 1f);
            string s = capture ? "Нажмите сочетание…" : text;
            Theme.DrawText(g, s, Font, !Enabled ? Theme.Text3 : capture ? Theme.Accent : Theme.Text,
                new Rectangle(Theme.S(12), 0, Width - Theme.S(24), Height), TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis);
        }
    }
}
