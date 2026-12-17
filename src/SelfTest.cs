using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace Tunex
{
    // Проверка движка: применить → сохранить → откатить → «вернуть всё». Запуск: Tunex.exe --selftest отчёт.txt
    // Состояние пишется во временную папку (переменная TUNEX_STATE_DIR), настоящий журнал не трогается.
    static class SelfTest
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr WindowFromPoint(System.Drawing.Point p);

        public static void Run(string reportPath)
        {
            StringBuilder log = new StringBuilder();
            int fails = 0;
            Action<bool, string> check = delegate(bool ok, string what) { log.AppendLine((ok ? "OK    " : "FAIL  ") + what); if (!ok) fails++; };
            try
            {
                SensorService sensors = new SensorService();
                TweakManager m = new TweakManager(new AppState(), sensors);
                App.Manager = m;

                // 1. Обычная настройка реестра
                Tweak t = Catalog.Resolve("system.transparency");
                bool before = t.ReadEnabled();
                string rawBefore = Convert.ToString(Reg.Get("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency"));
                m.SetPending(t, !before);
                check(m.PendingCount == 1, "изменение попало в список несохранённых");
                JournalEntry e;
                List<string> errors = m.ApplyPending(out e);
                check(errors.Count == 0, "применено без ошибок " + string.Join("; ", errors.ToArray()));
                check(t.ReadEnabled() == !before, "состояние переключилось");
                check(m.State.Journal.Count == 1 && m.State.Originals.ContainsKey(t.Id), "запись в журнале и исходное значение сохранены");

                AppState reloaded = AppState.Load();
                check(reloaded.Journal.Count == 1 && reloaded.Journal[0].Items[0].TweakId == t.Id, "журнал сохранился на диск и читается обратно");

                m.Undo(e);
                string rawAfter = Convert.ToString(Reg.Get("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency"));
                check(t.ReadEnabled() == before && rawAfter == rawBefore, "откат вернул точное значение («" + rawBefore + "»)");

                // 2. «Вернуть всё» после двух изменений
                m.ApplyToggleNow(t, !before);
                Tweak mouse = Catalog.Resolve("game.mouse");
                string mouseSnap = mouse.Capture();
                bool reboot;
                m.RestoreAllOriginals(out reboot);
                check(t.ReadEnabled() == before, "«вернуть всё» восстановило исходное значение");
                check(mouse.Capture() == mouseSnap, "мышь не тронута");

                // Бэкапы: снимок → изменение → видно отличие → восстановление → снова совпадает, а восстановление попало в журнал
                {
                    System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                    BackupFile bk = Backups.Create("manual", "Вручную");
                    long ms = sw.ElapsedMilliseconds;
                    check(bk.Items.Count > 10 && File.Exists(bk.Path), "бэкап сохранён: настроек " + bk.Items.Count + ", включено " + bk.OnCount + ", за " + ms + " мс");
                    bool tb = t.ReadEnabled();
                    m.ApplyToggleNow(t, !tb);
                    List<BackupItem> diff = Backups.Diff(bk, Backups.Current());
                    check(diff.Count == 1 && diff[0].Id == t.Id, "после изменения бэкап отличается на 1 настройку: " + diff.Count);
                    JournalEntry re; bool rb;
                    List<string> rerr = Backups.Restore(bk, out re, out rb);
                    m.CommitFromUi(re);
                    check(rerr.Count == 0 && t.ReadEnabled() == tb && Backups.Diff(bk, Backups.Current()).Count == 0, "восстановление вернуло настройку " + string.Join("; ", rerr.ToArray()));
                    check(m.State.Journal[0].Title.StartsWith("Восстановлен бэкап"), "восстановление записано в журнал: «" + m.State.Journal[0].Title + "»");
                    check(Backups.List().Count >= 2, "перед восстановлением сделан бэкап «Перед восстановлением»: всего " + Backups.List().Count);
                    Backups.EnsureOriginal();
                    check(Backups.Original() != null, "«Как было до Tunex» запомнено");
                }

                // Замер FPS: подсчёт на искусственных кадрах (ровные 100 FPS и три рывка по 80 мс)
                {
                    List<float> ms = new List<float>();
                    for (int i = 0; i < 6000; i++) ms.Add(i % 2000 == 1000 ? 80f : 10f);
                    FpsRun fr = FpsRun.Compute("test", ms.ToArray());
                    check(fr != null && Math.Abs(fr.Avg - 99.65f) < 0.1f && fr.Stutters == 3 && Math.Abs(fr.Low1 - 100) < 0.5f && fr.Graph.Length >= 50,
                        "замер FPS считается: средний " + (fr != null ? fr.Avg.ToString("0.0") : "—") + ", рывков " + (fr != null ? fr.Stutters : -1));
                    check(FpsCapture.IsNotGame("C:\\x\\msedge.exe") && FpsCapture.IsNotGame("Tunex.exe") && !FpsCapture.IsNotGame("cs2.exe"), "браузеры и сам Tunex не считаются игрой");
                    log.AppendLine("      PresentMon скачан: " + PresentMon.Installed);
                }

                // Автообновление: номера версий, ответ GitHub, подмена файла (на копии во временной папке, без интернета)
                {
                    check(Updater.Parse("v0.2") > Updater.Parse("0.1") && Updater.Parse("v1.0.1") > Updater.Parse("1.0") && Updater.Parse("0.1") == Updater.Parse("v0.1.0") && Updater.Parse("beta") == null,
                        "номера версий сравниваются: v0.2 > 0.1, v1.0.1 > 1.0");
                    string dir = Path.Combine(Path.GetTempPath(), "tunex-update-test");
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                    Directory.CreateDirectory(dir);
                    string exe = Path.Combine(dir, "Tunex.exe"), src = Path.Combine(dir, "release.bin");
                    File.WriteAllText(exe, "MZ old version");
                    File.WriteAllText(src, "MZ new version 0.2");
                    string json = "{\"tag_name\":\"v0.2\",\"html_url\":\"https://github.com/x/y/releases/tag/v0.2\",\"body\":\"Что нового\",\"assets\":[{\"name\":\"notes.txt\",\"size\":5,\"browser_download_url\":\"x\"},{\"name\":\"Tunex.exe\",\"size\":"
                        + new FileInfo(src).Length + ",\"browser_download_url\":\"" + new Uri(src).AbsoluteUri + "\"}]}";
                    ReleaseInfo ri = Updater.ParseRelease(json);
                    check(ri != null && ri.Version == new Version(0, 2, 0) && ri.AssetSize == new FileInfo(src).Length && ri.AssetUrl.StartsWith("file:"), "ответ GitHub разобран: " + (ri == null ? "null" : ri.Tag + ", файл " + ri.AssetSize + " байт"));
                    string ierr = Updater.Install(ri, exe);
                    check(ierr == null && File.ReadAllText(exe) == "MZ new version 0.2" && File.Exists(exe + ".old") && !File.Exists(exe + ".new"), "файл программы подменён, старый сохранён как .old " + (ierr ?? ""));
                    File.WriteAllText(src, "XX broken");
                    ri.AssetSize = new FileInfo(src).Length;
                    string bad = Updater.Install(ri, exe);
                    check(bad != null && File.ReadAllText(exe) == "MZ new version 0.2", "повреждённый файл не ставится: " + bad);
                    try { Directory.Delete(dir, true); } catch { }
                }

                // 3. Службы: отключить ненужные → откатить (проверяет остановку и возврат служб)
                if (SysInfo.IsAdmin)
                {
                    Tweak svc = Catalog.Resolve("system.services");
                    string svcBefore = svc.Capture();
                    JournalEntry se;
                    string serr = m.ApplyToggleWork(svc, true, out se);
                    check(serr == null && svc.ReadEnabled(), "ненужные службы отключены " + (serr ?? ""));
                    m.CommitFromUi(se);
                    m.Undo(se);
                    check(svc.Capture() == svcBefore, "службы вернулись в исходное состояние");
                }

                // Видеокарты: распознавание модели для игрового рейтинга
                string[] gpuNames = { "NVIDIA GeForce RTX 4070", "NVIDIA GeForce RTX 4070 Ti SUPER", "NVIDIA GeForce RTX 4060 Laptop GPU", "AMD Radeon RX 6800M",
                    "AMD Radeon RX 7600 XT", "Intel(R) Iris(R) Xe Graphics", "AMD Radeon(TM) 780M Graphics", "NVIDIA GeForce GTX 1650", "Intel(R) UHD Graphics 770" };
                int[] gpuWant = { 1000, 1250, 480, 750, 680, 90, 230, 250, 40 };
                bool[] gpuIgpu = { false, false, false, false, false, true, true, false, true };
                for (int i = 0; i < gpuNames.Length; i++)
                {
                    bool ig; int sc = GpuDb.ScoreOf(gpuNames[i], out ig);
                    check(sc == gpuWant[i] && ig == gpuIgpu[i], "видеокарта «" + gpuNames[i] + "» → " + sc + (ig ? " (встроенная)" : ""));
                }
                SysInfo.LoadHardware();
                { bool kn, ig; check(true, "эта видеокарта: " + string.Join(", ", SysInfo.Gpus.ToArray()) + " → " + GpuDb.Score(out kn, out ig) + (ig ? " (встроенная)" : "")); }

                // Discord: аппаратное ускорение — на копии настроек во временной папке, настоящий Discord не трогаем
                {
                    DiscordHwTweak dt = (DiscordHwTweak)Catalog.Resolve("apps.discord.hw");
                    check(true, "Discord на этом ПК: " + (DiscordHwTweak.Installed ? "установлен, ускорение " + (dt.ReadEnabled() ? "уже выключено" : "включено") : "не установлен"));
                    string tmpRoot = Path.Combine(Path.GetTempPath(), "tunex-discord-test");
                    string dir = Path.Combine(tmpRoot, "discord");
                    if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, true);
                    Directory.CreateDirectory(dir);
                    string sf = Path.Combine(dir, "settings.json");
                    File.WriteAllText(sf, "{\n  \"IS_MAXIMIZED\": true,\n  \"WINDOW_BOUNDS\": { \"x\": 112, \"width\": 1286 },\n  \"BACKGROUND_COLOR\": \"#121214\",\n  \"enableHardwareAcceleration\": true\n}");
                    Environment.SetEnvironmentVariable("TUNEX_DISCORD_DIR", tmpRoot);
                    try
                    {
                        check(dt.IsAvailable() && !dt.ReadEnabled(), "Discord (копия): ускорение включено — настройка не применена");
                        string snap = dt.Capture();
                        dt.Apply(true);
                        string after = File.ReadAllText(sf);
                        check(dt.ReadEnabled() && after.Contains("\"enableHardwareAcceleration\":false"), "Discord (копия): ускорение выключено");
                        check(after.Contains("\"width\":1286") && after.Contains("#121214") && after.Contains("\"IS_MAXIMIZED\":true"), "Discord (копия): остальные настройки сохранены");
                        check(File.Exists(sf + ".tunex-backup"), "Discord (копия): сохранена резервная копия файла");
                        dt.Restore(snap);
                        check(!dt.ReadEnabled() && File.ReadAllText(sf).Contains("\"enableHardwareAcceleration\":true"), "Discord (копия): откат вернул «true»");
                    }
                    finally { Environment.SetEnvironmentVariable("TUNEX_DISCORD_DIR", null); try { Directory.Delete(tmpRoot, true); } catch { } }
                }

                // Оценка ПК: сбор характеристик и узкие места (только чтение)
                {
                    PcSpecs ps = PcCheck.Collect();
                    check(ps.Ram.Count > 0 && ps.Disks.Count > 0 && ps.Gpus.Count > 0, "оценка ПК: память " + ps.Ram.Count + " шт., дисков " + ps.Disks.Count + ", видеокарт " + ps.Gpus.Count + ", экранов " + ps.Monitors.Count);
                    foreach (MemInfo mi in ps.Ram) log.AppendLine("      память: " + PcCheck.Gb(mi.Capacity) + " " + mi.TypeName + " " + mi.Configured + "/" + mi.Speed + " МГц, слот «" + mi.Locator + "», канал " + (mi.ChannelKey ?? "?"));
                    foreach (DiskInfo di in ps.Disks) log.AppendLine("      диск: " + di.Name + " — " + di.Kind + " [" + di.Letters + "]" + (di.Free >= 0 ? ", свободно " + PcCheck.Gb(di.Free) : "") + (di.System ? ", системный" : ""));
                    foreach (MonitorInfo mo in ps.Monitors) log.AppendLine("      экран: " + mo.Name + " " + mo.Hz + "/" + mo.MaxHz + " Гц, подключён к «" + mo.Adapter + "»");
                    foreach (GpuInfo gi in ps.Gpus) log.AppendLine("      видеокарта: " + gi.Name + (gi.Integrated ? " (встроенная)" : "") + ", код устройства " + gi.Error);
                    log.AppendLine("      ноутбук: " + ps.Laptop + ", от батареи: " + ps.OnBattery + ", экономия заряда: " + ps.BatterySaver + ", режим энергоэффективности: " + ps.EfficiencyMode);
                    log.AppendLine("      файл подкачки выключен: " + ps.PagefileOff + " (известно: " + ps.PagefileKnown + "), Wi-Fi при свободном кабеле: " + ps.WifiWithPort + ", без драйвера: " + ps.BasicAdapter);
                    log.AppendLine("      игр найдено: " + ps.Games.Count);
                    List<string> passedReal = new List<string>();
                    foreach (Finding fi in PcCheck.Analyze(ps, passedReal)) log.AppendLine("      проблема [" + fi.Level + (fi.Hidden ? ", скрытая" : "") + "]: " + fi.Title);
                    log.AppendLine("      в порядке: " + string.Join(", ", passedReal.ToArray()));
                    // Правила на выдуманных данных: одна планка + встроенная графика, HDD, 60 из 144 Гц
                    PcSpecs fake = new PcSpecs(); fake.Threads = 8;
                    MemInfo one = new MemInfo(); one.Capacity = 8L << 30; one.Speed = 3200; one.Configured = 2400; one.Type = 26; fake.Ram.Add(one);
                    GpuInfo ig = new GpuInfo(); ig.Name = "Intel(R) UHD Graphics"; ig.Integrated = true; fake.Gpus.Add(ig);
                    DiskInfo hd = new DiskInfo(); hd.Name = "WDC WD10"; hd.Hdd = true; hd.System = true; hd.Size = 1L << 40; hd.Free = 5L << 30; fake.Disks.Add(hd);
                    MonitorInfo fm = new MonitorInfo(); fm.Name = "Test"; fm.Device = "\\\\.\\DISPLAY9"; fm.Hz = 60; fm.Rates.Add(60); fm.Rates.Add(144); fake.Monitors.Add(fm);
                    string all = ""; foreach (Finding fi in PcCheck.Analyze(fake)) all += "[" + fi.Level + "] " + fi.Title + "; ";
                    check(all.Contains("[Critical] Память работает в одноканальном") && all.Contains("[Critical] Windows стоит на жёстком") && all.Contains("[Critical] Монитор работает на 60")
                        && all.Contains("[Warning] Память работает на 2400") && all.Contains("[Warning] На системном диске мало места") && all.Contains("[Warning] Оперативной памяти 8 ГБ"),
                        "правила узких мест на выдуманном ПК: " + all);
                    // Скрытые проблемы: монитор в материнской плате, игры на HDD при SSD, выключенный файл подкачки, нет драйвера, Wi-Fi
                    PcSpecs hid = HiddenDemo();
                    List<string> hidOk = new List<string>();
                    string hidAll = ""; int hidden = 0;
                    foreach (Finding fi in PcCheck.Analyze(hid, hidOk)) { hidAll += "[" + fi.Level + "] " + fi.Title + "; "; if (fi.Hidden) hidden++; }
                    check(hidAll.Contains("[Critical] Монитор подключён к материнской плате") && hidAll.Contains("[Warning] Игры лежат на жёстком диске, хотя есть SSD")
                        && hidAll.Contains("[Critical] Файл подкачки выключен") && hidAll.Contains("[Critical] Не установлен драйвер видеокарты")
                        && hidAll.Contains("[Critical] Видеокарта отключена: AMD Radeon RX 580") && hidAll.Contains("[Info] Интернет по Wi-Fi") && !hidAll.Contains("Жёсткий диск: ST2000")
                        && hidden == 6 && hidOk.Contains("частота экрана") && hidOk.Contains("питание") && !hidOk.Contains("кабель монитора"),
                        "скрытые проблемы на выдуманном ПК: " + hidAll + " в порядке: " + string.Join(", ", hidOk.ToArray()));
                    // Ноутбук: внутренний экран на встроенной графике — это нормально
                    hid.Laptop = true;
                    check(!string.Join(";", Titles(PcCheck.Analyze(hid))).Contains("материнской плате"), "ноутбук: экран на встроенной графике не считается ошибкой");

                    MemInfo a1 = new MemInfo(); a1.Locator = "DIMM_A1"; MemInfo a2 = new MemInfo(); a2.Locator = "DIMM_A2"; MemInfo b2 = new MemInfo(); b2.Locator = "DIMM_B2";
                    check(a1.ChannelKey == a2.ChannelKey && a1.ChannelKey != b2.ChannelKey, "каналы памяти по названию слотов: A1=" + a1.ChannelKey + " A2=" + a2.ChannelKey + " B2=" + b2.ChannelKey);
                }

                // Перед игрой: названия серверов, статистика пинга, итог, список программ, «Не беспокоить» (только чтение)
                {
                    check(NetPing.City("Stockholm - Kista (Sweden)") == "Стокгольм" && NetPing.City("Datapacket Frankfurt (Germany)") == "Франкфурт"
                        && NetPing.City("Alibaba Cloud Beijing - Mobile (China)") == "Пекин (Mobile)" && NetPing.City("Tokyo Koto City (Japan)") == "Токио",
                        "пинг: названия городов из списка Valve");
                    PingTarget pt = new PingTarget(); pt.Sent = 20; pt.Lost = 1; foreach (int v in new int[] { 40, 44, 40, 48 }) pt.Rtt.Add(v);
                    check(Math.Abs(pt.Avg - 43) < 0.01 && Math.Abs(pt.Jitter - 16f / 3) < 0.01 && Math.Abs(pt.Loss - 5) < 0.01 && pt.Unstable,
                        "пинг: средний " + pt.Avg + ", скачки " + pt.Jitter + ", потери " + pt.Loss + "%");
                    PingTarget good = new PingTarget(); good.Name = "Стокгольм"; good.Sent = 20; for (int i = 0; i < 20; i++) good.Rtt.Add(38 + i % 2);
                    PingTarget wifi = new PingTarget(); wifi.Router = true; wifi.Sent = 20; wifi.Lost = 2; for (int i = 0; i < 18; i++) wifi.Rtt.Add(i % 2 == 0 ? 3 : 40);
                    PingTarget lan = new PingTarget(); lan.Router = true; lan.Sent = 20; for (int i = 0; i < 20; i++) lan.Rtt.Add(1);
                    string vt; System.Drawing.Color vc;
                    string v1 = NetPing.Verdict("cs2", new List<PingTarget> { good }, lan, out vt, out vc);
                    string v2 = NetPing.Verdict("cs2", new List<PingTarget> { good }, wifi, out vt, out vc);
                    string v3 = NetPing.Verdict("cs2", new List<PingTarget>(), null, out vt, out vc);
                    check(v1 == "Интернет отлично подходит для CS2" && v2 == "Проблема в домашней сети" && v3 == "Серверы CS2 не ответили", "пинг: итог — " + v1 + " / " + v2 + " / " + v3);
                    List<PingTarget> valve = NetPing.Servers("cs2");
                    check(valve.Count >= 10, "пинг: серверов CS2 в списке " + valve.Count + (valve.Count > 0 ? " (" + valve[0].Name + "…)" : ""));
                    check(NetPing.Servers("valorant").Count >= 10, "пинг: дата-центры для Valorant");
                    check(NetPing.Servers("deadlock").Count >= 10 && NetPing.Servers("apex").Count >= 10 && NetPing.Servers("rust").Count >= 10 && NetPing.Approx("rust") && !NetPing.Approx("deadlock"), "пинг: Deadlock (список Valve), Apex и Rust");

                    List<AppGroup> apps = Unload.Scan();
                    bool bad = false;
                    foreach (AppGroup a in apps) { log.AppendLine("      программа: " + a.Name + " [" + a.Kind + "] " + Unload.Size(a.Memory) + ", окон " + a.Windows.Count); if (a.Key == "explorer" || a.Key == "tunex" || a.Key == "steam") bad = true; }
                    check(!bad, "разгрузка: найдено программ " + apps.Count + ", системных и Steam среди них нет");
                    // Закрыть и вернуть по-настоящему — на Блокноте
                    foreach (System.Diagnostics.Process old in System.Diagnostics.Process.GetProcessesByName("notepad")) old.Dispose();
                    if (System.Diagnostics.Process.GetProcessesByName("notepad").Length == 0)
                    {
                        System.Diagnostics.Process np = System.Diagnostics.Process.Start("notepad.exe");
                        np.WaitForInputIdle(5000); System.Threading.Thread.Sleep(800);
                        AppGroup ng = Unload.Probe("notepad");
                        List<string> nf = new List<string>();
                        List<ClosedApp> nc = Unload.Close(new List<AppGroup> { ng }, nf);
                        check(ng.Windows.Count > 0 && nc.Count == 1 && nf.Count == 0 && System.Diagnostics.Process.GetProcessesByName("notepad").Length == 0,
                            "разгрузка: Блокнот закрыт как крестиком (окон было " + ng.Windows.Count + ")");
                        List<string> back = Unload.Restore(nc);
                        System.Threading.Thread.Sleep(2500);
                        System.Diagnostics.Process[] again = System.Diagnostics.Process.GetProcessesByName("notepad");
                        check(back.Count == 1 && again.Length > 0, "разгрузка: Блокнот открыт снова");
                        foreach (System.Diagnostics.Process x in again) { try { x.Kill(); } catch { } x.Dispose(); }
                    }
                    else log.AppendLine("      разгрузка: Блокнот уже открыт — проверку закрытия пропускаю");

                    int focus = QuietMode.ReadFocus();
                    check(focus >= 0 && focus <= 2, "не беспокоить: режим уведомлений читается (сейчас " + focus + ")");
                    if (focus >= 0 && focus != 2)
                    {
                        bool on = QuietMode.SetFocus(2);
                        bool off = QuietMode.SetFocus(focus);
                        check(on && off, "не беспокоить: включается и возвращается обратно");
                    }
                }

                // Разбор лагов: выдуманные 2 минуты → причины; настоящая запись процессов и дисков
                {
                    LagMoment d1 = LagAnalyzer.Analyze(FakeLag("disk"), "cs2");
                    check(d1.Main.Title.StartsWith("Диск D: был занят") && d1.Main.Text.Contains("Защитник Windows") && d1.Main.At >= 100,
                        "лаги: диск и Защитник — " + d1.Main.Title + " / " + d1.Main.Text);
                    LagMoment d2 = LagAnalyzer.Analyze(FakeLag("cpu"), "cs2");
                    check(d2.Main.Title == "Google Chrome занимал процессор на 45%" && d2.Main.Action == "prep", "лаги: браузер занял процессор — " + d2.Main.Title);
                    LagMoment d3 = LagAnalyzer.Analyze(FakeLag("ram"), "cs2");
                    check(d3.Main.Title == "Закончилась оперативная память" && d3.Main.Text.Contains("игра (5,5 ГБ)"), "лаги: память — " + d3.Main.Text);
                    LagMoment d4 = LagAnalyzer.Analyze(FakeLag("calm"), "cs2");
                    check(d4.Calm && d4.Causes.Count == 1, "лаги: спокойный ПК — " + d4.Main.Title);
                    LagMoment d5 = LagAnalyzer.Analyze(FakeLag("game"), "cs2");
                    check(d5.Main.Text.StartsWith("Игра сама подгружала") && d5.Main.Action == "pc", "лаги: игра читает с диска — " + d5.Main.Text);
                    LagMoment d6 = LagAnalyzer.Analyze(FakeLag("update"), "cs2");
                    bool upd = false; foreach (LagCause c in d6.Causes) if (c.Title == "В этот момент запустилась программа: Обновления Windows") upd = true;
                    check(upd, "лаги: запуск обновлений Windows замечен");
                    string js = new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(d1);
                    LagMoment back = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<LagMoment>(js);
                    check(back.Causes.Count == d1.Causes.Count && back.Cpu.Length == 120 && back.Main.Title == d1.Main.Title && !js.Contains("\"Main\""), "лаги: разбор сохраняется и читается (" + js.Length / 1024 + " КБ)");

                    for (int i = 0; i < 3; i++) { LagRecorder.TickNow(); System.Threading.Thread.Sleep(1000); }
                    List<LagFrame> fr = LagRecorder.Frames;
                    LagFrame lf = fr.Count > 0 ? fr[fr.Count - 1] : null;
                    check(fr.Count >= 2 && lf.Top.Count > 0 && lf.AvailGb > 0, "лаги: запись идёт, кадров " + fr.Count + (lf != null ? ", активных программ " + lf.Top.Count : ""));
                    if (lf != null)
                    {
                        log.AppendLine("      диск " + (lf.DiskName ?? "?") + " занят " + lf.Disk + "%, чтение/запись " + lf.DiskMb.ToString("0.0") + " МБ/с, ошибок страниц " + lf.Faults.ToString("0") + "/с");
                        foreach (ProcLoad pl in lf.Top) log.AppendLine("      " + pl.Name + ": процессор " + pl.Cpu.ToString("0.0") + "%, диск " + pl.DiskMb.ToString("0.00") + " МБ/с, память " + pl.MemGb.ToString("0.00") + " ГБ");
                    }
                    check(lf != null && lf.Disk >= 0, "лаги: занятость дисков читается");
                    LagRecorder.Stop();
                }

                // Обслуживание: частота мыши, очистка (на временной папке), автозагрузка (на выдуманной записи), пинг под нагрузкой
                {
                    foreach (int hz in new int[] { 125, 500, 1000 })
                    {
                        MouseRate mr = new MouseRate(); long tk = 0; Random rnd = new Random(hz);
                        for (int i = 0; i < hz * 4; i++)
                        {
                            tk += System.Diagnostics.Stopwatch.Frequency / hz + rnd.Next(-200, 200);
                            if (i % (hz / 2) == hz / 4) tk += System.Diagnostics.Stopwatch.Frequency / 5;   // мышь остановилась
                            mr.Add(tk);
                        }
                        int got = mr.Measured();
                        check(MouseRate.Nominal(got) == hz, "мышь: " + hz + " Гц определена как " + got + " → " + MouseRate.Nominal(got));
                    }

                    string dir = Path.Combine(Path.GetTempPath(), "tunex-clean-test");
                    try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
                    Directory.CreateDirectory(Path.Combine(dir, @"a\b"));
                    string oldF = Path.Combine(dir, @"a\b\old.tmp"), newF = Path.Combine(dir, "new.tmp");
                    File.WriteAllBytes(oldF, new byte[5000]); File.SetLastWriteTime(oldF, DateTime.Now.AddDays(-10));
                    File.WriteAllBytes(newF, new byte[3000]);
                    CleanItem ci = new CleanItem(); ci.Key = "test"; ci.MinAgeHours = 168; ci.Dirs.Add(dir);
                    Cleaner.Measure(ci);
                    check(ci.Size == 5000 && ci.Count == 1, "очистка: найден только старый файл (" + ci.Size + " байт)");
                    long fr = Cleaner.Clean(ci);
                    check(fr == 5000 && !File.Exists(oldF) && File.Exists(newF) && !Directory.Exists(Path.Combine(dir, "a")) && Directory.Exists(dir), "очистка: старый удалён, новый и сама папка на месте");
                    try { Directory.Delete(dir, true); } catch { }
                    List<CleanItem> items = Cleaner.Items();
                    foreach (CleanItem x in items) { Cleaner.Measure(x); log.AppendLine("      чистка: " + x.Title + " — " + Unload.Size(x.Size) + (x.Blocked != null ? " (" + x.Blocked + ")" : "")); }
                    check(items.Count >= 4, "очистка: разделов " + items.Count);

                    check(Startup.ExeOf(@"""C:\Program Files\App\app.exe"" --min") ==@"C:\Program Files\App\app.exe"
                        && Startup.ExeOf(@"C:\Tools\run.exe /silent") == @"C:\Tools\run.exe", "автозагрузка: путь к программе из команды");
                    const string run = @"Software\Microsoft\Windows\CurrentVersion\Run";
                    Reg.Set("HKCU", run, "TunexSelfTest", @"C:\Windows\notepad.exe", Microsoft.Win32.RegistryValueKind.String);
                    try
                    {
                        StartupItem st = Startup.List().Find(delegate(StartupItem x) { return x.ValueName == "TunexSelfTest"; });
                        bool found = st != null && st.Enabled;
                        string e1 = st != null ? Startup.SetEnabled(st, false) : "нет";
                        StartupItem st2 = Startup.List().Find(delegate(StartupItem x) { return x.ValueName == "TunexSelfTest"; }); bool offRead = st2 != null && !st2.Enabled;
                        string e2 = st2 != null ? Startup.SetEnabled(st2, true) : "нет";
                        StartupItem st3 = Startup.List().Find(delegate(StartupItem x) { return x.ValueName == "TunexSelfTest"; });
                        check(found && e1 == null && st2 != null && offRead && e2 == null && st3 != null && st3.Enabled, "автозагрузка: выключить и включить (как в Диспетчере задач) — найдено " + found + ", ошибки " + e1 + "/" + e2 + ", после выключения " + (!offRead).ToString() + ", после включения " + (st3 != null ? st3.Enabled.ToString() : "нет"));
                    }
                    finally
                    {
                        Reg.Delete("HKCU", run, "TunexSelfTest");
                        Reg.Delete("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", "TunexSelfTest");
                    }
                    List<StartupItem> all = Startup.List(); Startup.AttachSlow(all);
                    List<BootInfo> boots = Startup.Boots(5);
                    log.AppendLine("      автозагрузка: программ " + all.Count + ", загрузок в журнале " + boots.Count + (boots.Count > 0 ? ", последняя " + boots[0].Seconds + " с" : "") + (Startup.BootError != null ? ", " + Startup.BootError : ""));
                    foreach (StartupItem x in all) if (x.SlowSec >= 0) log.AppendLine("      замедляет: " + x.Name + " — " + x.SlowSec + " с, раз " + x.SlowCount);
                    check(all.Count > 0, "автозагрузка: список читается");

                    LoadResult lr = new LoadResult();
                    lr.Idle = new LoadPhase(); for (int i = 0; i < 20; i++) lr.Idle.Rtt.Add(15); lr.Idle.Sent = 20;
                    lr.Down = new LoadPhase(); lr.Down.Mbps = 90; for (int i = 0; i < 40; i++) lr.Down.Rtt.Add(i < 30 ? 160 : 20); lr.Down.Sent = 40;
                    lr.Up = new LoadPhase(); lr.Up.Mbps = 40; for (int i = 0; i < 40; i++) lr.Up.Rtt.Add(25); lr.Up.Sent = 40;
                    string lt; System.Drawing.Color lc;
                    string v1 = LoadTest.Verdict(lr, out lt, out lc);
                    lr.Down.Rtt.Clear(); for (int i = 0; i < 40; i++) lr.Down.Rtt.Add(30);
                    string v2 = LoadTest.Verdict(lr, out lt, out lc);
                    check(v1 == "Сильные лаги, когда интернет занят" && v2 == "Роутер справляется с нагрузкой", "пинг под нагрузкой: итог — " + v1 + " / " + v2);
                }

                // Оверлей: настройки сохраняются, скорость и память считаются верно, без показа окна таймера нет
                {
                    AppState os = App.Manager.State;
                    os.OverlayOn = true; os.OverlayKey = "Ctrl + Shift + O"; os.OverlayCorner = 3; os.OverlayOpacity = 75; os.NoTray = true;
                    os.Save();
                    AppState ol = AppState.Load();
                    check(ol.OverlayOn && ol.OverlayKey == "Ctrl + Shift + O" && ol.OverlayCorner == 3 && ol.OverlayOpacity == 75 && ol.NoTray, "оверлей: настройки сохраняются и читаются");
                    AppState fresh = new AppState();
                    check(!fresh.OverlayOn && fresh.OverlayKey == "Ctrl + Shift + F8" && fresh.OverlayOpacity == 90 && !fresh.NoTray, "оверлей: по умолчанию выключен, клавиша Ctrl + Shift + F8, Tunex остаётся в трее");

                    double bps = Overlay.BitsPerSec(1000, 1251000, 1.0), half = Overlay.BitsPerSec(0, 500000, 2.0), reset = Overlay.BitsPerSec(900000, 1000, 1.0);
                    check(Math.Abs(bps - 10000000) < 1 && Math.Abs(half - 2000000) < 1 && reset == 0, "оверлей: скорость из двух замеров байтов (" + bps + " бит/с; сброс счётчика — 0)");
                    string r1 = Overlay.Rate(500), r2 = Overlay.Rate(850000), r3 = Overlay.Rate(12400000), r4 = Overlay.Rate(140000000), r5 = Overlay.Rate(1200000000);
                    check(r1 == "0 Кбит/с" && r2 == "850 Кбит/с" && r3 == "12,4 Мбит/с" && r4 == "140 Мбит/с" && r5 == "1,2 Гбит/с", "оверлей: Кбит/Мбит/Гбит — " + r1 + ", " + r2 + ", " + r3 + ", " + r4 + ", " + r5);
                    float rp; string rs = Overlay.Ram(16UL << 30, 6UL << 30, out rp);
                    float rz; string rn = Overlay.Ram(0, 0, out rz);
                    check(rs == "10,0 / 16 ГБ" && Math.Abs(rp - 62.5f) < 0.01f && rn == "—" && rz == 0, "оверлей: память — " + rs + " · " + rp + "%");

                    os.OverlayOn = false;
                    Overlay.Toggle();
                    check(!Overlay.Created && !Overlay.Running, "оверлей: выключен — окна и таймера нет");
                    os.OverlayOn = true;
                    Overlay.Show();
                    bool shown = Overlay.Visible && Overlay.Running;
                    Overlay.Hide();
                    check(shown && !Overlay.Visible && !Overlay.Running && Overlay.Created, "оверлей: показан — таймер идёт, скрыт — таймер остановлен, окно сохранено");
                    os.OverlayOn = false;
                    Overlay.Apply();
                    check(!Overlay.Created && !Overlay.Running, "оверлей: выключили — окно освобождено");

                    int nic = 0;
                    try { foreach (System.Net.NetworkInformation.NetworkInterface n in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()) if (Overlay.Counted(n)) { nic++; log.AppendLine("      сеть для оверлея: " + n.Name + " (" + n.Description + ")"); } } catch { }
                    check(nic >= 1, "оверлей: найдено сетевых подключений " + nic);
                    os.NoTray = false; os.OverlayKey = "Ctrl + Shift + F8"; os.OverlayCorner = 1; os.OverlayOpacity = 90; os.Save();
                }

                // Чат-переводчик Deadlock
                {
                    AppState cs = App.Manager.State;
                    AppState cf = new AppState();
                    check(!cf.ChatOn && cf.ChatHotkey == "Ctrl + Shift + T" && cf.ChatLang == "русский" && cf.ChatCorner == 0 && ChatModule.Pattern(cf) == ChatModule.DefaultPattern,
                        "чат: по умолчанию выключен, Ctrl + Shift + T, русский, слева сверху, стандартный шаблон");

                    // Парсинг примерных строк стандартным шаблоном
                    string perr;
                    System.Text.RegularExpressions.Regex dre = ChatModule.Compile(ChatModule.DefaultPattern, out perr);
                    string[][] samples = {
                        new string[] { "[ALL] Haze_Main: gg wp", "Haze_Main", "gg wp" },
                        new string[] { "12/15 21:03:44  [TEAM] Вася: пушим мид", "Вася", "пушим мид" },
                        new string[] { "[Allies] Seven ‎: go mid: now", "Seven", "go mid: now" },
                        new string[] { "[All] (dead) Lady Geist: ты где?", "(dead) Lady Geist", "ты где?" },
                    };
                    bool parsed = dre != null;
                    string pl = "";
                    foreach (string[] s in samples)
                    {
                        string n, msg;
                        bool ok = ChatModule.Parse(dre, s[0], out n, out msg);
                        pl += "«" + n + "»/«" + msg + "»; ";
                        if (!ok || n != s[1] || msg != s[2]) parsed = false;
                    }
                    string n2, m2;
                    bool junk = ChatModule.Parse(dre, "CL:  Connected to '127.0.0.1:27015'", out n2, out m2) || ChatModule.Parse(dre, "[Server] map: dl_streets", out n2, out m2)
                        || ChatModule.Parse(dre, "", out n2, out m2);
                    check(parsed && !junk, "чат: строки чата разобраны стандартным шаблоном, служебные пропущены — " + pl);

                    // Сброс шаблона, испорченный шаблон не применяется
                    cs.ChatPattern = @"^(?<name>\w+) says (?<message>.+)$";
                    string bn, bm;
                    bool custom = ChatModule.Parse(ChatModule.Active(), "Bob says hi", out bn, out bm) && bn == "Bob" && bm == "hi";
                    ChatModule.ResetPattern(cs);
                    string err1, err2;
                    bool bad = ChatModule.Compile("([", out err1) == null && ChatModule.Compile("(?<name>\\w+)", out err2) == null;
                    check(custom && cs.ChatPattern == null && ChatModule.Pattern(cs) == ChatModule.DefaultPattern && ChatModule.Active().ToString() == ChatModule.DefaultPattern && bad,
                        "чат: свой шаблон применяется без перезапуска, сброс возвращает стандартный, ошибочный шаблон отклоняется");

                    // Кэш: одинаковая фраза уходит в сеть один раз; без ключа и при ошибке сети — оригинал, без падения
                    ChatTranslator tr = new ChatTranslator();
                    tr.Send = delegate(string k, string mdl, string sys, string text) { return "перевод: " + text; };
                    tr.Key = "test";
                    bool o1, o2, o3;
                    string a1 = tr.Translate("gg wp", ChatModule.IncomingPrompt("русский"), out o1);
                    string a2 = tr.Translate("gg wp", ChatModule.IncomingPrompt("русский"), out o2);
                    tr.Translate("push mid", ChatModule.IncomingPrompt("русский"), out o3);
                    check(o1 && o2 && o3 && a1 == a2 && a1 == "перевод: gg wp" && tr.NetCalls == 2, "чат: кэш — повтор фразы не уходит в сеть (запросов " + tr.NetCalls + " на 3 фразы)");
                    ChatTranslator down = new ChatTranslator();
                    down.Key = "test"; down.Send = delegate(string k, string mdl, string sys, string text) { throw new System.Net.WebException("нет сети"); };
                    ChatTranslator nokey = new ChatTranslator();
                    nokey.Send = delegate(string k, string mdl, string sys, string text) { return "x"; };
                    bool d1, d2;
                    string dr = down.Translate("hello", "p", out d1), nr = nokey.Translate("hello", "p", out d2);
                    check(!d1 && dr == "hello" && !d2 && nr == "hello" && nokey.NetCalls == 0, "чат: нет сети или ключа — показывается оригинал, «перевод недоступен»");
                    check(ChatModule.ParseGemini("{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"думаю\",\"thought\":true},{\"text\":\" хорошая игра \"}],\"role\":\"model\"}}]}") == "хорошая игра"
                        && ChatModule.ParseGemini("{\"error\":{\"code\":400}}") == null, "чат: ответ Gemini разбирается");
                    check(ChatModule.ParseClaude("{\"type\":\"message\",\"content\":[{\"type\":\"thinking\",\"thinking\":\"\"},{\"type\":\"text\",\"text\":\" хорошая игра \"}],\"stop_reason\":\"end_turn\"}") == "хорошая игра"
                        && ChatModule.ParseClaude("{\"type\":\"message\",\"content\":[],\"stop_reason\":\"refusal\"}") == null
                        && ChatModule.ParseClaude("{\"type\":\"error\",\"error\":{\"type\":\"authentication_error\"}}") == null, "чат: ответ Claude разбирается, отказ и ошибка — без перевода");

                    // Выбор сервиса: у Gemini и Claude свои ключи и модели
                    AppState ps = new AppState();
                    ps.ChatMode = "log";
                    ps.ChatKey = ChatModule.Protect("gem-key"); ps.ChatClaudeKey = ChatModule.Protect("sk-ant-test");
                    ChatTranslator pt = new ChatTranslator();
                    ChatModule.Configure(pt, ps);
                    bool gem = pt.Key == "gem-key" && pt.Model == ChatModule.DefaultModel && pt.Send != null;
                    ps.ChatProvider = "claude";
                    ChatModule.Configure(pt, ps);
                    bool cla = pt.Key == "sk-ant-test" && pt.Model == ChatModule.ClaudeModel && ChatModule.ProviderName(ps) == "Claude";
                    ps.ChatMode = null; ps.ChatProvider = "gemini";
                    ChatModule.Configure(pt, ps);
                    bool scrCfg = pt.Key == "sk-ant-test" && pt.Model == ChatModule.ScreenModel;
                    check(new AppState().ChatProvider == "gemini" && gem && cla && scrCfg, "чат: переключатель Gemini / Claude берёт ключ и модель выбранного сервиса, режим снимка — Claude Haiku");

                    // Чтение только новых строк
                    string tdir = Path.Combine(Path.GetTempPath(), "tunex-chat-test");
                    if (Directory.Exists(tdir)) Directory.Delete(tdir, true);
                    Directory.CreateDirectory(tdir);
                    string logf = Path.Combine(tdir, "console.log");
                    File.WriteAllText(logf, "old 1\r\n[ALL] Old: старое\r\nold 3\r\n", new UTF8Encoding(false));
                    LogTail lt = new LogTail(logf, true);
                    bool none = lt.ReadNew().Count == 0;
                    File.AppendAllText(logf, "[ALL] Bob: привет\r\nline 2\r\n[TEAM] Ann: недо", new UTF8Encoding(false));
                    List<string> r1 = lt.ReadNew();
                    File.AppendAllText(logf, "писано\r\n", new UTF8Encoding(false));
                    List<string> r2 = lt.ReadNew();
                    List<string> r3 = lt.ReadNew();
                    File.WriteAllText(logf, "[ALL] New: новый файл\n", new UTF8Encoding(false));   // игра пересоздала лог
                    List<string> r4 = lt.ReadNew();
                    check(none && r1.Count == 2 && r1[0] == "[ALL] Bob: привет" && r2.Count == 1 && r2[0] == "[TEAM] Ann: недописано" && r3.Count == 0 && r4.Count == 1 && r4[0] == "[ALL] New: новый файл",
                        "чат: из лога читаются только новые строки, недописанная строка ждёт конца, пересозданный файл читается с начала");
                    List<string> last = ChatModule.LastLines(logf, 50);
                    check(last.Count == 1, "чат: «Проверить на логе» берёт хвост файла");

                    // DPAPI
                    string enc = ChatModule.Protect("AIza-test-key-123");
                    check(enc != null && !enc.Contains("AIza") && !Encoding.UTF8.GetString(Convert.FromBase64String(enc)).Contains("AIza") && ChatModule.Unprotect(enc) == "AIza-test-key-123"
                        && ChatModule.Unprotect("испорчено") == null, "чат: ключ шифруется DPAPI и расшифровывается обратно");

                    // Папка Deadlock через libraryfolders.vdf: игра во второй библиотеке
                    string droot = Path.Combine(tdir, "steam"), dlib = Path.Combine(tdir, "lib2");
                    Directory.CreateDirectory(Path.Combine(droot, "steamapps")); Directory.CreateDirectory(Path.Combine(dlib, @"steamapps\common\Deadlock\game\citadel"));
                    File.WriteAllText(Path.Combine(droot, @"steamapps\libraryfolders.vdf"), "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"" + droot.Replace("\\", "\\\\") + "\"\n\t}\n\t\"1\"\n\t{\n\t\t\"path\"\t\t\"" + dlib.Replace("\\", "\\\\") + "\"\n\t\t\"apps\"\n\t\t{\n\t\t\t\"1422450\"\t\t\"123\"\n\t\t}\n\t}\n}\n");
                    File.WriteAllText(Path.Combine(dlib, @"steamapps\appmanifest_1422450.acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"1422450\"\n\t\"name\"\t\t\"Deadlock\"\n\t\"installdir\"\t\t\"Deadlock\"\n}\n");
                    Environment.SetEnvironmentVariable("TUNEX_STEAM_DIR", droot);
                    string found;
                    try { found = ChatModule.FindDeadlock(SteamLib.Libraries()); }
                    finally { Environment.SetEnvironmentVariable("TUNEX_STEAM_DIR", null); }
                    string want = Path.Combine(dlib, @"steamapps\common\Deadlock");
                    check(found != null && string.Equals(Path.GetFullPath(found), Path.GetFullPath(want), StringComparison.OrdinalIgnoreCase), "чат: Deadlock найден через libraryfolders.vdf: " + found);
                    // Лога по стандартному пути нет — один раз ищется в папке игры
                    cs.ChatGameDir = found; cs.ChatLogPath = null;
                    string deep = Path.Combine(found, @"game\citadel\logs"); Directory.CreateDirectory(deep);
                    File.WriteAllText(Path.Combine(deep, "console.log"), "x\n");
                    string lp = ChatModule.LogPath(cs, true);
                    File.WriteAllText(ChatModule.DefaultLog(found), "x\n");
                    check(lp != null && lp.EndsWith(@"logs\console.log") && cs.ChatLogPath == lp, "чат: console.log найден поиском по папке игры и запомнен");
                    cs.ChatLogPath = null;
                    check(ChatModule.LogPath(cs, false) == ChatModule.DefaultLog(found), "чат: стандартный путь — <Deadlock>\\game\\citadel\\console.log");
                    System.Drawing.Color dummy;
                    string chk = ChatPatternRow.Check(cs, ChatModule.DefaultPattern, out dummy);
                    check(chk.StartsWith("В последних 1 строках лога совпадений нет"), "чат: «Проверить на логе» без совпадений — понятное сообщение");
                    File.WriteAllText(ChatModule.DefaultLog(found), "junk\n[ALL] Bob: hi\n");
                    chk = ChatPatternRow.Check(cs, ChatModule.DefaultPattern, out dummy);
                    check(chk.StartsWith("Совпадений: 1 из 2") && chk.Contains("Bob — hi"), "чат: «Проверить на логе» показывает имя и сообщение");

                    // Выключен — ни таймера, ни наблюдателя; включён — наблюдатель на логе
                    cs.ChatMode = "log";
                    cs.ChatOn = false; ChatModule.Apply();
                    check(!ChatModule.Running && !ChatModule.WatcherActive, "чат: выключен — нагрузки нет");
                    cs.ChatOn = true; ChatModule.Apply();
                    for (int i = 0; i < 30 && !ChatModule.WatcherActive; i++) System.Threading.Thread.Sleep(100);
                    bool watching = ChatModule.Running && ChatModule.WatcherActive && ChatModule.Status() == "Лог найден, жду первое сообщение в чате";
                    cs.ChatOn = false; ChatModule.Apply();
                    check(watching && !ChatModule.Running && !ChatModule.WatcherActive, "чат: включён — следит за логом, выключили — всё освобождено");

                    // Режим снимка экрана: лог не читается вовсе
                    cs.ChatMode = null; cs.ChatOn = true; ChatModule.Apply();
                    check(ChatModule.ScreenMode(new AppState()) && !ChatModule.Running && !ChatModule.WatcherActive && ChatModule.Status() == "Нужен ключ Claude API",
                        "чат: по умолчанию режим снимка экрана — лог не читается, статус просит ключ Claude");
                    cs.ChatOn = false; ChatModule.Apply();

                    cs.ChatGameDir = null; cs.ChatLogPath = null; cs.Save();
                    try { Directory.Delete(tdir, true); } catch { }
                }

                // Горячие клавиши: разбор, сохранение, конфликты
                {
                    string[] good = { "Ctrl + Shift + R", "Alt + Shift + O", "Ctrl + Alt + Num 5", "Ctrl + F12", "Ctrl + ]", "Ctrl + Shift + F10" };
                    bool round = true; string rl = "";
                    foreach (string g in good) { uint hm, hk; if (!Hotkeys.Parse(g, out hm, out hk) || Hotkeys.Format(hm, hk) != g) { round = false; rl += g + "; "; } }
                    uint rm, rk; Hotkeys.Parse("Ctrl + Shift + R", out rm, out rk);
                    string[] badKeys = { "Shift + T", "T", "Ctrl + Shift", "Ctrl + Foo", "", null, "Ctrl + Shift + ShiftKey" };
                    bool rejected = true;
                    foreach (string b in badKeys) { uint hm, hk; if (Hotkeys.Parse(b, out hm, out hk)) { rejected = false; rl += "принято «" + b + "»; "; } }
                    check(round && rejected && rm == (Hotkeys.Ctrl | Hotkeys.Shift) && rk == 0x52 && Hotkeys.Mods("Ctrl + Shift + R") == 0x4006,
                        "клавиши: сочетания разбираются и записываются обратно, без Ctrl/Alt/Win — отклоняются " + rl);

                    AppState hd = new AppState();
                    bool distinct = true; string dl = "";
                    foreach (Hotkeys.Slot s in Hotkeys.All) { dl += Hotkeys.Get(hd, s) + "; "; if (Hotkeys.Conflict(hd, s, Hotkeys.Get(hd, s)) != null) distinct = false; }
                    check(distinct && Hotkeys.Get(hd, Hotkeys.Slot.Screen) == "Ctrl + Shift + R" && Hotkeys.Get(hd, Hotkeys.Slot.Chat) == "Ctrl + Shift + T",
                        "клавиши по умолчанию не пересекаются: " + dl);

                    AppState hs = App.Manager.State;
                    hs.ChatScreenKey = "Ctrl + Alt + K"; hs.FpsKey = "Ctrl + Alt + F9"; hs.LagKey = "испорчено"; hs.Save();
                    AppState hl = AppState.Load();
                    check(hl.ChatScreenKey == "Ctrl + Alt + K" && Hotkeys.Get(hl, Hotkeys.Slot.Fps) == "Ctrl + Alt + F9" && Hotkeys.Get(hl, Hotkeys.Slot.Lag) == "Ctrl + Shift + F10",
                        "клавиши: сохраняются и читаются, испорченное значение — сочетание по умолчанию");
                    hs.ChatScreenKey = "Ctrl + Shift + R"; hs.FpsKey = "Ctrl + Shift + F9"; hs.LagKey = "Ctrl + Shift + F10"; hs.Save();

                    // Отказ при конфликте внутри Tunex и при занятом другой программой сочетании; прежнее остаётся
                    using (Form owner = new Form())
                    using (Form other = new Form())
                    {
                        IntPtr h = owner.Handle, oh = other.Handle;
                        AppState ts = new AppState();
                        string e1 = Hotkeys.TryChange(h, ts, Hotkeys.Slot.Screen, "Ctrl + Shift + F9", false);
                        bool tunexClash = e1 != null && e1.Contains("замер FPS") && ts.ChatScreenKey == "Ctrl + Shift + R";
                        const string Busy = "Ctrl + Alt + Shift + F7";
                        bool held = Hotkeys.RegisterHotKey(oh, 0x7E00, Hotkeys.Mods(Busy), Hotkeys.Vk(Busy));
                        string e2 = Hotkeys.TryChange(h, ts, Hotkeys.Slot.Screen, Busy, false);
                        bool osClash = held && e2 != null && e2.Contains("другой программой") && ts.ChatScreenKey == "Ctrl + Shift + R";
                        Hotkeys.UnregisterHotKey(oh, 0x7E00);
                        string e3 = Hotkeys.TryChange(h, ts, Hotkeys.Slot.Screen, Busy, false);
                        bool freed = Hotkeys.RegisterHotKey(oh, 0x7E00, Hotkeys.Mods(Busy), Hotkeys.Vk(Busy));   // неактивная функция — сочетание только проверено и отпущено
                        Hotkeys.UnregisterHotKey(oh, 0x7E00);
                        check(tunexClash && osClash && e3 == null && ts.ChatScreenKey == Busy && freed,
                            "клавиши: занятое в Tunex или другой программой сочетание не принимается, прежнее остаётся (" + e1 + " / " + e2 + ")");
                    }
                }

                // Перевод по снимку экрана: размер картинки, координаты, иконки, ответ модели, кэш, панель
                {
                    System.Drawing.Size s1 = ScreenTranslate.ResizedSize(1920, 1080, ScreenTranslate.MaxEdge, ScreenTranslate.MaxTokens);
                    System.Drawing.Size s2 = ScreenTranslate.ResizedSize(1920, 1080, 1568, 1568);
                    System.Drawing.Size s3 = ScreenTranslate.ResizedSize(1075, 1520, 1568, 1568);
                    System.Drawing.Size s4 = ScreenTranslate.ResizedSize(800, 600, ScreenTranslate.MaxEdge, ScreenTranslate.MaxTokens);
                    check(s1 == new System.Drawing.Size(1568, 882) && s2 == new System.Drawing.Size(1456, 819) && s3 == new System.Drawing.Size(924, 1307) && s4 == new System.Drawing.Size(800, 600),
                        "снимок: размер для модели — 1920×1080 → " + s1.Width + "×" + s1.Height + " (как считает Claude)");

                    System.Drawing.Size small = new System.Drawing.Size(1568, 882), full = new System.Drawing.Size(1920, 1080);
                    System.Drawing.Rectangle sb1 = ScreenTranslate.ScaleBox(new int[] { 100, 200, 140, 240 }, small, full);
                    System.Drawing.Rectangle sb2 = ScreenTranslate.ScaleBox(new int[] { 1500, 850, 1700, 950 }, small, full);
                    System.Drawing.Rectangle sb3 = ScreenTranslate.ScaleBox(new int[] { 140, 240, 100, 200 }, small, full);
                    check(sb1 == new System.Drawing.Rectangle(122, 245, 49, 49) && sb2 == new System.Drawing.Rectangle(1837, 1041, 83, 39) && sb3 == sb1
                        && ScreenTranslate.ScaleBox(null, small, full).IsEmpty && ScreenTranslate.ScaleBox(new int[] { 1, 2 }, small, full).IsEmpty,
                        "снимок: рамка из уменьшенной картинки пересчитана в полный снимок " + sb1 + ", за краем — обрезана " + sb2);

                    using (System.Drawing.Bitmap pic = new System.Drawing.Bitmap(400, 300))
                    {
                        using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(pic))
                        {
                            g.Clear(System.Drawing.Color.Blue);
                            g.FillRectangle(System.Drawing.Brushes.Red, 50, 60, 40, 40);
                            g.FillRectangle(System.Drawing.Brushes.Lime, 380, 100, 20, 40);
                        }
                        System.Drawing.Bitmap c1 = ScreenTranslate.Crop(pic, new System.Drawing.Rectangle(50, 60, 40, 40), 32);
                        System.Drawing.Bitmap c2 = ScreenTranslate.Crop(pic, new System.Drawing.Rectangle(380, 100, 40, 40), 32);   // половина за краем
                        System.Drawing.Bitmap c3 = ScreenTranslate.Crop(pic, new System.Drawing.Rectangle(390, 100, 40, 40), 32);   // почти вся за краем
                        System.Drawing.Bitmap c4 = ScreenTranslate.Crop(pic, new System.Drawing.Rectangle(500, 500, 40, 40), 32);   // целиком за экраном
                        System.Drawing.Bitmap c5 = ScreenTranslate.Crop(pic, new System.Drawing.Rectangle(10, 10, 100, 10), 32);    // кривая
                        System.Drawing.Bitmap c6 = ScreenTranslate.Crop(pic, System.Drawing.Rectangle.Empty, 32);
                        bool cropOk = c1 != null && c1.Width == 32 && c1.GetPixel(16, 16).ToArgb() == System.Drawing.Color.Red.ToArgb()
                            && c2 != null && c2.GetPixel(8, 16).ToArgb() == System.Drawing.Color.Lime.ToArgb() && c2.GetPixel(24, 16).A == 0
                            && c3 == null && c4 == null && c5 == null && c6 == null;
                        foreach (System.Drawing.Bitmap b in new System.Drawing.Bitmap[] { c1, c2 }) if (b != null) b.Dispose();
                        check(cropOk, "снимок: иконка вырезается по рамке, рамка за краем экрана — видимая часть или без иконки, кривая — без иконки");
                    }

                    // Ответ модели (структурированный JSON внутри текстового блока)
                    string answer = "{\"messages\":[{\"text\":\"gg ez\",\"translation\":\"изи катка\",\"avatar\":[100,200,140,240],\"team\":\"orange\"}," +
                        "{\"text\":\"push mid\",\"translation\":\"пушим мид\",\"avatar\":[],\"team\":\"unknown\"},{\"text\":\"\",\"translation\":\"\",\"avatar\":[],\"team\":\"blue\"}]}";
                    System.Web.Script.Serialization.JavaScriptSerializer sjs = new System.Web.Script.Serialization.JavaScriptSerializer();
                    Func<string, string, string> wrap = delegate(string text, string stop)
                    {
                        return "{\"id\":\"msg_01\",\"type\":\"message\",\"role\":\"assistant\",\"model\":\"claude-haiku-5-5\",\"content\":[{\"type\":\"text\",\"text\":" + sjs.Serialize(text) +
                            "}],\"stop_reason\":\"" + stop + "\",\"usage\":{\"input_tokens\":2140,\"output_tokens\":96}}";
                    };
                    List<ScreenLine> pr = ScreenTranslate.ParseResponse(wrap(answer, "end_turn"));
                    bool parseOk = pr.Count == 2 && pr[0].Text == "gg ez" && pr[0].Translation == "изи катка" && pr[0].Team == "orange" && pr[0].Box != null && pr[0].Box[3] == 240
                        && pr[1].Box == null && pr[1].Team == "unknown";
                    bool emptyOk = ScreenTranslate.ParseResponse(wrap("{\"messages\":[]}", "end_turn")).Count == 0;
                    string refusal = null, garbage = null, cutOff = null;
                    try { ScreenTranslate.ParseResponse("{\"type\":\"message\",\"content\":[],\"stop_reason\":\"refusal\"}"); } catch (ScreenError ex) { refusal = ex.Message; }
                    try { ScreenTranslate.ParseResponse(wrap("Вот перевод: привет", "end_turn")); } catch (ScreenError ex) { garbage = ex.Message; }
                    try { ScreenTranslate.ParseResponse(wrap("{\"messages\":[{\"text\":\"a", "max_tokens")); } catch (ScreenError ex) { cutOff = ex.Message; }
                    check(parseOk && emptyOk && refusal != null && garbage != null && cutOff != null && cutOff.Contains("оборвался"),
                        "снимок: ответ модели разбирается (" + pr.Count + " сообщения), пустой список, отказ, не тот формат и обрыв — понятные ошибки");
                    check(ScreenTranslate.HttpError(401, "").Contains("Ключ") && ScreenTranslate.HttpError(529, "").Contains("перегружен")
                        && ScreenTranslate.HttpError(400, "Your credit balance is too low").Contains("кредиты"), "снимок: ошибки API — понятным текстом");

                    // Запрос: модель, формат ответа, картинка нужного размера
                    string req = ScreenTranslate.BuildRequest("QUJD", small, "русский", new List<string> { "gg ez" });
                    Dictionary<string, object> rq = sjs.Deserialize<Dictionary<string, object>>(req);
                    Dictionary<string, object> oc = (Dictionary<string, object>)rq["output_config"];
                    string reqText = sjs.Serialize(rq["messages"]);
                    check((string)rq["model"] == "claude-haiku-5-5" && (int)rq["max_tokens"] == 1024 && (string)oc["effort"] == "low"
                        && (string)((Dictionary<string, object>)oc["format"])["type"] == "json_schema" && reqText.Contains("image/jpeg") && reqText.Contains("1568×882") && reqText.Contains("gg ez")
                        && !rq.ContainsKey("fallbacks"), "снимок: запрос — claude-haiku-5-5, effort low, ответ по JSON-схеме, картинка JPEG, уже переведённые фразы");

                    // Весь путь с подменённой сетью: снимок 1920×1080 → картинка 1568×882 → строки с иконками → кэш
                    ScreenTranslate.ClearCache();
                    Func<string, string, string> realSend = ScreenTranslate.Send;
                    string sentBody = null; string reply = answer;
                    ScreenTranslate.Send = delegate(string k, string body) { sentBody = body; return wrap(reply, "end_turn"); };
                    try
                    {
                        using (System.Drawing.Bitmap shot = new System.Drawing.Bitmap(1920, 1080))
                        {
                            using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(shot)) { g.Clear(System.Drawing.Color.DimGray); g.FillEllipse(System.Drawing.Brushes.Orange, 122, 245, 49, 49); }
                            int calls = ScreenTranslate.NetCalls;
                            List<ScreenLine> run1 = ScreenTranslate.Run("sk-ant-test", shot, "русский");
                            Dictionary<string, object> sent = sjs.Deserialize<Dictionary<string, object>>(sentBody);
                            Dictionary<string, object> imgSrc = (Dictionary<string, object>)((Dictionary<string, object>)((System.Collections.ArrayList)((Dictionary<string, object>)((System.Collections.ArrayList)sent["messages"])[0])["content"])[0])["source"];
                            System.Drawing.Size sentSize;
                            using (MemoryStream ms = new MemoryStream(Convert.FromBase64String((string)imgSrc["data"])))
                            using (System.Drawing.Image im = System.Drawing.Image.FromStream(ms)) sentSize = im.Size;
                            bool r1ok = run1.Count == 2 && run1[0].Icon != null && run1[0].Area == new System.Drawing.Rectangle(122, 245, 49, 49) && run1[1].Icon == null
                                && sentSize == new System.Drawing.Size(1568, 882) && ScreenTranslate.NetCalls == calls + 1;
                            // Второй раз то же сообщение: модель оставляет перевод пустым — он берётся из кэша, строка в панели есть
                            reply = "{\"messages\":[{\"text\":\"GG  ez\",\"translation\":\"\",\"avatar\":[100,200,140,240],\"team\":\"orange\"},{\"text\":\"report him\",\"translation\":\"кидай репорт\",\"avatar\":[],\"team\":\"unknown\"}]}";
                            List<ScreenLine> run2 = ScreenTranslate.Run("sk-ant-test", shot, "русский");
                            bool r2ok = sentBody.Contains("gg ez") && run2.Count == 2 && run2[0].Translation == "изи катка" && run2[0].Cached && run2[1].Translation == "кидай репорт" && !run2[1].Cached
                                && ScreenTranslate.Known("русский").Contains("report him") && ScreenTranslate.Known("казахский").Count == 0;
                            check(r1ok, "снимок: весь путь — картинка " + sentSize.Width + "×" + sentSize.Height + ", иконка вырезана, строка без рамки — без иконки");
                            check(r2ok, "снимок: кэш — знакомое сообщение не переводится заново, но показывается");

                            // Панель: 4 строки, клики проходят насквозь, фокус не берёт
                            run2.AddRange(ScreenTranslate.Run("sk-ant-test", shot, "русский"));
                            run2[2].Team = "blue";
                            run2[3].Translation = "Длинное сообщение, чтобы проверить перенос строки в панели перевода поверх игры";
                            System.Drawing.Rectangle scr = Screen.PrimaryScreen.Bounds;
                            ScreenPanelForm panel = ScreenTranslate.Panel;
                            IntPtr fgBefore = GetForegroundWindow();
                            panel.ShowRows(scr, run2);
                            Application.DoEvents();
                            int ex = GetWindowLong(panel.Handle, -20);
                            System.Drawing.Point mid = new System.Drawing.Point(panel.Left + panel.Width / 2, panel.Top + panel.Height / 2);
                            IntPtr hit = WindowFromPoint(mid);
                            System.Drawing.Point spot0 = ScreenTranslate.Place(scr, panel.Size, 0);
                            bool panelOk = panel.Visible && panel.RowCount == 4 && (ex & 0x20) != 0 && (ex & 0x80) != 0 && (ex & 0x08000000) != 0 && hit != panel.Handle
                                && GetForegroundWindow() == fgBefore && panel.Location == spot0 && Math.Abs(spot0.Y + panel.Height / 2 - (scr.Top + scr.Height / 2)) <= 1;
                            string shots = Environment.GetEnvironmentVariable("TUNEX_SELFTEST_SHOTS");
                            if (!string.IsNullOrEmpty(shots))
                                using (System.Drawing.Bitmap pb = new System.Drawing.Bitmap(panel.Width, panel.Height))
                                {
                                    panel.DrawToBitmap(pb, new System.Drawing.Rectangle(0, 0, panel.Width, panel.Height));
                                    pb.Save(Path.Combine(shots, "panel.png"));
                                }
                            panel.HidePanel();
                            check(panelOk && !panel.Visible && panel.RowCount == 0,
                                "снимок: панель — 4 строки слева по центру, клики проходят насквозь, фокус не берёт, скрывается");
                        }
                    }
                    finally { ScreenTranslate.Send = realSend; ScreenTranslate.ClearCache(); }

                    using (System.Drawing.Bitmap black = new System.Drawing.Bitmap(640, 360))
                    using (System.Drawing.Bitmap game = new System.Drawing.Bitmap(640, 360))
                    {
                        using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(black)) g.Clear(System.Drawing.Color.Black);
                        using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(game)) { g.Clear(System.Drawing.Color.Black); g.FillRectangle(System.Drawing.Brushes.SteelBlue, 0, 0, 640, 120); }
                        check(ScreenTranslate.IsBlack(black) && !ScreenTranslate.IsBlack(game), "снимок: чёрный снимок (полноэкранный режим) распознаётся");
                    }

                    // Клавиша без ключа: подсказка в панели, в сеть не ходит; второе нажатие — скрыть
                    AppState ks = App.Manager.State;
                    ks.ChatOn = true; ks.ChatMode = null; ks.ChatClaudeKey = null;
                    int before2 = ScreenTranslate.NetCalls;
                    ScreenTranslate.Hotkey();
                    bool hinted = ScreenTranslate.PanelVisible && ScreenTranslate.Panel.Status.StartsWith("Нужен ключ Claude API");
                    ScreenTranslate.Hotkey();
                    bool hid = !ScreenTranslate.PanelVisible;
                    ks.ChatMode = "log"; ScreenTranslate.Hotkey();
                    bool ignored = !ScreenTranslate.PanelVisible;
                    ks.ChatOn = false; ks.ChatMode = null;
                    ScreenTranslate.Close();
                    check(hinted && hid && ignored && ScreenTranslate.NetCalls == before2 && !ScreenTranslate.PanelCreated,
                        "снимок: без ключа — подсказка, без запроса; повторное нажатие скрывает; в режиме лога клавиша не работает");
                }

                // Игры: требования Steam
                {
                    string cm;
                    int my = CpuDb.ScoreOf("11th Gen Intel(R) Core(TM) i7-1165G7 @ 2.80GHz", 8, out cm);
                    check(my > 0 && cm == "Core i7-1165G7", "процессор «i7-1165G7» → " + cm + " = " + my);
                    string[] cpuOrder = { "Intel Core i9-14900K", "AMD Ryzen 7 5800X3D", "Intel Core i5-12400F", "AMD Ryzen 5 3600", "Intel Core i7-6700K", "AMD Ryzen 5 1400",
                        "Intel Core i5-6600", "Intel Core i5-2500K", "AMD FX-6300", "Intel Core 2 Duo E8400" };
                    string cl = ""; int prev = int.MaxValue; bool ordered = true;
                    foreach (string c in cpuOrder)
                    {
                        List<KeyValuePair<string, int>> f = CpuDb.FindInText(c);
                        int sc = f.Count == 1 ? f[0].Value : -1;
                        if (sc < 0 || sc > prev) ordered = false;
                        prev = sc; cl += (f.Count == 1 ? f[0].Key : "?") + "=" + sc + "; ";
                    }
                    check(ordered, "процессоры по убыванию: " + cl);
                    check(CpuDb.FindInText("Intel® Core™ i5-4460 / AMD FX™-6300 or better").Count == 2, "два процессора в одной строке требований");
                    check(CpuDb.FindInText("Dual core 2.4 GHz").Count == 0, "«Dual core 2.4 GHz» — модели нет, оценки нет");

                    List<KeyValuePair<string, int>> gf = GpuDb.FindInText("NVIDIA GeForce GTX 1060 3GB / AMD Radeon RX 470 / Intel Arc A580");
                    check(gf.Count == 3, "три видеокарты в строке требований: " + gf.Count);
                    gf = GpuDb.FindInText("Intel HD Graphics 4000 or GeForce 970");
                    check(gf.Count == 2 && gf.Exists(delegate(KeyValuePair<string, int> k) { return k.Key == "HD 4000"; }) && gf.Exists(delegate(KeyValuePair<string, int> k) { return k.Key == "GTX 970"; }),
                        "«HD Graphics 4000» и «GeForce 970» распознаны");
                    gf = GpuDb.FindInText("NVIDIA GeForce RTX 4070 Ti");
                    check(gf.Count == 1 && gf[0].Key == "RTX 4070 TI", "«RTX 4070 Ti» не считается ещё и как «RTX 4070»");
                    check(GpuDb.FindInText("1 GB VRAM, DirectX 11 compatible").Count == 0, "«1 GB VRAM, DirectX 11» — модели нет");

                    ReqLevel lv = SteamReq.ParseLevel("<strong>Minimum:</strong><br><ul class=\"bb_ul\"><li><strong>OS:</strong> Windows 10 64bit<br></li><li><strong>Processor:</strong> Intel Core i5-6600 or AMD Ryzen 5 1400<br></li>" +
                        "<li><strong>Memory:</strong> 12 GB RAM<br></li><li><strong>Graphics:</strong> GTX 1060 / RX 470<br></li></ul>");
                    check(lv != null && lv.RamGb == 12 && lv.Gpu == 230 && lv.Cpu > 0, "разбор HTML требований: память " + (lv == null ? "?" : lv.RamGb + " ГБ, видео " + lv.Gpu + " (" + lv.GpuModels + "), ЦП " + lv.Cpu + " (" + lv.CpuModels + ")"));

                    // Библиотека Steam: две папки, служебный пакет отбрасывается
                    string sroot = Path.Combine(Path.GetTempPath(), "tunex-steam-test");
                    if (Directory.Exists(sroot)) Directory.Delete(sroot, true);
                    string lib2 = Path.Combine(sroot, "lib2");
                    Directory.CreateDirectory(Path.Combine(sroot, "steamapps")); Directory.CreateDirectory(Path.Combine(lib2, "steamapps"));
                    File.WriteAllText(Path.Combine(sroot, @"steamapps\libraryfolders.vdf"), "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"" + sroot.Replace("\\", "\\\\") + "\"\n\t}\n\t\"1\"\n\t{\n\t\t\"path\"\t\t\"" + lib2.Replace("\\", "\\\\") + "\"\n\t}\n}\n");
                    File.WriteAllText(Path.Combine(sroot, @"steamapps\appmanifest_228980.acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"228980\"\n\t\"name\"\t\t\"Steamworks Common Redistributables\"\n}\n");
                    File.WriteAllText(Path.Combine(lib2, @"steamapps\appmanifest_252490.acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"252490\"\n\t\"name\"\t\t\"Rust\"\n}\n");
                    Environment.SetEnvironmentVariable("TUNEX_STEAM_DIR", sroot);
                    try
                    {
                        List<SteamGame> inst = SteamLib.Installed();
                        check(inst.Count == 1 && inst[0].AppId == 252490 && inst[0].Name == "Rust", "библиотека Steam (копия): найдено " + inst.Count + ", служебный пакет пропущен");
                    }
                    finally { Environment.SetEnvironmentVariable("TUNEX_STEAM_DIR", null); try { Directory.Delete(sroot, true); } catch { } }
                    check(true, "Steam на этом ПК: " + (SteamLib.Present ? "установлен, игр " + SteamLib.Installed().Count : "не найден"));

                    // Таблица FPS: опорная система даёт опорные числа, сильнее видеокарта — не меньше FPS, видеокарты из таблицы известны
                    {
                        bool cb, eb; bool okRef = true, okMono = true; string unknown = "";
                        foreach (PopularGame pg in FpsData.Games)
                        {
                            int hi = FpsData.Estimate(pg, Preset.High1080, FpsData.RefGpu, FpsData.RefCpu, out cb, out eb);
                            int want = Math.Min(Math.Min(pg.High, pg.CpuCap), pg.EngineCap > 0 ? pg.EngineCap : int.MaxValue);
                            if (Math.Abs(hi - want) > 5) okRef = false;
                            int prevF = -1;
                            List<int> scores = new List<int>();
                            foreach (string gn in FpsData.TableGpus) scores.Add(FpsData.GpuScore(gn));
                            scores.Sort();
                            foreach (int gs in scores)
                            {
                                int f = FpsData.Estimate(pg, Preset.Low1080, gs, FpsData.RefCpu, out cb, out eb);
                                if (f < prevF - 5) okMono = false;
                                prevF = Math.Max(prevF, f);
                            }
                        }
                        foreach (string gn in FpsData.TableGpus) if (FpsData.GpuScore(gn) <= 0) unknown += gn + "; ";
                        foreach (string[] c in FpsData.TableCpus) if (FpsData.CpuScore(c[0]) <= 0) unknown += c[0] + "; ";
                        check(okRef && okMono && unknown == "", "таблица FPS: опорные числа " + (okRef ? "сходятся" : "НЕ сходятся") + ", рост с видеокартой " + (okMono ? "есть" : "НЕТ") + (unknown != "" ? ", неизвестны: " + unknown : ""));
                    }

                    // Живой запрос к Steam (без интернета — не ошибка, а «нет данных»)
                    PcProfile pp = PcProfile.From(PcCheck.Collect());
                    log.AppendLine("      этот ПК для игр: видео " + pp.Gpu + " (" + pp.GpuName + "), ЦП " + pp.Cpu + " (" + pp.CpuName + "), память " + Math.Round(pp.RamGb, 1) + " ГБ");
                    foreach (int id in new int[] { 252490, 730, 1172470 })
                    {
                        bool net; GameReq gr = SteamReq.Get(id, out net);
                        if (gr.Error != null) { log.AppendLine("      Steam " + id + ": " + gr.Error); continue; }
                        GameVerdict gv = GameVerdict.Make(pp, gr);
                        log.AppendLine("      Steam " + id + " «" + gr.Name + "» (" + (net ? "из сети" : "из кэша") + "): " + gv.Title);
                        foreach (PartResult pr in gv.Parts) log.AppendLine("          " + pr.Part + " — " + pr.Text);
                        if (gr.Min != null) log.AppendLine("          мин: ЦП «" + gr.Min.CpuText + "» → " + gr.Min.Cpu + ", видео «" + gr.Min.GpuText + "» → " + gr.Min.Gpu);
                        if (gr.Rec != null) log.AppendLine("          рек: ЦП «" + gr.Rec.CpuText + "» → " + gr.Rec.Cpu + ", видео «" + gr.Rec.GpuText + "» → " + gr.Rec.Gpu);
                    }
                }

                // 3. Электропитание: чтение без записи
                Tweak cpu = Catalog.Resolve("power.cpumin");
                check(cpu.IsAvailable(), "настройки схемы питания читаются: " + cpu.Capture());
                check(Power.Schemes().Count > 0, "схемы питания: " + Power.Schemes().Count + ", активная «" + Power.Name(Power.Active()) + "»");

                // 4. Каталог: каждая настройка читается без исключений
                foreach (KeyValuePair<string, Tweak> kv in Catalog.All)
                {
                    string state;
                    try { state = kv.Value.IsAvailable() ? (kv.Value.ReadEnabled() ? "вкл" : "выкл") : "недоступно: " + kv.Value.UnavailableReason; }
                    catch (Exception ex) { state = "ОШИБКА " + ex.Message; fails++; }
                    log.AppendLine("      " + kv.Value.Id + " = " + state);
                }
                sensors.Dispose();
            }
            catch (Exception ex) { log.AppendLine("FAIL  исключение: " + ex); fails++; }
            log.AppendLine(fails == 0 ? "ИТОГ: всё прошло" : "ИТОГ: ошибок " + fails);
            File.WriteAllText(reportPath, log.ToString(), Encoding.UTF8);
        }

        static List<string> Titles(List<Finding> list)
        {
            List<string> t = new List<string>();
            foreach (Finding f in list) t.Add(f.Title);
            return t;
        }

        // Выдуманный ПК со скрытыми проблемами — для самопроверки и для просмотра интерфейса (--pcdemo)
        // Выдуманные 2 минуты игры для самопроверки и --lagdemo
        public static List<LagFrame> FakeLag(string kind)
        {
            List<LagFrame> l = new List<LagFrame>();
            Random r = new Random(7);
            DateTime t0 = DateTime.Now.AddSeconds(-120);
            for (int i = 0; i < 120; i++)
            {
                LagFrame f = new LagFrame(); f.T = t0.AddSeconds(i);
                bool hot = i >= 104 && i <= 111;
                f.Cpu = 38 + r.Next(10); f.Gpu = 70 + r.Next(15); f.Ram = 62 + r.Next(3); f.AvailGb = 5.8f; f.CpuTemp = 68; f.GpuTemp = 66;
                f.Disk = 3 + r.Next(8); f.DiskName = "D:";
                ProcLoad game = new ProcLoad(); game.Name = "cs2"; game.Cpu = 30 + r.Next(6); game.MemGb = 3.1f; game.DiskMb = 0.4f; f.Top.Add(game);
                ProcLoad dc = new ProcLoad(); dc.Name = "discord"; dc.Cpu = 1.5f; dc.MemGb = 0.4f; f.Top.Add(dc);
                if (hot && kind == "disk") { f.Disk = 96 + r.Next(5); ProcLoad d = new ProcLoad(); d.Name = "msmpeng"; d.Cpu = 9; d.DiskMb = 85; d.MemGb = 0.3f; f.Top.Add(d); }
                if (hot && kind == "game") { f.Disk = 99; game.DiskMb = 120; }
                if (hot && kind == "cpu") { f.Cpu = 96; ProcLoad c = new ProcLoad(); c.Name = "chrome"; c.Cpu = 40 + (i == 107 ? 5 : 0); c.MemGb = 1.9f; f.Top.Add(c); }
                if (hot && kind == "ram") { f.Ram = 97; f.AvailGb = 0.25f; f.Faults = 900; game.MemGb = 5.5f; ProcLoad c = new ProcLoad(); c.Name = "chrome"; c.MemGb = 2.2f; c.Cpu = 3; f.Top.Add(c); }
                if (kind == "update" && i == 100) f.Started.Add("tiworker");
                l.Add(f);
            }
            return l;
        }

        public static LagMoment LagDemo()
        {
            LagMoment m = LagAnalyzer.Analyze(FakeLag("disk"), "cs2");
            m.Demo = true;
            return m;
        }

        public static PcSpecs HiddenDemo()
        {
            PcSpecs hid = new PcSpecs(); hid.Threads = 12;
            GpuInfo hi = new GpuInfo(); hi.Name = "Intel(R) UHD Graphics 770"; hi.Integrated = true; hid.Gpus.Add(hi);
            GpuInfo hd2 = new GpuInfo(); hd2.Name = "NVIDIA GeForce RTX 3060"; hd2.DriverDate = DateTime.Now.AddDays(-30); hid.Gpus.Add(hd2);
            GpuInfo off = new GpuInfo(); off.Name = "AMD Radeon RX 580"; off.Error = 22; hid.Gpus.Add(off);
            MonitorInfo hm = new MonitorInfo(); hm.Name = "Samsung"; hm.Device = "\\\\.\\DISPLAY8"; hm.Hz = 144; hm.Rates.Add(144); hm.Adapter = "Intel(R) UHD Graphics 770"; hid.Monitors.Add(hm);
            DiskInfo sd = new DiskInfo(); sd.Name = "Samsung 980"; sd.Ssd = true; sd.System = true; sd.Letters = "C"; sd.Size = 1L << 40; sd.Free = 400L << 30; hid.Disks.Add(sd);
            DiskInfo hh = new DiskInfo(); hh.Name = "ST2000"; hh.Hdd = true; hh.Letters = "D"; hh.Size = 2L << 40; hid.Disks.Add(hh);
            foreach (string gn in new string[] { "Cyberpunk 2077", "Rust", "Dota 2", "Elden Ring" }) { GameSpot gs = new GameSpot(); gs.Name = gn; gs.Letter = 'D'; hid.Games.Add(gs); }
            GameSpot gc = new GameSpot(); gc.Name = "Counter-Strike 2"; gc.Letter = 'C'; hid.Games.Add(gc);
            hid.PagefileKnown = true; hid.PagefileOff = true; hid.BasicAdapter = true; hid.WifiWithPort = true; hid.NetKnown = true;
            return hid;
        }
    }
}
