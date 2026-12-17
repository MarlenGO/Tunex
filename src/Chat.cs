using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Tunex
{
    // ---------------------------------------------------------------- Чат-переводчик для Deadlock
    // Игра с параметром запуска -condebug пишет консоль (и чат) в <папка игры>\game\citadel\console.log.
    // Tunex дочитывает только новые строки, ищет в них сообщения чата регуляркой из настроек,
    // переводит их через Gemini или Claude и показывает в прозрачном для кликов окошке поверх игры.
    // Нагрузка: выключен — ничего (нет наблюдателя, таймера, клавиши); включён — одна проверка размера файла раз в 2 секунды.
    static class ChatModule
    {
        public const int DeadlockAppId = 1422450;
        // Сервис перевода на выбор, у каждого свой ключ
        public static readonly string[] Providers = { "gemini", "claude" };
        public static readonly string[] ProviderNames = { "Gemini", "Claude" };
        public const string DefaultModel = "gemini-3.5-flash-lite";   // самая быстрая и дешёвая стабильная модель Gemini (декабрь 2026)
        public const string ClaudeModel = "claude-opus-5-5";          // текущая основная модель Claude
        public const string ScreenModel = "claude-haiku-5-5";         // режим снимка экрана: быстрая и дешёвая модель с распознаванием картинок

        // В режиме снимка экрана всё идёт через Claude; в режиме лога — через выбранный сервис
        public static bool IsClaude(AppState st) { return ScreenMode(st) || st.ChatProvider == "claude"; }
        public static string ProviderName(AppState st) { return IsClaude(st) ? "Claude" : "Gemini"; }
        public static string StoredKey(AppState st) { return IsClaude(st) ? st.ChatClaudeKey : st.ChatKey; }

        // Настроить переводчик на выбранный сервис: функция запроса, ключ, модель
        public static void Configure(ChatTranslator t, AppState st)
        {
            bool claude = IsClaude(st);
            t.Send = claude ? (ChatTranslator.SendFunc)SendToClaude : SendToGemini;
            t.Key = Unprotect(StoredKey(st));
            t.Model = ScreenMode(st) ? ScreenModel : claude ? ClaudeModel : (string.IsNullOrEmpty(st.ChatModel) ? DefaultModel : st.ChatModel);
        }

        // Стандартный шаблон: необязательное время в начале, метка канала в квадратных скобках ([ALL], [TEAM], [Allies]…), имя, двоеточие, сообщение.
        // Переводы строк в поле шаблона не учитываются — длинный шаблон можно разбить на строки.
        public const string DefaultPattern = @"^(?:.*?\s)?\[(?:all|team|allies|party|все|команда)[^\]]*\]\s*(?<name>[^:\r\n]{1,48}?)\s*:\s*(?<message>.+?)\s*$";

        // Режим: по снимку экрана (по умолчанию) или чтение console.log
        public static bool ScreenMode(AppState st) { return st.ChatMode != "log"; }

        // Язык перевода входящих: «на русский», «на казахский»…
        public static readonly string[] Langs = { "русский", "казахский", "английский", "украинский" };
        public static readonly string[] LangNames = { "Русский", "Казахский", "Английский", "Украинский" };
        public static int LangIndex(string l) { int i = Array.IndexOf(Langs, l); return i < 0 ? 0 : i; }

        public static string IncomingPrompt(string lang) { return "Переведи сообщение из игрового чата на " + (string.IsNullOrEmpty(lang) ? "русский" : lang) + " язык. Выведи только перевод, без пояснений и кавычек."; }
        public const string OutgoingPrompt = "Переведи сообщение игрока (на русском или казахском) на английский язык для игрового чата. Выведи только перевод, без пояснений и кавычек.";

        // ---- Шаблон

        public static string Pattern(AppState st) { return string.IsNullOrEmpty(st.ChatPattern) ? DefaultPattern : st.ChatPattern; }
        public static void ResetPattern(AppState st) { st.ChatPattern = null; current = null; }

        static Regex current; static string currentText;

        // Готовая регулярка; ошибка в шаблоне — null и текст ошибки
        public static Regex Compile(string pattern, out string error)
        {
            error = null;
            string p = (pattern ?? "").Replace("\r", "").Replace("\n", "");
            if (p.Trim().Length == 0) { error = "Шаблон пустой"; return null; }
            try
            {
                Regex r = new Regex(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
                List<string> names = new List<string>(r.GetGroupNames());
                if (!names.Contains("message")) { error = "В шаблоне нет группы (?<message>...)"; return null; }
                return r;
            }
            catch (ArgumentException ex) { error = "Ошибка в шаблоне: " + ex.Message; return null; }
        }

        // Шаблон из настроек; если он испорчен — стандартный, чтобы чтение чата не ломалось
        public static Regex Active()
        {
            string p = Pattern(App.Manager.State);
            Regex r = current;
            if (r != null && currentText == p) return r;
            string err;
            r = Compile(p, out err) ?? Compile(DefaultPattern, out err);
            current = r; currentText = p;
            return r;
        }

        static readonly Regex Invisible = new Regex("[\u200b-\u200f\u202a-\u202e\u2060\u3164\uff60\ufeff]");

        public static bool Parse(Regex re, string line, out string name, out string message)
        {
            name = message = null;
            if (re == null || string.IsNullOrEmpty(line)) return false;
            Match m;
            try { m = re.Match(line); } catch (RegexMatchTimeoutException) { return false; }
            if (!m.Success) return false;
            message = Invisible.Replace(m.Groups["message"].Value, "").Trim();
            Group g = m.Groups["name"];
            name = g != null && g.Success ? Invisible.Replace(g.Value, "").Trim() : "";
            return message.Length > 0;
        }

        // ---- Ключи Gemini и Claude: хранятся зашифрованным Windows (DPAPI, только для этого пользователя)

        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Tunex.ChatTranslator");

        public static string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return null;
            return Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.CurrentUser));
        }

        public static string Unprotect(string stored)
        {
            if (string.IsNullOrEmpty(stored)) return null;
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored), Entropy, DataProtectionScope.CurrentUser)); }
            catch { return null; }
        }

        // ---- Папка Deadlock и лог

        // Ищет Deadlock во всех библиотеках Steam: по манифесту appmanifest_1422450.acf (installdir), иначе steamapps\common\Deadlock
        public static string FindDeadlock(List<string> libraries)
        {
            foreach (string lib in libraries)
            {
                string apps = Path.Combine(lib, "steamapps");
                string acf = Path.Combine(apps, "appmanifest_" + DeadlockAppId + ".acf");
                try
                {
                    if (File.Exists(acf))
                    {
                        Match m = Regex.Match(File.ReadAllText(acf, Encoding.UTF8), "\"installdir\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
                        if (m.Success)
                        {
                            string d = Path.Combine(Path.Combine(apps, "common"), m.Groups[1].Value);
                            if (Directory.Exists(d)) return d;
                        }
                    }
                    string guess = Path.Combine(apps, @"common\Deadlock");
                    if (Directory.Exists(guess)) return guess;
                }
                catch { }
            }
            return null;
        }

        public static string DefaultLog(string gameDir) { return Path.Combine(gameDir, @"game\citadel\console.log"); }

        // Последние строки лога — для кнопки «Проверить на логе». Читается только хвост файла
        public static List<string> LastLines(string path, int count)
        {
            List<string> l = new List<string>();
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long take = Math.Min(fs.Length, 256 * 1024);
                fs.Seek(fs.Length - take, SeekOrigin.Begin);
                byte[] buf = new byte[take];
                int read = 0;
                while (read < take) { int n = fs.Read(buf, read, (int)take - read); if (n <= 0) break; read += n; }
                string text = Encoding.UTF8.GetString(buf, 0, read);
                string[] lines = text.Split('\n');
                int start = take < fs.Length ? 1 : 0;   // первая строка обрезана посередине
                for (int i = start; i < lines.Length; i++) { string s = lines[i].TrimEnd('\r'); if (s.Trim().Length > 0) l.Add(s); }
            }
            if (l.Count > count) l.RemoveRange(0, l.Count - count);
            return l;
        }

        // ---- Работа модуля

        static readonly object sync = new object();
        static LogTail tail;
        static FileSystemWatcher watcher;
        static System.Threading.Timer timer;
        static bool pumping, searched;
        static string searchedDir;
        static int lines, matched;
        public static Control Ui;   // окно Tunex: через него сообщения попадают в поток интерфейса
        public static readonly ChatTranslator Translator = new ChatTranslator();
        public static bool LastFailed;   // последний перевод не удался (нет ключа, нет связи)

        public static bool Running { get { return timer != null; } }
        public static bool WatcherActive { get { return watcher != null; } }


        // Настройки поменялись: включили — начать следить за логом, выключили — всё освободить
        public static void Apply()
        {
            AppState st = App.Manager.State;
            lock (sync)
            {
                if (!st.ChatOn || ScreenMode(st)) { StopLocked(); return; }   // в режиме снимка экрана лог не читается
                if (timer == null) timer = new System.Threading.Timer(delegate { Pump(); }, null, 300, 2000);
                // Путь к логу мог поменяться — начать заново с конца нового файла
                string want = LogPath(st, false);
                if (tail != null && (want == null || !string.Equals(tail.Path, want, StringComparison.OrdinalIgnoreCase))) DropTail();
            }
        }

        public static void Stop() { lock (sync) StopLocked(); }

        static void StopLocked()
        {
            if (timer != null) { timer.Dispose(); timer = null; }
            DropTail();
            lines = matched = 0;
            ChatOverlay.Close();
        }

        static void DropTail()
        {
            if (watcher != null) { try { watcher.EnableRaisingEvents = false; watcher.Dispose(); } catch { } watcher = null; }
            tail = null;
        }

        // Путь к логу: найденный раньше, стандартный, иначе (один раз за сессию) поиск console.log по папке игры
        public static string LogPath(AppState st, bool allowSearch)
        {
            if (!string.IsNullOrEmpty(st.ChatLogPath) && File.Exists(st.ChatLogPath)
                && (string.IsNullOrEmpty(st.ChatGameDir) || st.ChatLogPath.StartsWith(st.ChatGameDir, StringComparison.OrdinalIgnoreCase))) return st.ChatLogPath;
            if (string.IsNullOrEmpty(st.ChatGameDir) || !Directory.Exists(st.ChatGameDir)) return null;
            string def = DefaultLog(st.ChatGameDir);
            if (File.Exists(def)) return def;
            if (!allowSearch || (searched && searchedDir == st.ChatGameDir)) return null;
            searched = true; searchedDir = st.ChatGameDir;
            try
            {
                string[] found = Directory.GetFiles(st.ChatGameDir, "console.log", SearchOption.AllDirectories);
                if (found.Length > 0) { st.ChatLogPath = found[0]; st.Save(); return found[0]; }
            }
            catch { }
            return null;
        }

        // Раз в 2 секунды и по сигналу наблюдателя: дочитать новые строки
        static void Pump()
        {
            lock (sync) { if (pumping || timer == null) return; pumping = true; }
            try
            {
                AppState st = App.Manager.State;
                LogTail t = tail;
                if (t == null)
                {
                    string p = LogPath(st, true);
                    if (p == null) return;
                    t = new LogTail(p, true);
                    lock (sync)
                    {
                        if (timer == null) return;
                        tail = t;
                        try
                        {
                            watcher = new FileSystemWatcher(Path.GetDirectoryName(p), Path.GetFileName(p));
                            watcher.NotifyFilter = NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.FileName;
                            FileSystemEventHandler h = delegate { ThreadPool.QueueUserWorkItem(delegate { Pump(); }); };
                            watcher.Changed += h; watcher.Created += h;
                            watcher.EnableRaisingEvents = true;
                        }
                        catch { watcher = null; }   // без наблюдателя хватит и таймера
                    }
                    return;
                }
                List<string> fresh;
                try { fresh = t.ReadNew(); } catch { return; }
                if (fresh.Count == 0) return;
                Regex re = Active();
                foreach (string line in fresh)
                {
                    Interlocked.Increment(ref lines);
                    string name, msg;
                    if (!Parse(re, line, out name, out msg)) continue;
                    Interlocked.Increment(ref matched);
                    Incoming(name, msg);
                }
            }
            finally { lock (sync) pumping = false; }
        }

        static void Incoming(string name, string msg)
        {
            AppState st = App.Manager.State;
            Configure(Translator, st);
            Translator.Enqueue(msg, IncomingPrompt(st.ChatLang), delegate(string text, bool ok)
            {
                LastFailed = !ok;
                Control ui = Ui;
                if (ui == null || !ui.IsHandleCreated) return;
                try { ui.BeginInvoke(new Action(delegate { if (Running) ChatOverlay.Add(name, text, ok); })); } catch { }
            });
        }

        public static string Status()
        {
            AppState st = App.Manager.State;
            if (!st.ChatOn) return "Выключен";
            if (ScreenMode(st))
            {
                if (string.IsNullOrEmpty(st.ChatClaudeKey)) return "Нужен ключ Claude API";
                if (!MainForm.ScreenHotkeyOk) return "Клавиши " + Hotkeys.Get(st, Hotkeys.Slot.Screen) + " заняты другой программой";
                return "Готов: в игре нажмите " + Hotkeys.Get(st, Hotkeys.Slot.Screen) + ScreenTranslate.LastInfo;
            }
            LogTail t = tail;
            if (t == null || !File.Exists(t.Path)) return "Лог не найден" + (string.IsNullOrEmpty(st.ChatGameDir) ? " — укажите папку Deadlock" : "");
            int n = lines, m = matched;
            string s = n == 0 ? "Лог найден, жду первое сообщение в чате" : "Получено " + n + " сообщений за сессию, из них распознано регуляркой " + m;
            if (m > 0 && LastFailed) s += " · перевод недоступен";
            return s;
        }

        // ---- Gemini

        static string SendToGemini(string key, string model, string system, string text)
        {
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }   // TLS 1.2
            HttpWebRequest r = (HttpWebRequest)WebRequest.Create("https://generativelanguage.googleapis.com/v1beta/models/" + Uri.EscapeDataString(model) + ":generateContent");
            r.Method = "POST";
            r.ContentType = "application/json; charset=utf-8";
            r.Headers["x-goog-api-key"] = key;
            r.Timeout = 10000; r.ReadWriteTimeout = 10000;
            JavaScriptSerializer js = new JavaScriptSerializer();
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["systemInstruction"] = Parts(system, null);
            body["contents"] = new object[] { Parts(text, "user") };
            Dictionary<string, object> cfg = new Dictionary<string, object>();
            cfg["maxOutputTokens"] = 1024;
            body["generationConfig"] = cfg;
            byte[] data = Encoding.UTF8.GetBytes(js.Serialize(body));
            r.ContentLength = data.Length;
            using (Stream s = r.GetRequestStream()) s.Write(data, 0, data.Length);
            string json;
            using (WebResponse resp = r.GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) json = sr.ReadToEnd();
            return ParseGemini(json);
        }

        static Dictionary<string, object> Parts(string text, string role)
        {
            Dictionary<string, object> part = new Dictionary<string, object>(); part["text"] = text;
            Dictionary<string, object> c = new Dictionary<string, object>();
            if (role != null) c["role"] = role;
            c["parts"] = new object[] { part };
            return c;
        }

        // ---- Claude (Anthropic Messages API). Официальный C# SDK требует современный .NET и NuGet,
        // а Tunex собирается встроенным csc под .NET Framework 4 — поэтому запрос собирается вручную

        static string SendToClaude(string key, string model, string system, string text)
        {
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }   // TLS 1.2
            HttpWebRequest r = (HttpWebRequest)WebRequest.Create("https://api.anthropic.com/v1/messages");
            r.Method = "POST";
            r.ContentType = "application/json; charset=utf-8";
            r.Headers["x-api-key"] = key;
            r.Headers["anthropic-version"] = "2026-10-21";
            bool haiku = model.StartsWith("claude-haiku", StringComparison.Ordinal);   // у Haiku нет запасной модели на сервере
            if (!haiku) r.Headers["anthropic-beta"] = "server-side-fallback-2026-07-01";   // отказ фильтра безопасности — сервер сам повторит на запасной модели
            r.Timeout = 30000; r.ReadWriteTimeout = 30000;
            Dictionary<string, object> body = new Dictionary<string, object>();
            body["model"] = model;
            body["max_tokens"] = 2048;   // короткий перевод; запас — на размышления модели
            body["system"] = system;
            Dictionary<string, object> msg = new Dictionary<string, object>();
            msg["role"] = "user"; msg["content"] = text;
            body["messages"] = new object[] { msg };
            Dictionary<string, object> cfg = new Dictionary<string, object>();
            cfg["effort"] = "low";   // перевод реплики — простая задача: меньше размышлений, быстрее ответ
            body["output_config"] = cfg;
            if (!haiku) body["fallbacks"] = "default";
            byte[] data = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(body));
            r.ContentLength = data.Length;
            using (Stream s = r.GetRequestStream()) s.Write(data, 0, data.Length);
            string json;
            using (WebResponse resp = r.GetResponse())
            using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8)) json = sr.ReadToEnd();
            return ParseClaude(json);
        }

        // Ответ Messages API: склеить блоки content[] с type = "text" (блоки размышлений пропускаются).
        // Отказ модели (stop_reason = "refusal") или ошибка — null: тогда показывается оригинал
        public static string ParseClaude(string json)
        {
            Dictionary<string, object> d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            object stop, content;
            if (d == null || !d.TryGetValue("content", out content) || !(content is System.Collections.ArrayList)) return null;
            if (d.TryGetValue("stop_reason", out stop) && Convert.ToString(stop) == "refusal") return null;
            StringBuilder sb = new StringBuilder();
            foreach (object o in (System.Collections.ArrayList)content)
            {
                Dictionary<string, object> b = o as Dictionary<string, object>;
                object type, t;
                if (b == null || !b.TryGetValue("type", out type) || Convert.ToString(type) != "text" || !b.TryGetValue("text", out t)) continue;
                sb.Append(Convert.ToString(t));
            }
            string s = sb.ToString().Trim();
            return s.Length == 0 ? null : s;
        }

        // Ответ generateContent: candidates[0].content.parts[*].text (части с размышлениями модели пропускаются)
        public static string ParseGemini(string json)
        {
            Dictionary<string, object> d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            object cands;
            if (d == null || !d.TryGetValue("candidates", out cands) || !(cands is System.Collections.ArrayList) || ((System.Collections.ArrayList)cands).Count == 0) return null;
            Dictionary<string, object> c0 = ((System.Collections.ArrayList)cands)[0] as Dictionary<string, object>;
            object content, parts;
            if (c0 == null || !c0.TryGetValue("content", out content) || !(content is Dictionary<string, object>)) return null;
            if (!((Dictionary<string, object>)content).TryGetValue("parts", out parts) || !(parts is System.Collections.ArrayList)) return null;
            StringBuilder sb = new StringBuilder();
            foreach (object o in (System.Collections.ArrayList)parts)
            {
                Dictionary<string, object> p = o as Dictionary<string, object>;
                object t, th;
                if (p == null || !p.TryGetValue("text", out t)) continue;
                if (p.TryGetValue("thought", out th) && th is bool && (bool)th) continue;
                sb.Append(Convert.ToString(t));
            }
            string s = sb.ToString().Trim();
            return s.Length == 0 ? null : s;
        }
    }

    // ---------------------------------------------------------------- Дочитывание лога «как tail -f»
    // Помнит позицию в байтах, читает только то, что дописано после неё. Файл целиком в памяти не держит.
    class LogTail
    {
        public readonly string Path;
        long pos;
        readonly Decoder dec = new UTF8Encoding(false).GetDecoder();
        readonly StringBuilder partial = new StringBuilder();

        // fromEnd — пропустить то, что уже было в файле: старые сообщения не показываем
        public LogTail(string path, bool fromEnd)
        {
            Path = path;
            try { if (fromEnd && File.Exists(path)) pos = new FileInfo(path).Length; } catch { }
        }

        public long Position { get { return pos; } }

        public List<string> ReadNew()
        {
            List<string> result = new List<string>();
            if (!File.Exists(Path)) return result;
            using (FileStream fs = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long len = fs.Length;
                if (len < pos) { pos = 0; partial.Length = 0; dec.Reset(); }   // игра пересоздала файл — новый лог с начала
                if (len == pos) return result;
                if (len - pos > 1024 * 1024) { pos = len - 1024 * 1024; partial.Length = 0; dec.Reset(); }   // слишком много сразу — только свежий хвост
                fs.Seek(pos, SeekOrigin.Begin);
                byte[] buf = new byte[64 * 1024];
                char[] chars = new char[buf.Length + 8];
                while (pos < len)
                {
                    int n = fs.Read(buf, 0, (int)Math.Min(buf.Length, len - pos));
                    if (n <= 0) break;
                    pos += n;
                    int c = dec.GetChars(buf, 0, n, chars, 0, false);
                    for (int i = 0; i < c; i++)
                    {
                        char ch = chars[i];
                        if (ch == '\n')
                        {
                            string s = partial.ToString().TrimEnd('\r');
                            partial.Length = 0;
                            if (s.Length > 0) result.Add(s);
                        }
                        else if (partial.Length < 8192) partial.Append(ch);
                    }
                }
            }
            return result;
        }
    }

    // ---------------------------------------------------------------- Перевод: очередь, кэш фраз на сессию
    class ChatTranslator
    {
        public delegate string SendFunc(string key, string model, string system, string text);
        public SendFunc Send;
        public string Key, Model = ChatModule.DefaultModel;
        public int NetCalls;

        readonly Dictionary<string, string> cache = new Dictionary<string, string>();
        readonly Queue<KeyValuePair<string[], Action<string, bool>>> queue = new Queue<KeyValuePair<string[], Action<string, bool>>>();
        bool busy;

        // Синхронно (вызывается из фонового потока). Не удалось — исходный текст и ok = false
        public string Translate(string text, string system, out bool ok)
        {
            string k = system + "\n" + text;
            lock (cache) { string hit; if (cache.TryGetValue(k, out hit)) { ok = true; return hit; } }
            ok = false;
            string key = Key;
            if (string.IsNullOrEmpty(key) || Send == null) return text;
            string res = null;
            try { Interlocked.Increment(ref NetCalls); res = Send(key, Model, system, text); } catch { res = null; }
            if (string.IsNullOrEmpty(res)) return text;
            lock (cache) { if (cache.Count > 2000) cache.Clear(); cache[k] = res; }
            ok = true;
            return res;
        }

        // Асинхронно, по одному запросу за раз: одинаковые фразы подряд берутся из кэша, а чтение лога не ждёт сети
        public void Enqueue(string text, string system, Action<string, bool> done)
        {
            lock (queue)
            {
                if (queue.Count > 20) queue.Dequeue();   // чат завалили сообщениями — старые не ждём
                queue.Enqueue(new KeyValuePair<string[], Action<string, bool>>(new string[] { text, system }, done));
                if (busy) return;
                busy = true;
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                while (true)
                {
                    KeyValuePair<string[], Action<string, bool>> job;
                    lock (queue) { if (queue.Count == 0) { busy = false; return; } job = queue.Dequeue(); }
                    bool ok; string r = Translate(job.Key[0], job.Key[1], out ok);
                    try { job.Value(r, ok); } catch { }
                }
            });
        }

        public void ClearCache() { lock (cache) cache.Clear(); }
    }

    // ---------------------------------------------------------------- Оверлей чата: прозрачен для мыши, не берёт фокус, нет в Alt + Tab
    static class ChatOverlay
    {
        static ChatOverlayForm form;   // создаётся при первом сообщении и дальше переиспользуется
        public static bool Created { get { return form != null; } }
        public static bool Visible { get { return form != null && form.Visible; } }

        public static void Add(string name, string text, bool ok)
        {
            if (form == null) form = new ChatOverlayForm();
            form.Add(name, text, ok);
        }

        public static void Apply() { if (form != null && form.Visible) form.Place(); }

        public static void Close() { ChatOverlayForm f = form; form = null; if (f == null) return; try { if (f.InvokeRequired) f.BeginInvoke(new Action(f.Dispose)); else f.Dispose(); } catch { } }
    }

    class ChatOverlayForm : Form
    {
        class Line { public string Name, Text; public bool Ok; public DateTime At; }
        const int MaxLines = 5, LifeSeconds = 9;
        readonly List<Line> items = new List<Line>();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();

        public ChatOverlayForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            AllowTransparency = true;   // окно «слоистое» — без этого WS_EX_TRANSPARENT не пропускает клики
            BackColor = Theme.Bg;
            Width = Theme.S(380); Height = Theme.S(40);
            timer.Interval = 1000;
            timer.Tick += delegate { Expire(); };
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

        public void Add(string name, string text, bool ok)
        {
            Line l = new Line(); l.Name = name; l.Text = text; l.Ok = ok; l.At = DateTime.Now;
            items.Add(l);
            while (items.Count > MaxLines) items.RemoveAt(0);
            Place();
            if (!Visible) Show();
            TopMost = true;
            timer.Start();
            Invalidate();
        }

        void Expire()
        {
            DateTime now = DateTime.Now;
            int before = items.Count;
            items.RemoveAll(delegate(Line l) { return (now - l.At).TotalSeconds >= LifeSeconds; });
            if (items.Count == 0) { timer.Stop(); Hide(); return; }   // нечего показывать — окно скрыто, таймер стоит
            if (items.Count != before) { Place(); Invalidate(); }
        }

        int Pad { get { return Theme.S(10); } }

        string Prefix(Line l) { return string.IsNullOrEmpty(l.Name) ? "" : "[" + l.Name + "]: "; }
        string Body(Line l) { return l.Ok ? l.Text : l.Text + "  · перевод недоступен"; }

        int LineHeight(Line l, int w)
        {
            int pw = Theme.Measure(Prefix(l), Theme.FontSmallBold).Width;
            return Math.Max(Theme.Measure("Ag", Theme.FontSmall).Height, Theme.Measure(Body(l), Theme.FontSmall, Math.Max(Theme.S(60), w - pw)).Height);
        }

        public void Place()
        {
            AppState s = App.Manager.State;
            Opacity = Math.Max(60, Math.Min(100, s.OverlayOpacity)) / 100.0;   // прозрачность — та же, что у оверлея сети и памяти
            int w = Width - Pad * 2, h = Pad * 2;
            foreach (Line l in items) h += LineHeight(l, w) + Theme.S(4);
            Height = Math.Max(Theme.S(30), h - Theme.S(4));
            Overlay.Place(this, s.ChatCorner, Overlay.Visible && s.OverlayCorner == s.ChatCorner ? Overlay.FormHeight + Theme.S(8) : 0);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Theme.Smooth(g);
            using (SolidBrush b = new SolidBrush(Theme.Bg)) g.FillRectangle(b, ClientRectangle);
            Theme.PaintCard(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Theme.Sf(8));
            int w = Width - Pad * 2, y = Pad;
            foreach (Line l in items)
            {
                string pre = Prefix(l);
                int pw = Theme.Measure(pre, Theme.FontSmallBold).Width;
                int h = LineHeight(l, w);
                if (pw > 0) Theme.DrawText(g, pre, Theme.FontSmallBold, Theme.Accent, new Rectangle(Pad, y, pw + 2, h), TextFormatFlags.Left);
                Theme.DrawText(g, Body(l), Theme.FontSmall, l.Ok ? Theme.Text : Theme.Text2, new Rectangle(Pad + pw, y, w - pw, h), TextFormatFlags.WordBreak);
                y += h + Theme.S(4);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }

    // ---------------------------------------------------------------- Быстрый перевод своей реплики: хоткей → пишешь → Enter → английский в буфере обмена
    class QuickTranslateForm : Form
    {
        static QuickTranslateForm open;
        readonly DarkTextBox box;
        string hint = "Enter — перевести на английский и скопировать · Esc — закрыть";
        Color hintColor = Theme.Text3;
        bool busy;

        public static void Open()
        {
            if (!App.Manager.State.ChatOn) return;
            if (open == null || open.IsDisposed) open = new QuickTranslateForm();
            open.ShowAndFocus();
        }

        QuickTranslateForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Theme.Bg;
            DoubleBuffered = true;
            Size = new Size(Theme.S(460), Theme.S(92));
            box = new DarkTextBox(Width - Theme.S(28), "Сообщение на русском или казахском");
            box.Location = new Point(Theme.S(14), Theme.S(14));
            box.Submit += Go;
            Controls.Add(box);
            Deactivate += delegate { if (!busy) Hide(); };
        }

        void ShowAndFocus()
        {
            Screen scr = Screen.FromPoint(Cursor.Position);
            Rectangle wa = scr.Bounds;
            Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + wa.Height / 3);
            box.Text = ""; hint = "Enter — перевести на английский и скопировать · Esc — закрыть"; hintColor = Theme.Text3; busy = false;
            Show(); Activate(); box.Box.Focus();
            Invalidate();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; Hide(); return; }
            base.OnKeyDown(e);
        }

        void Go()
        {
            string text = box.Text.Trim();
            if (text.Length == 0 || busy) return;
            AppState st = App.Manager.State;
            ChatTranslator t = ChatModule.Translator;
            ChatModule.Configure(t, st);
            string svc = ChatModule.ProviderName(st);
            if (string.IsNullOrEmpty(t.Key)) { SetHint("Перевод недоступен: в настройках не задан ключ " + svc, Theme.Orange); return; }
            busy = true; SetHint("Перевожу…", Theme.Text2);
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok; string r = t.Translate(text, ChatModule.OutgoingPrompt, out ok);
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        busy = false;
                        if (!ok) { SetHint("Перевод недоступен: нет связи с " + svc + " или ключ неверный", Theme.Orange); return; }
                        try { Clipboard.SetText(r); } catch { SetHint("Не удалось скопировать в буфер обмена", Theme.Orange); return; }
                        Hide();
                    }));
                }
                catch { }
            });
        }

        void SetHint(string s, Color c) { hint = s; hintColor = c; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; Theme.Smooth(g);
            Theme.PaintCard(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Theme.CardRadius);
            Theme.DrawText(g, hint, Theme.FontSmall, hintColor, new Rectangle(Theme.S(16), box.Bottom + Theme.S(8), Width - Theme.S(32), Theme.S(20)), TextFormatFlags.EndEllipsis);
        }
    }
}
