using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Tunex
{
    // ---------------------------------------------------------------- Перевод чата по снимку экрана
    // В Deadlock нет общего окна чата: сообщения — пузыри с иконкой героя по всему экрану. По горячей клавише Tunex делает
    // снимок экрана с игрой, уменьшает его и отправляет в Claude Haiku; ответ — JSON: текст, перевод и рамка иконки героя.
    // Иконки вырезаются из снимка, и панель «иконка — перевод» показывается поверх игры на 12 секунд.
    // Нагрузка: ничего, пока клавишу не нажали; снимок в памяти — только на время запроса.
    static class ScreenTranslate
    {
        public static readonly string[] SpotNames = { "Слева по центру", "Справа по центру", "Слева сверху", "Справа сверху", "Слева снизу", "Справа снизу" };
        public const int MaxEdge = 1568;        // длинная сторона картинки, которую получает модель
        public const int MaxTokens = 4784;      // предел картинки у моделей Claude 4.7 и новее — снимок в него укладывается, сервер его не уменьшает
        public const int MaxTokensOut = 1024;
        public const int LifeSeconds = 12;
        public const int MaxRows = 8;

        public static string LastInfo = "";     // для строки статуса в настройках
        public static int NetCalls;

        // Запрос к Claude: (ключ, тело JSON) → ответ JSON. Самопроверка подменяет его, чтобы не ходить в сеть
        public static Func<string, string, string> Send = PostClaude;

        static ScreenPanelForm panel;   // создаётся один раз и дальше переиспользуется
        static int generation;          // повторное нажатие отменяет показ ещё не пришедшего ответа

        public static bool PanelVisible { get { return panel != null && panel.Visible; } }
        public static bool PanelCreated { get { return panel != null; } }
        internal static ScreenPanelForm Panel { get { if (panel == null || panel.IsDisposed) panel = new ScreenPanelForm(); return panel; } }

        public static void Close()
        {
            ScreenPanelForm p = panel; panel = null;
            if (p != null) try { p.Dispose(); } catch { }
        }

        // ---- Нажали клавишу «перевести экран»
        public static void Hotkey()
        {
            AppState st = App.Manager.State;
            if (!st.ChatOn || !ChatModule.ScreenMode(st)) return;
            if (PanelVisible) { generation++; panel.HidePanel(); return; }   // второе нажатие — убрать панель
            Screen scr = GameScreen();
            string key = ChatModule.Unprotect(st.ChatClaudeKey);
            if (string.IsNullOrEmpty(key)) { Panel.ShowStatus(scr, "Нужен ключ Claude API: Настройки → Чат-переводчик", Theme.Orange, true); return; }
            Bitmap shot;
            try { shot = Capture(scr.Bounds); }
            catch (Exception ex) { Panel.ShowStatus(scr, "Не удалось сделать снимок экрана: " + ex.Message, Theme.Orange, true); return; }
            if (IsBlack(shot))
            {
                shot.Dispose();
                Panel.ShowStatus(scr, "Снимок вышел чёрным: переключите Deadlock в режим «Окно без рамки» (Настройки игры → Видео)", Theme.Orange, true);
                return;
            }
            Panel.ShowStatus(scr, "перевожу…", Theme.Text2, false);
            int gen = ++generation;
            string lang = st.ChatLang;
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<ScreenLine> lines = null; string err = null;
                try { lines = Run(key, shot, lang); }
                catch (ScreenError ex) { err = ex.Message; }
                catch (Exception ex) { err = "Ошибка перевода: " + ex.Message; }
                finally { shot.Dispose(); }
                Control ui = ChatModule.Ui;
                if (ui == null || !ui.IsHandleCreated) return;
                try
                {
                    ui.BeginInvoke(new Action(delegate
                    {
                        if (gen != generation || panel == null) return;   // успели нажать ещё раз или выключить
                        if (err != null) { LastInfo = " · последний раз: ошибка"; panel.ShowStatus(scr, err, Theme.Orange, true); return; }
                        LastInfo = " · последний раз: " + (lines.Count == 0 ? "сообщений не было" : "сообщений " + lines.Count);
                        if (lines.Count == 0) panel.ShowStatus(scr, "сообщений не найдено", Theme.Text2, true);
                        else panel.ShowRows(scr, lines);
                    }));
                }
                catch { }
            });
        }

        // Экран, на котором игра (окно на переднем плане)
        static Screen GameScreen()
        {
            try { IntPtr fg = GetForegroundWindow(); if (fg != IntPtr.Zero) return Screen.FromHandle(fg); } catch { }
            return Screen.PrimaryScreen;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();

        public static Bitmap Capture(Rectangle bounds)
        {
            Bitmap b = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(b)) g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
            return b;
        }

        // Эксклюзивный полноэкранный режим отдаёт чёрный снимок: почти все точки чёрные
        public static bool IsBlack(Bitmap b)
        {
            int dark = 0, total = 0;
            for (int gy = 0; gy < 24; gy++)
                for (int gx = 0; gx < 32; gx++)
                {
                    Color c = b.GetPixel(Math.Min(b.Width - 1, (gx * 2 + 1) * b.Width / 64), Math.Min(b.Height - 1, (gy * 2 + 1) * b.Height / 48));
                    total++;
                    if (c.R + c.G + c.B < 24) dark++;
                }
            return dark >= total * 97 / 100;
        }

        // ---- Размер картинки для модели: как это считает сам Claude — по длинной стороне и по числу «плиток» 28×28.
        // Картинка такого размера не уменьшается на сервере, поэтому координаты из ответа — точно в её пикселях
        public static Size ResizedSize(int width, int height, int maxEdge, int maxTokens)
        {
            if (Fits(width, height, maxEdge, maxTokens)) return new Size(width, height);
            if (height > width) { Size t = ResizedSize(height, width, maxEdge, maxTokens); return new Size(t.Height, t.Width); }
            double aspect = (double)width / height;
            int lo = 1, hi = width;
            while (lo + 1 < hi)
            {
                int mid = (lo + hi) / 2;
                if (Fits(mid, Math.Max((int)Math.Round(mid / aspect), 1), maxEdge, maxTokens)) lo = mid; else hi = mid;
            }
            return new Size(lo, Math.Max((int)Math.Round(lo / aspect), 1));
        }

        static bool Fits(int w, int h, int maxEdge, int maxTokens)
        {
            int tw = (w + 27) / 28, th = (h + 27) / 28;
            return tw * 28 <= maxEdge && th * 28 <= maxEdge && tw * th <= maxTokens;
        }

        // Рамка из координат уменьшенной картинки → в пиксели полного снимка
        public static Rectangle ScaleBox(int[] box, Size small, Size full)
        {
            if (box == null || box.Length != 4) return Rectangle.Empty;
            int x1 = Clamp(box[0], small.Width), y1 = Clamp(box[1], small.Height), x2 = Clamp(box[2], small.Width), y2 = Clamp(box[3], small.Height);
            if (x2 < x1) { int t = x1; x1 = x2; x2 = t; }
            if (y2 < y1) { int t = y1; y1 = y2; y2 = t; }
            double kx = (double)full.Width / small.Width, ky = (double)full.Height / small.Height;
            int fx1 = (int)Math.Round(x1 * kx), fy1 = (int)Math.Round(y1 * ky), fx2 = (int)Math.Round(x2 * kx), fy2 = (int)Math.Round(y2 * ky);
            return new Rectangle(fx1, fy1, fx2 - fx1, fy2 - fy1);
        }

        static int Clamp(int v, int max) { return Math.Max(0, Math.Min(max, v)); }

        // Иконка героя из снимка. Рамка кривая (слишком мелкая, вытянутая, почти вся за краем) — null: строка будет без иконки
        public static Bitmap Crop(Bitmap full, Rectangle r, int size)
        {
            if (full == null || r.Width < 6 || r.Height < 6) return null;
            double ratio = (double)Math.Max(r.Width, r.Height) / Math.Min(r.Width, r.Height);
            if (ratio > 2.2 || r.Width > full.Width / 4 || r.Height > full.Height / 4) return null;
            Rectangle c = Rectangle.Intersect(r, new Rectangle(0, 0, full.Width, full.Height));
            if (c.Width < 6 || c.Height < 6 || (long)c.Width * c.Height * 2 < (long)r.Width * r.Height) return null;
            Bitmap b = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                // Часть рамки за краем экрана — рисуем видимую часть на своём месте внутри квадрата
                float k = (float)size / Math.Max(r.Width, r.Height);
                RectangleF dst = new RectangleF((c.X - r.X) * k, (c.Y - r.Y) * k, c.Width * k, c.Height * k);
                g.DrawImage(full, dst, c, GraphicsUnit.Pixel);
            }
            return b;
        }

        // ---- Запрос и ответ

        public static string SystemPrompt(string lang)
        {
            return "Ты переводишь игровой чат Deadlock по снимку экрана. Сообщения игроков — светлые пузыри с текстом, слева у каждого круглая иконка героя. " +
                "Найди все такие сообщения сверху вниз. Для каждого: text — текст пузыря как на экране (если пузырь перекрыт или обрезан — только видимая часть); " +
                "translation — перевод на " + (string.IsNullOrEmpty(lang) ? "русский" : lang) + " язык, разговорно и коротко, сленг и сокращения игроков — по смыслу (если текст уже на этом языке — повтори его); " +
                "avatar — рамка круглой иконки героя этого сообщения в пикселях этого изображения: [x1, y1, x2, y2], левый верхний и правый нижний угол; если иконки не видно — пустой массив; " +
                "team — \"orange\" или \"blue\", только если цвет команды у пузыря или иконки виден явно, иначе \"unknown\". " +
                "Не включай интерфейс игры: портреты героев сверху, способности снизу, имена, урон, таймеры, подсказки и системные надписи. Сообщений нет — пустой список.";
        }

        public static string BuildRequest(string jpegBase64, Size small, string lang, List<string> known)
        {
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["model"] = ChatModule.ScreenModel;
            body["max_tokens"] = MaxTokensOut;
            body["system"] = SystemPrompt(lang);
            Dictionary<string, object> thinking = new Dictionary<string, object>(); thinking["type"] = "disabled";   // без размышлений — быстрее и дешевле
            body["thinking"] = thinking;
            Dictionary<string, object> cfg = new Dictionary<string, object>();
            cfg["effort"] = "low";
            Dictionary<string, object> fmt = new Dictionary<string, object>();
            fmt["type"] = "json_schema"; fmt["schema"] = Schema();
            cfg["format"] = fmt;
            body["output_config"] = cfg;

            Dictionary<string, object> src = new Dictionary<string, object>();
            src["type"] = "base64"; src["media_type"] = "image/jpeg"; src["data"] = jpegBase64;
            Dictionary<string, object> img = new Dictionary<string, object>(); img["type"] = "image"; img["source"] = src;
            string text = "Размер изображения: " + small.Width + "×" + small.Height + " пикселей.";
            if (known != null && known.Count > 0)
                text += " Эти сообщения уже переведены раньше — если встретишь их, translation оставь пустой строкой: " + Json().Serialize(known);
            Dictionary<string, object> tx = new Dictionary<string, object>(); tx["type"] = "text"; tx["text"] = text;
            Dictionary<string, object> msg = new Dictionary<string, object>();
            msg["role"] = "user"; msg["content"] = new object[] { img, tx };
            body["messages"] = new object[] { msg };
            return Json().Serialize(body);
        }

        static Dictionary<string, object> Schema()
        {
            Dictionary<string, object> str = new Dictionary<string, object>(); str["type"] = "string";
            Dictionary<string, object> num = new Dictionary<string, object>(); num["type"] = "integer";
            Dictionary<string, object> box = new Dictionary<string, object>(); box["type"] = "array"; box["items"] = num;
            Dictionary<string, object> team = new Dictionary<string, object>(); team["type"] = "string"; team["enum"] = new string[] { "orange", "blue", "unknown" };
            Dictionary<string, object> props = new Dictionary<string, object>();
            props["text"] = str; props["translation"] = str; props["avatar"] = box; props["team"] = team;
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["type"] = "object"; item["properties"] = props;
            item["required"] = new string[] { "text", "translation", "avatar", "team" };
            item["additionalProperties"] = false;
            Dictionary<string, object> arr = new Dictionary<string, object>(); arr["type"] = "array"; arr["items"] = item;
            Dictionary<string, object> rootProps = new Dictionary<string, object>(); rootProps["messages"] = arr;
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["type"] = "object"; root["properties"] = rootProps;
            root["required"] = new string[] { "messages" };
            root["additionalProperties"] = false;
            return root;
        }

        static JavaScriptSerializer Json() { JavaScriptSerializer js = new JavaScriptSerializer(); js.MaxJsonLength = int.MaxValue; return js; }

        // Ответ Messages API → список сообщений. Рамки — в пикселях уменьшенной картинки
        public static List<ScreenLine> ParseResponse(string json)
        {
            Dictionary<string, object> d = Json().Deserialize<Dictionary<string, object>>(json);
            if (d == null) throw new ScreenError("Claude вернул пустой ответ");
            object stop, content;
            if (d.TryGetValue("stop_reason", out stop) && Convert.ToString(stop) == "refusal") throw new ScreenError("Claude отказался разбирать этот снимок");
            if (!d.TryGetValue("content", out content) || !(content is ArrayList)) throw new ScreenError("Claude вернул ответ без текста");
            StringBuilder sb = new StringBuilder();
            foreach (object o in (ArrayList)content)
            {
                Dictionary<string, object> b = o as Dictionary<string, object>;
                object type, t;
                if (b != null && b.TryGetValue("type", out type) && Convert.ToString(type) == "text" && b.TryGetValue("text", out t)) sb.Append(Convert.ToString(t));
            }
            return ParseMessages(sb.ToString(), Convert.ToString(stop) == "max_tokens");
        }

        public static List<ScreenLine> ParseMessages(string text, bool cut)
        {
            List<ScreenLine> list = new List<ScreenLine>();
            text = (text ?? "").Trim();
            if (text.StartsWith("```")) text = Regex.Replace(text, "^```[a-z]*\\s*|\\s*```$", "");   // на всякий случай — без обёртки Markdown
            Dictionary<string, object> root;
            try { root = Json().Deserialize<Dictionary<string, object>>(text); }
            catch { throw new ScreenError(cut ? "Ответ Claude оборвался — слишком много сообщений на экране" : "Claude ответил не в том формате"); }
            object msgs;
            if (root == null || !root.TryGetValue("messages", out msgs) || !(msgs is ArrayList)) return list;
            foreach (object o in (ArrayList)msgs)
            {
                Dictionary<string, object> m = o as Dictionary<string, object>;
                if (m == null) continue;
                ScreenLine l = new ScreenLine();
                l.Text = Str(m, "text").Trim();
                l.Translation = Str(m, "translation").Trim();
                l.Team = Str(m, "team");
                object a;
                if (m.TryGetValue("avatar", out a) && a is ArrayList && ((ArrayList)a).Count == 4)
                {
                    int[] box = new int[4];
                    try { for (int i = 0; i < 4; i++) box[i] = Convert.ToInt32(((ArrayList)a)[i]); l.Box = box; } catch { l.Box = null; }
                }
                if (l.Text.Length > 0 || l.Translation.Length > 0) list.Add(l);
            }
            return list;
        }

        static string Str(Dictionary<string, object> m, string k) { object v; return m.TryGetValue(k, out v) && v != null ? Convert.ToString(v) : ""; }

        // ---- Кэш: одно и то же сообщение второй раз не переводится — перевод берётся из кэша, а в панели строка всё равно есть

        static readonly Dictionary<string, string> cache = new Dictionary<string, string>();
        static readonly List<string> recent = new List<string>();   // исходные тексты, свежие в конце

        static string CacheKey(string lang, string text) { return lang + "\n" + Regex.Replace(text.Trim().ToLowerInvariant(), "\\s+", " "); }

        public static List<string> Known(string lang)
        {
            List<string> l = new List<string>();
            lock (cache)
                for (int i = recent.Count - 1; i >= 0 && l.Count < 30; i--)
                    if (cache.ContainsKey(CacheKey(lang, recent[i]))) l.Add(recent[i]);
            return l;
        }

        // Пустой перевод (модель пропустила уже знакомое) — из кэша; новые переводы — в кэш
        public static void Merge(List<ScreenLine> lines, string lang)
        {
            lock (cache)
                foreach (ScreenLine l in lines)
                {
                    if (l.Text.Length == 0) continue;
                    string k = CacheKey(lang, l.Text), hit;
                    if (cache.TryGetValue(k, out hit)) { l.Translation = hit; l.Cached = true; continue; }
                    if (l.Translation.Length == 0) continue;
                    if (cache.Count > 500) { cache.Clear(); recent.Clear(); }
                    cache[k] = l.Translation;
                    recent.Remove(l.Text); recent.Add(l.Text);
                }
        }

        public static void ClearCache() { lock (cache) { cache.Clear(); recent.Clear(); } }

        // Весь путь без окон: снимок → картинка для модели → ответ → строки с иконками
        public static List<ScreenLine> Run(string key, Bitmap shot, string lang)
        {
            Size small = ResizedSize(shot.Width, shot.Height, MaxEdge, MaxTokens);
            string b64;
            using (Bitmap s = Resize(shot, small)) b64 = Convert.ToBase64String(Jpeg(s, 85));
            string body = BuildRequest(b64, small, lang, Known(lang));
            Interlocked.Increment(ref NetCalls);
            List<ScreenLine> lines = ParseResponse(Send(key, body));
            Merge(lines, lang);
            int icon = Theme.S(30) * 2;
            foreach (ScreenLine l in lines)
            {
                l.Area = ScaleBox(l.Box, small, shot.Size);
                l.Icon = l.Area.IsEmpty ? null : Crop(shot, l.Area, icon);
            }
            if (lines.Count > MaxRows) lines.RemoveRange(0, lines.Count - MaxRows);   // самые свежие — внизу
            return lines;
        }

        static Bitmap Resize(Bitmap src, Size to)
        {
            Bitmap b = new Bitmap(to.Width, to.Height, PixelFormat.Format24bppRgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(0, 0, to.Width, to.Height));
            }
            return b;
        }

        static byte[] Jpeg(Bitmap b, long quality)
        {
            ImageCodecInfo codec = null;
            foreach (ImageCodecInfo c in ImageCodecInfo.GetImageEncoders()) if (c.FormatID == ImageFormat.Jpeg.Guid) codec = c;
            using (MemoryStream ms = new MemoryStream())
            {
                if (codec == null) b.Save(ms, ImageFormat.Jpeg);
                else using (EncoderParameters p = new EncoderParameters(1)) { p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality); b.Save(ms, codec, p); }
                return ms.ToArray();
            }
        }

        // Anthropic Messages API без SDK: официальный C# SDK требует современный .NET, а Tunex собирается под .NET Framework 4
        static string PostClaude(string key, string json)
        {
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }   // TLS 1.2
            HttpWebRequest r = (HttpWebRequest)WebRequest.Create("https://api.anthropic.com/v1/messages");
            r.Method = "POST";
            r.ContentType = "application/json; charset=utf-8";
            r.Headers["x-api-key"] = key;
            r.Headers["anthropic-version"] = "2026-10-21";
            r.Timeout = 30000; r.ReadWriteTimeout = 30000;
            byte[] data = Encoding.UTF8.GetBytes(json);
            r.ContentLength = data.Length;
            try
            {
                using (Stream s = r.GetRequestStream()) s.Write(data, 0, data.Length);
                using (WebResponse resp = r.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) return sr.ReadToEnd();
            }
            catch (WebException ex)
            {
                HttpWebResponse hr = ex.Response as HttpWebResponse;
                if (hr == null) throw new ScreenError("Нет связи с Claude — проверьте интернет");
                string detail = "";
                try { using (StreamReader sr = new StreamReader(hr.GetResponseStream(), Encoding.UTF8)) detail = ErrorText(sr.ReadToEnd()); } catch { }
                throw new ScreenError(HttpError((int)hr.StatusCode, detail));
            }
        }

        public static string HttpError(int code, string detail)
        {
            if (code == 401 || code == 403) return "Ключ Claude не подошёл — проверьте его в настройках";
            if (code == 429) return "Слишком много запросов к Claude — подождите минуту";
            if (code == 529 || code >= 500) return "Claude сейчас перегружен — попробуйте ещё раз";
            if (detail.IndexOf("credit", StringComparison.OrdinalIgnoreCase) >= 0) return "На счёте Claude API закончились кредиты";
            return "Claude отклонил запрос (" + code + ")" + (detail.Length > 0 ? ": " + detail : "");
        }

        static string ErrorText(string json)
        {
            try
            {
                Dictionary<string, object> d = Json().Deserialize<Dictionary<string, object>>(json);
                object e; Dictionary<string, object> err;
                if (d != null && d.TryGetValue("error", out e) && (err = e as Dictionary<string, object>) != null)
                {
                    string m = Str(err, "message");
                    return m.Length > 160 ? m.Substring(0, 160) + "…" : m;
                }
            }
            catch { }
            return "";
        }

        // Место панели на экране
        public static Point Place(Rectangle screen, Size panel, int spot)
        {
            int m = Theme.S(16);
            int s = Math.Max(0, Math.Min(SpotNames.Length - 1, spot));
            bool right = s % 2 == 1;
            int x = right ? screen.Right - panel.Width - m : screen.Left + m;
            int y;
            if (s < 2) y = screen.Top + (screen.Height - panel.Height) / 2;
            else if (s < 4) y = screen.Top + m;
            else y = screen.Bottom - panel.Height - m - Theme.S(40);
            return new Point(x, y);
        }
    }

    class ScreenError : Exception { public ScreenError(string m) : base(m) { } }

    // Одно сообщение с экрана
    class ScreenLine
    {
        public string Text = "", Translation = "", Team = "";
        public int[] Box;              // рамка иконки в пикселях уменьшенной картинки (как вернула модель)
        public Rectangle Area;         // она же в пикселях полного снимка
        public Bitmap Icon;            // вырезанная иконка героя или null
        public bool Cached;            // перевод взят из кэша
    }

    // ---------------------------------------------------------------- Панель перевода: прозрачна для мыши, не берёт фокус, нет в Alt + Tab
    class ScreenPanelForm : Form
    {
        readonly List<ScreenLine> rows = new List<ScreenLine>();
        string status; Color statusColor;
        readonly System.Windows.Forms.Timer life = new System.Windows.Forms.Timer();
        Rectangle screen;

        public ScreenPanelForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            AllowTransparency = true;   // окно «слоистое» — без этого WS_EX_TRANSPARENT не пропускает клики
            BackColor = Theme.Bg;
            Width = Theme.S(360); Height = Theme.S(40);
            life.Tick += delegate { HidePanel(); };
        }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                // WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW, WS_EX_TOPMOST, WS_EX_TRANSPARENT, WS_EX_LAYERED: клики проходят в игру
                cp.ExStyle |= 0x08000000 | 0x80 | 0x8 | 0x20 | 0x80000;
                return cp;
            }
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84) { m.Result = (IntPtr)(-1); return; }   // WM_NCHITTEST → HTTRANSPARENT
            base.WndProc(ref m);
        }

        public int RowCount { get { return rows.Count; } }
        public string Status { get { return status; } }

        public void ShowStatus(Rectangle scr, string text, Color c, bool expire) { screen = scr; FreeRows(); status = text; statusColor = c; Present(expire ? ScreenTranslate.LifeSeconds : 40); }
        public void ShowStatus(Screen scr, string text, Color c, bool expire) { ShowStatus(scr.Bounds, text, c, expire); }

        public void ShowRows(Rectangle scr, List<ScreenLine> lines) { screen = scr; FreeRows(); status = null; rows.AddRange(lines); Present(ScreenTranslate.LifeSeconds); }
        public void ShowRows(Screen scr, List<ScreenLine> lines) { ShowRows(scr.Bounds, lines); }

        void Present(int seconds)
        {
            AppState s = App.Manager.State;
            Opacity = Math.Max(60, Math.Min(100, s.OverlayOpacity)) / 100.0;   // прозрачность — общая с оверлеем сети и памяти
            Height = Measure();
            Location = ScreenTranslate.Place(screen, Size, s.ChatPanelSpot);
            life.Stop(); life.Interval = seconds * 1000; life.Start();
            if (!Visible) Show();
            TopMost = true;
            Invalidate();
        }

        public void HidePanel() { life.Stop(); Hide(); FreeRows(); }

        void FreeRows() { foreach (ScreenLine l in rows) if (l.Icon != null) l.Icon.Dispose(); rows.Clear(); }

        int Pad { get { return Theme.S(10); } }
        int IconSize { get { return Theme.S(30); } }
        int TextLeft { get { return Pad + Theme.S(6) + IconSize + Theme.S(10); } }

        string Body(ScreenLine l) { return l.Translation.Length > 0 ? l.Translation : l.Text; }

        int RowHeight(ScreenLine l) { return Math.Max(IconSize, Theme.Measure(Body(l), Theme.FontSmall, Width - TextLeft - Pad).Height); }

        int Measure()
        {
            if (status != null) return Pad * 2 + Theme.Measure(status, Theme.FontSmall, Width - Pad * 2).Height;
            int h = Pad * 2;
            foreach (ScreenLine l in rows) h += RowHeight(l) + Theme.S(8);
            return h - Theme.S(8);
        }

        static Color TeamColor(string t) { return t == "orange" ? Color.FromArgb(240, 140, 43) : t == "blue" ? Color.FromArgb(74, 144, 226) : Color.Empty; }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Theme.Smooth(g);
            using (SolidBrush b = new SolidBrush(Theme.Bg)) g.FillRectangle(b, ClientRectangle);
            Theme.PaintCard(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Theme.Sf(8));
            if (status != null)
            {
                Theme.DrawText(g, status, Theme.FontSmall, statusColor, new Rectangle(Pad, Pad, Width - Pad * 2, Height - Pad * 2), TextFormatFlags.WordBreak);
                return;
            }
            int y = Pad;
            foreach (ScreenLine l in rows)
            {
                int h = RowHeight(l);
                Color team = TeamColor(l.Team);
                if (team != Color.Empty) Theme.FillRound(g, team, new RectangleF(Pad, y + Theme.S(2), Theme.S(3), h - Theme.S(4)), Theme.Sf(1.5f));
                Rectangle ic = new Rectangle(Pad + Theme.S(6), y + (Math.Min(h, Theme.S(48)) - IconSize) / 2, IconSize, IconSize);
                if (l.Icon != null)
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    using (GraphicsPath p = new GraphicsPath())
                    {
                        p.AddEllipse(ic);
                        Region old = g.Clip; g.SetClip(p); g.DrawImage(l.Icon, ic); g.Clip = old;
                    }
                }
                int tw = Width - TextLeft - Pad, th = Theme.Measure(Body(l), Theme.FontSmall, tw).Height;
                Theme.DrawText(g, Body(l), Theme.FontSmall, l.Translation.Length > 0 ? Theme.Text : Theme.Text2,
                    new Rectangle(TextLeft, y + Math.Max(0, (h - th) / 2), tw, th + Theme.S(2)), TextFormatFlags.WordBreak);
                y += h + Theme.S(8);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { life.Dispose(); FreeRows(); }
            base.Dispose(disposing);
        }
    }
}
