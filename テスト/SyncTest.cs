using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static class SyncTest
{
    static readonly Dictionary<string, KeyValuePair<string, byte[]>> files = new Dictionary<string, KeyValuePair<string, byte[]>>();
    static volatile string lastPage, lastPolicy;
    static string account = "acct1", challenge, mode = "", lastScope;
    static int uploads, next, failed, passed, refreshes;
    static readonly object gate = new object();
    const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Public;

    static void Serve(HttpListenerContext c)
    {
        string path = c.Request.Url.AbsolutePath, q = c.Request.Url.Query, method = c.Request.HttpMethod;
        byte[] body; using (var m = new MemoryStream()) { c.Request.InputStream.CopyTo(m); body = m.ToArray(); }
        string text = Encoding.UTF8.GetString(body); byte[] reply = new byte[0]; int status = 200;
        lock (gate)
        {
            if (mode == "down" ) status = 500;
            else if (path == "/token")
            {
                if (text.Contains("grant_type=authorization_code"))
                {
                    string v = Regex.Match(text, "code_verifier=([^&]+)").Groups[1].Value;
                    string h; using (var s = SHA256.Create()) h = Convert.ToBase64String(s.ComputeHash(Encoding.ASCII.GetBytes(v))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
                    if (h != challenge) { status = 400; reply = Encoding.UTF8.GetBytes("{\"error\":\"pkce\"}"); }
                    else reply = Encoding.UTF8.GetBytes("{\"access_token\":\"A\",\"refresh_token\":\"R\",\"expires_in\":3600,\"scope\":\"" + (mode == "noscope" ? "other" : GoogleDrive.Scope) + "\"}");
                }
                else if (mode == "expired") { status = 400; reply = Encoding.UTF8.GetBytes("{\"error\":\"invalid_grant\"}"); }
                else { refreshes++; reply = Encoding.UTF8.GetBytes("{\"access_token\":\"A\",\"expires_in\":3600}"); }
            }
            else if (c.Request.Headers["Authorization"] != "Bearer A" || mode == "expired") status = 401;
            else if (mode == "401once") { mode = ""; status = 401; }
            else if (path.EndsWith("/about")) reply = Encoding.UTF8.GetBytes("{\"user\":{\"permissionId\":\"" + account + "\",\"emailAddress\":\"user@example.com\"}}");
            else if (path.StartsWith("/upload/"))
            {
                if (mode == "noupload") status = 403;
                else
                {
                    uploads++;
                    if (method == "POST")
                    {
                        var m = Regex.Match(text, "\"name\":\"([^\"]+)\",\"parents\":\\[\"appDataFolder\"\\].*?application/json\r\n\r\n(.*)\r\n--dayledge", RegexOptions.Singleline);
                        files[account + "/f" + (++next)] = new KeyValuePair<string, byte[]>(m.Groups[1].Value, Encoding.UTF8.GetBytes(m.Groups[2].Value));
                        reply = Encoding.UTF8.GetBytes("{}");
                    }
                    else { string id = account + "/" + path.Split('/').Last(); files[id] = new KeyValuePair<string, byte[]>(files[id].Key, body); }
                }
            }
            else if (path == "/drive/v3/files")
            {
                // One file per page, to exercise paging.
                var all = files.Where(f => f.Key.StartsWith(account + "/")).OrderBy(f => f.Key).ToList();
                var pm = Regex.Match(q, "pageToken=(\\d+)"); int p = pm.Success ? int.Parse(pm.Groups[1].Value) : 0;
                string item = "";
                if (p < all.Count) using (var md5 = MD5.Create())
                    item = "{\"id\":\"" + all[p].Key.Split('/')[1] + "\",\"name\":\"" + all[p].Value.Key + "\",\"md5Checksum\":\"" + BitConverter.ToString(md5.ComputeHash(all[p].Value.Value)).Replace("-", "").ToLower() + "\"}";
                reply = Encoding.UTF8.GetBytes("{" + (p + 1 < all.Count ? "\"nextPageToken\":\"" + (p + 1) + "\"," : "") + "\"files\":[" + item + "]}");
            }
            else reply = files[account + "/" + path.Split('/').Last()].Value;
        }
        c.Response.StatusCode = status;
        c.Response.OutputStream.Write(reply, 0, reply.Length);
        c.Response.Close();
    }

    static void Check(bool ok, string name) { if (ok) passed++; else failed++; Console.WriteLine((ok ? "OK   " : "FAIL ") + name); }

    static T Wait<T>(Task<T> t) { WaitAny(t); return t.Result; }
    static void WaitAny(Task t)
    {
        var f = new DispatcherFrame();
        t.ContinueWith(x => f.Continue = false);
        var until = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        until.Tick += (s, e) => { Console.WriteLine("TIMEOUT"); Environment.Exit(2); }; until.Start();
        if (!t.IsCompleted) Dispatcher.PushFrame(f);
        until.Stop();
        if (t.IsFaulted) throw t.Exception;
    }
    static void Today(Dayledge d)
    {
        var keep = E(d);
        Func<string, int, Priority, bool, Entry> t = (n, day, p, done) => new Entry { Id = Guid.NewGuid(), Title = n, Date = day == 99 ? (DateTime?)null : DateTime.Today.AddDays(day), Priority = p, Done = done };
        Func<Entry[], List<string>> show = list =>
        {
            Set(d, "entries", list.ToList()); Set(d, "page", 0); typeof(Dayledge).GetMethod("Draw", Any).Invoke(d, null);
            var texts = new List<string>(); Action<DependencyObject> walk = null;
            walk = x => { var l = x as System.Windows.Controls.TextBlock; if (l != null) texts.Add(l.Text); foreach (var c in LogicalTreeHelper.GetChildren(x).OfType<DependencyObject>()) walk(c); };
            walk((DependencyObject)d.Content); return texts;
        };
        var future = new[] { t("none", 99, Priority.High, false), t("later", 5, Priority.High, false), t("soonLow", 1, Priority.Low, false), t("soonHigh", 1, Priority.High, false), t("finished", 0, Priority.High, true) };
        var r = show(future);
        Check(r.Contains("全体の To Do") && !r.Contains("今日までの To Do"), "nothing due: whole list heading");
        Check(string.Join(",", r.Where(x => future.Any(f => f.Title == x))) == "soonHigh,soonLow,later,none", "whole list: open only, by date and priority");
        r = show(future.Concat(new[] { t("dueToday", 0, Priority.Low, false) }).ToArray());
        Check(r.Contains("今日までの To Do") && r.Contains("dueToday") && !r.Contains("later") && !r.Contains("全体の To Do"), "due today: only due items");
        r = show(future.Concat(new[] { t("overdue", -1, Priority.Low, false) }).ToArray());
        Check(r.Contains("今日までの To Do") && r.Contains("overdue") && !r.Contains("later"), "overdue counts as due");
        r = show(new[] { t("finished", 3, Priority.Low, true) });
        Check(r.Contains("未完了の To Do はありません。") && !r.Contains("finished"), "nothing open: empty message");
        Check(show(new Entry[0]).Contains("未完了の To Do はありません。"), "no data: empty message");
        r = show(new[] { new Entry { Id = Guid.NewGuid(), Title = "event", Date = DateTime.Today.AddDays(2), IsEvent = true } });
        Check(!r.Contains("event"), "events are not listed as to-dos");
        Set(d, "entries", keep); typeof(Dayledge).GetMethod("Draw", Any).Invoke(d, null);
    }
    static void Schedule(Dayledge d)
    {
        var keep = E(d);
        Func<string, string, string, Entry> ev = (n, s, e) => new Entry { Id = Guid.NewGuid(), Title = n, Date = DateTime.Today, IsEvent = true, Time = s, EndTime = e };
        var a = ev("A", "10:00", "11:00"); var b = ev("B", "10:30", "12:00"); var c = ev("C", "13:00", null); var z = ev("Z", "14:00", "13:00");
        var r = Dayledge.Arrange(new[] { c, b, a, z }).ToDictionary(x => x.Item1.Title);
        Check(r["A"].Item4 == 0 && r["B"].Item4 == 1 && r["A"].Item5 == 2 && r["B"].Item5 == 2, "overlapping events side by side");
        Check(r["C"].Item4 == 0 && r["C"].Item5 == 1 && r["C"].Item3 == 13 * 60 + 30, "no end time: short block alone");
        Check(r["Z"].Item3 == 14 * 60 + 30, "end before start: treated as no end");
        var d1 = ev("D", "10:00", "11:00"); var d2 = ev("E", "11:00", "12:00");
        Check(Dayledge.Arrange(new[] { d1, d2 }).All(x => x.Item5 == 1), "back to back: full width");
        Check(Dayledge.BusyMinutes(new[] { a, b, c }) == 120, "busy time counts overlap once");
        Check(Dayledge.TimeRange(a) == "10:00–11:00" && Dayledge.TimeRange(c) == "13:00" && Dayledge.TimeRange(ev("F", "", null)) == "終日", "time range text");
        Func<List<string>> texts = () =>
        {
            typeof(Dayledge).GetMethod("Draw", Any).Invoke(d, null);
            var list = new List<string>(); Action<DependencyObject> walk = null;
            walk = x => { var l = x as System.Windows.Controls.TextBlock; if (l != null) list.Add(l.Text); foreach (var y in LogicalTreeHelper.GetChildren(x).OfType<DependencyObject>()) walk(y); };
            walk((DependencyObject)d.Content); return list;
        };
        var tomorrow = ev("tomorrow", "09:00", "10:00"); tomorrow.Date = DateTime.Today.AddDays(1);
        var todo = new Entry { Id = Guid.NewGuid(), Title = "todoToday", Date = DateTime.Today };
        Set(d, "entries", new List<Entry> { a, b, c, ev("allday", "", null), todo, tomorrow });
        Set(d, "scheduleDay", DateTime.Today); Set(d, "page", 4);
        var t = texts();
        Check(t.Contains("スケジュール") && t.Contains("A") && t.Contains("B") && !t.Contains("tomorrow"), "schedule shows the day only");
        Check(t.Contains("終日の予定・この日の To Do") && t.Contains("allday") && t.Contains("todoToday"), "all-day events and to-dos listed");
        Check(t.Any(x => x.Contains("3 件") && x.Contains("2時間")), "summary counts events and busy time: " + string.Join("|", t.Where(x => x.Contains("件"))));
        Check(t.Contains("00:00") && t.Contains("23:00"), "all 24 hours shown");
        Set(d, "scheduleDay", DateTime.Today.AddDays(1)); t = texts();
        Check(t.Contains("tomorrow") && !t.Contains("A") && t.Any(x => x.Contains("1 件")), "next day");
        // An older version (before 2.1.0) sends the same change without the end time.
        var mine = new Dictionary<Guid, SyncRecord> { { a.Id, new SyncRecord { Id = a.Id, Stamp = 5, Entry = a } } };
        var old = new Entry { Id = a.Id, Title = a.Title, Date = a.Date, IsEvent = true, Time = a.Time };
        SyncMerge.Merge(mine, new[] { new SyncRecord { Id = a.Id, Stamp = 5, Entry = old } });
        Check(mine[a.Id].Entry.EndTime == "11:00", "older version does not erase the end time");
        mine[a.Id] = new SyncRecord { Id = a.Id, Stamp = 5, Entry = old };
        SyncMerge.Merge(mine, new[] { new SyncRecord { Id = a.Id, Stamp = 5, Entry = a } });
        Check(mine[a.Id].Entry.EndTime == "11:00", "end time is taken from a newer version");
        SyncMerge.Merge(mine, new[] { new SyncRecord { Id = a.Id, Stamp = 6, Entry = old } });
        Check(mine[a.Id].Entry.EndTime == null, "a newer change still wins");
        var known = new[] { new SyncRecord { Id = a.Id, Stamp = 5, Entry = old } };
        Check(SyncMerge.Detect(known, new List<Entry> { a })[a.Id].Stamp > 5, "end time edit is detected");
        Set(d, "entries", keep); Set(d, "page", 0); typeof(Dayledge).GetMethod("Draw", Any).Invoke(d, null);
    }
    static List<string> Texts(Dayledge d)
    {
        typeof(Dayledge).GetMethod("Draw", Any).Invoke(d, null);
        var list = new List<string>(); Action<DependencyObject> walk = null;
        walk = x => { var l = x as System.Windows.Controls.TextBlock; if (l != null) list.Add(l.Text); var c = x as System.Windows.Controls.ContentControl; if (c != null && c.Content is string) list.Add((string)c.Content); foreach (var y in LogicalTreeHelper.GetChildren(x).OfType<DependencyObject>()) walk(y); };
        walk((DependencyObject)d.Content); return list;
    }
    static void Click(Dayledge d, string name)
    {
        System.Windows.Controls.Button found = null; Action<DependencyObject> walk = null;
        walk = x => { var b = x as System.Windows.Controls.Button; if (b != null && System.Windows.Automation.AutomationProperties.GetName(b) == name) found = b; foreach (var y in LogicalTreeHelper.GetChildren(x).OfType<DependencyObject>()) walk(y); };
        walk((DependencyObject)d.Content);
        if (found == null) throw new Exception("no button " + name);
        found.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    }
    static void Settings(Dayledge d)
    {
        var keep = E(d); var folder = Path.GetDirectoryName((string)typeof(EntryStore).GetField("path", Any).GetValue(Get(d, "store")));
        Set(d, "page", 5); var t = Texts(d);
        Check(t.Contains("設定") && t.Contains("表示するとき") && t.Contains("全画面表示のとき") && t.Contains("閉じるボタン（×）"), "settings page");
        Click(d, "表示するとき 表示しない"); Click(d, "表示するとき 常に表示"); Click(d, "全画面表示のとき 隠さない"); Click(d, "閉じるボタン（×） 終了する");
        var saved = AppSettings.Load(folder);
        Check(saved.TaskbarMode == 1 && saved.KeepOnFullscreen && saved.QuitOnClose, "settings saved");
        t = Texts(d); Check(t.Count > 0 && Get(d, "settings") == null ? false : ((AppSettings)Get(d, "settings")).TaskbarMode == 1, "settings applied");
        Click(d, "表示するとき 最小化したとき"); Click(d, "全画面表示のとき 隠す"); Click(d, "閉じるボタン（×） 通知領域に残す");
        saved = AppSettings.Load(folder); Check(saved.TaskbarMode == 0 && !saved.KeepOnFullscreen && !saved.QuitOnClose, "settings back to default");
        Check(new AppSettings().TaskbarMode == AppSettings.TaskbarAlways, "default: always shown");
        File.WriteAllText(AppSettings.PathIn(folder), "{broken"); Check(AppSettings.Load(folder).TaskbarMode == AppSettings.TaskbarAlways, "broken settings file: defaults");
        File.WriteAllText(AppSettings.PathIn(folder), "{\"TaskbarMode\":9}"); Check(AppSettings.Load(folder).TaskbarMode == AppSettings.TaskbarAlways, "unknown setting value: defaults");
        File.WriteAllText(AppSettings.PathIn(folder), "{\"TaskbarMode\":0}"); Check(AppSettings.Load(folder).TaskbarMode == AppSettings.TaskbarWhenMinimized, "saved choice is kept");
        File.Delete(AppSettings.PathIn(folder));
        // Today page: short look at the schedule.
        Func<string, int, int, Entry> at = (n, s, e) => new Entry { Id = Guid.NewGuid(), Title = n, Date = DateTime.Today, IsEvent = true, Time = DateTime.Today.AddMinutes(s).ToString("HH:mm"), EndTime = DateTime.Today.AddMinutes(e).ToString("HH:mm") };
        int now = DateTime.Now.Hour * 60 + DateTime.Now.Minute;
        var cur = at("curEv", Math.Max(0, now - 10), Math.Min(1439, now + 50)); var nxt = at("nextEv", Math.Min(1430, now + 60), Math.Min(1439, now + 90));
        var hidden = at("calOnly", Math.Max(0, now - 5), Math.Min(1439, now + 5)); hidden.NotInSchedule = true;
        Set(d, "entries", new List<Entry> { cur, nxt, hidden }); Set(d, "page", 0); t = Texts(d);
        Check(t.Contains("今日のスケジュール") && t.Contains("いま") && t.Any(x => x.Contains("curEv")) && t.Any(x => x.Contains("nextEv")), "today: now and next " + now);
        Check(!t.Any(x => x.Contains("calOnly") && x.Contains("　")) && t.Contains("calOnly"), "today: calendar-only event not in the schedule look, still in the list");
        Set(d, "entries", new List<Entry>()); t = Texts(d); Check(t.Contains("時間の決まった予定はありません。"), "today: no schedule");
        // Calendar only events stay out of the schedule.
        Set(d, "entries", new List<Entry> { cur, hidden }); Set(d, "scheduleDay", DateTime.Today); Set(d, "page", 4); t = Texts(d);
        Check(t.Contains("curEv") && !t.Contains("calOnly") && t.Any(x => x.Contains("カレンダーだけに表示する予定が 1 件")), "schedule leaves out calendar-only events");
        Set(d, "page", 2); Set(d, "selectedDay", DateTime.Today); Set(d, "month", new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)); t = Texts(d);
        Check(t.Contains("calOnly") && t.Any(x => x.Contains("カレンダーだけ")) && t.Any(x => x.Contains(cur.Time + "–" + cur.EndTime)), "calendar shows both, with end times");
        Check(t.Contains("スケジュールで見る"), "calendar links to the schedule");
        // Older versions do not know the flag.
        var old = new Entry { Id = hidden.Id, Title = hidden.Title, Date = hidden.Date, IsEvent = true, Time = hidden.Time, EndTime = hidden.EndTime };
        var mine = new Dictionary<Guid, SyncRecord> { { hidden.Id, new SyncRecord { Id = hidden.Id, Stamp = 7, Entry = hidden } } };
        SyncMerge.Merge(mine, new[] { new SyncRecord { Id = hidden.Id, Stamp = 7, Entry = old } });
        Check(mine[hidden.Id].Entry.NotInSchedule, "older version does not erase calendar only");
        Check(SyncMerge.Detect(new[] { new SyncRecord { Id = hidden.Id, Stamp = 7, Entry = old } }, new List<Entry> { hidden })[hidden.Id].Stamp > 7, "calendar only change is detected");
        Set(d, "entries", keep); Set(d, "page", 0); typeof(Dayledge).GetMethod("Draw", Any).Invoke(d, null);
    }
    static List<System.Windows.Controls.Button> Buttons(Window w)
    {
        var list = new List<System.Windows.Controls.Button>(); Action<DependencyObject> walk = null;
        walk = x => { var b = x as System.Windows.Controls.Button; if (b != null) list.Add(b); foreach (var y in LogicalTreeHelper.GetChildren(x).OfType<DependencyObject>()) walk(y); };
        walk((DependencyObject)w.Content); return list;
    }
    static List<string> WinTexts(Window w)
    {
        var list = new List<string>(); Action<DependencyObject> walk = null;
        walk = x => { var l = x as System.Windows.Controls.TextBlock; if (l != null) list.Add(l.Text); var c = x as System.Windows.Controls.ContentControl; if (c != null && c.Content is string) list.Add((string)c.Content); foreach (var y in LogicalTreeHelper.GetChildren(x).OfType<DependencyObject>()) walk(y); };
        walk((DependencyObject)w.Content); return list;
    }
    static void Press(Window w, string name)
    {
        var b = Buttons(w).FirstOrDefault(x => System.Windows.Automation.AutomationProperties.GetName(x) == name || (x.Content as string) == name);
        if (b == null) throw new Exception("no button " + name);
        b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    }
    static void GuideShot(Window w, string file)
    {
        var v = (FrameworkElement)w.Content; v.Measure(new Size(1000, 760)); v.Arrange(new Rect(0, 0, 1000, 760)); v.UpdateLayout();
        var r = new RenderTargetBitmap(1000, 760, 96, 96, PixelFormats.Pbgra32); r.Render(v);
        var p = new PngBitmapEncoder(); p.Frames.Add(BitmapFrame.Create(r)); using (var s = File.Create(file)) p.Save(s);
    }
    static void Guide(Dayledge d, string shots)
    {
        var folder = Path.GetDirectoryName((string)typeof(EntryStore).GetField("path", Any).GetValue(Get(d, "store")));
        var keepSettings = Get(d, "settings"); var keepLeft = Get(d, "miniOnLeft");
        if (File.Exists(AppSettings.PathIn(folder))) File.Delete(AppSettings.PathIn(folder));
        Set(d, "settings", new AppSettings()); Set(d, "miniOnLeft", true);
        d.StartGuide(); var t = WinTexts(d);
        Check(t.Contains("Dayledge へようこそ") && t.Contains("1 / 5") && t.Contains("スキップ") && !t.Contains("戻る") && !t.Contains("Google 連携") , "guide: welcome page fills the window");
        GuideShot(d, shots + "\\guide-1.png");
        Press(d, "設定を始める"); t = WinTexts(d);
        Check(t.Contains("タスクバーの表示") && t.Contains("2 / 5") && t.Contains("いつも表示します。") && t.Contains("戻る"), "guide: taskbar page, always by default");
        GuideShot(d, shots + "\\guide-2.png");
        Press(d, "表示するとき 表示しない"); t = WinTexts(d); Check(t.Contains("タスクバーには表示しません。"), "guide: preview follows the choice");
        // 2.4.2: the strip starts on the left, so the guide shows the left side chosen; pick the right one.
        var guideState = Get(d, "guide");
        Check((bool)guideState.GetType().GetField("Left").GetValue(guideState), "guide: left side by default");
        Press(d, "表示するとき 最小化したとき"); Press(d, "表示する位置 右側"); Press(d, "全画面表示のとき 隠さない");
        Check(!File.Exists(AppSettings.PathIn(folder)) && (bool)Get(d, "miniOnLeft"), "guide: nothing saved before finishing");
        typeof(Dayledge).GetMethod("Draw", Any).Invoke(d, null); t = WinTexts(d); Check(t.Contains("2 / 5"), "guide: stays on redraw");
        Press(d, "次へ"); t = WinTexts(d);
        Check(t.Contains("起動と終了") && t.Contains("3 / 5"), "guide: start and close page");
        Press(d, "閉じるボタン（×） 終了する");
        Press(d, "戻る"); t = WinTexts(d); Check(t.Contains("2 / 5") && t.Contains("Dayledge を最小化している間だけ表示します。"), "guide: back keeps choices");
        Press(d, "次へ"); Press(d, "次へ"); t = WinTexts(d); Check(t.Contains("4 / 5") && t.Contains("起きる・寝る時刻"), "guide: wake and sleep page, none by default"); Press(d, "次へ"); t = WinTexts(d);
        Check(t.Contains("準備ができました") && t.Contains("最小化したとき・右側") && t.Contains("隠さない") && t.Contains("終了する") && !t.Contains("スキップ") && t.Contains("設定しない"), "guide: summary");
        GuideShot(d, shots + "\\guide-4.png");
        Press(d, "始める");
        var saved = AppSettings.Load(folder);
        Check(File.Exists(AppSettings.PathIn(folder)) && saved.TaskbarMode == 0 && saved.KeepOnFullscreen && saved.QuitOnClose && !(bool)Get(d, "miniOnLeft"), "guide: choices saved on finish");
        // The side file: none or "Left" starts on the left, "Right" stays on the right (2.4.2).
        var sideFile = (string)typeof(EntryStore).GetProperty("MiniSidePath", Any).GetValue(Get(d, "store"));
        Check(File.Exists(sideFile) && File.ReadAllText(sideFile) == "Right" && !Dayledge.MiniStartsOnLeft(sideFile), "strip side: right stays right");
        File.WriteAllText(sideFile, "Left"); Check(Dayledge.MiniStartsOnLeft(sideFile), "strip side: left stays left");
        File.Delete(sideFile); Check(Dayledge.MiniStartsOnLeft(sideFile), "strip side: left when never chosen");
        t = WinTexts(d); Check(Get(d, "guide") == null && t.Contains("Google 連携") && ((AppSettings)Get(d, "settings")).QuitOnClose, "guide: pages come back, settings applied");
        // Skipping keeps the defaults and is not asked again.
        File.Delete(AppSettings.PathIn(folder)); Set(d, "settings", new AppSettings());
        d.StartGuide(); Press(d, "設定を始める"); Press(d, "表示するとき 表示しない"); Press(d, "スキップ");
        saved = AppSettings.Load(folder);
        Check(File.Exists(AppSettings.PathIn(folder)) && saved.TaskbarMode == AppSettings.TaskbarAlways && !saved.QuitOnClose && Get(d, "guide") == null, "guide: skip keeps defaults and writes the file");
        var bar = TaskbarColors.Current((Theme)Get(d, "theme")); Check(bar.Ink != null && bar.Rest != null, "taskbar colours");
        File.Delete(AppSettings.PathIn(folder)); Set(d, "settings", keepSettings); Set(d, "miniOnLeft", keepLeft);
        var side = (string)typeof(EntryStore).GetProperty("MiniSidePath", Any).GetValue(Get(d, "store")); if (File.Exists(side)) File.Delete(side);
        Set(d, "page", 0); typeof(Dayledge).GetMethod("Draw", Any).Invoke(d, null);
    }
    // 2.3.3: the strip widens into the free part of the taskbar, and what it shows can be chosen.
    static void Strip(Dayledge d, string shots)
    {
        var folder = Path.GetDirectoryName((string)typeof(EntryStore).GetField("path", Any).GetValue(Get(d, "store")));
        var keep = E(d); var keepSettings = Get(d, "settings");
        Func<int, int, TaskbarSpace.Span> sp = (l, r) => new TaskbarSpace.Span(l, r);
        // Centred icons at 1920: Start 496.., apps to 1425, tray from 1539.
        var bar = new List<TaskbarSpace.Span> { sp(496, 541), sp(543, 763), sp(765, 1425), sp(1539, 1920) };
        var l1 = TaskbarSpace.Free(bar, 0, 1920, true, 100, 6).Value; var r1 = TaskbarSpace.Free(bar, 0, 1920, false, 100, 6).Value;
        Check(l1.Left == 0 && l1.Right == 490 && r1.Left == 1431 && r1.Right == 1533, "free space: centred icons " + l1.Left + "-" + l1.Right + " / " + r1.Left + "-" + r1.Right);
        // Widgets at the far left take that part.
        bar.Add(sp(0, 160)); var l2 = TaskbarSpace.Free(bar, 0, 1920, true, 100, 6).Value;
        Check(l2.Left == 166 && l2.Right == 490, "free space: after widgets");
        // Icons at the left: both sides use the one gap.
        var lefty = new List<TaskbarSpace.Span> { sp(0, 44), sp(46, 600), sp(1600, 1920) };
        var l3 = TaskbarSpace.Free(lefty, 0, 1920, true, 100, 6).Value; var r3 = TaskbarSpace.Free(lefty, 0, 1920, false, 100, 6).Value;
        Check(l3.Left == 606 && l3.Right == 1594 && r3.Left == 606 && r3.Right == 1594, "free space: icons at the left");
        // Small gaps between buttons are not used; with no room the widest gap comes back.
        var full = new List<TaskbarSpace.Span> { sp(0, 900), sp(940, 1920) };
        var w = TaskbarSpace.Free(full, 0, 1920, true, 100, 6).Value; Check(w.Left == 906 && w.Right == 934, "free space: no room, widest gap");
        Check(TaskbarSpace.Free(new[] { sp(0, 1920) }, 0, 1920, true, 100, 6) == null, "free space: none");
        Check(TaskbarSpace.Occupied(IntPtr.Zero, 0, 0, 100, 40) == null, "reading a missing taskbar fails quietly");

        // What the strip shows.
        var now = DateTime.Today.AddHours(12);
        Func<string, int, int, DateTime, Entry> ev = (n, sm, e, day) => new Entry { Id = Guid.NewGuid(), Title = n, Date = day, IsEvent = true, Time = day.AddMinutes(sm).ToString("HH:mm"), EndTime = e < 0 ? null : day.AddMinutes(e).ToString("HH:mm") };
        var list = new List<Entry> { ev("past", 540, 600, DateTime.Today), ev("cur", 690, 750, DateTime.Today), ev("later", 840, 900, DateTime.Today),
            ev("tmr", 600, 660, DateTime.Today.AddDays(1)),
            new Entry { Id = Guid.NewGuid(), Title = "todo1", Priority = Priority.High, Date = DateTime.Today.AddDays(-1) } };
        Set(d, "entries", list);
        var s = new AppSettings(); Set(d, "settings", s);
        Func<List<string>> lines = () => d.StripLines(DateTime.Today, now).ToList();
        var x = lines();
        Check(x.Count == 4 && x[0] == "09:00–10:00　past" && x[3] == "To Do　期限切れ・高　todo1", "strip: same lines as before by default " + string.Join("|", x));
        s.StripCountdown = true; s.StripNoPast = true; s.StripTomorrow = true; x = lines();
        Check(x.Count == 4 && x[0] == "11:30–12:30　cur（いま・残り30分）" && x[1] == "14:00–15:00　later（あと2時間）" && x[2] == "明日　10:00–11:00　tmr", "strip: time left, past hidden, tomorrow " + string.Join("|", x));
        s.StripNoTimes = true; s.StripNoPriority = true; x = lines();
        Check(x[0] == "cur（いま・残り30分）" && x[3] == "To Do　期限切れ　todo1", "strip: no times, no priority");
        s.StripNoEvents = true; x = lines(); Check(x.Count == 1 && x[0].Contains("todo1"), "strip: To Do only");
        s.StripNoEvents = false; s.StripNoTodos = true; x = lines(); Check(x.Count == 3 && !x.Any(t => t.Contains("todo1")), "strip: events only");
        var count = (string)typeof(Dayledge).GetMethod("StripCountText", Any).Invoke(d, new object[] { DateTime.Today });
        Check(count == "予定 3", "strip: count follows the choice " + count);

        // Settings page: choices are saved and shown.
        Set(d, "settings", new AppSettings()); Set(d, "page", 5); typeof(Dayledge).GetMethod("Draw", Any).Invoke(d, null);
        var tx = Texts(d); Check(tx.Contains("表示の広さ") && tx.Contains("表示する内容") && tx.Contains("予定と To Do") && tx.Contains("予定や To Do が複数あるとき"), "settings: strip rows");
        Click(d, "表示の広さ 広め"); Click(d, "表示する内容 ロゴ（表示中）"); Click(d, "表示する内容 日付（非表示）"); Click(d, "予定と To Do 残り時間（非表示）");
        Click(d, "予定と To Do 予定（表示中）"); Click(d, "予定と To Do To Do（表示中）"); Click(d, "予定や To Do が複数あるとき 入るだけ並べる");
        var saved = AppSettings.Load(folder);
        Check(saved.StripWidth == 2 && saved.StripNoMark && saved.StripDate && saved.StripCountdown && saved.StripSideBySide, "settings: strip choices saved");
        Check(saved.StripNoTodos && !saved.StripNoEvents, "settings: turning off both keeps one");
        Click(d, "表示の広さ 空いている幅いっぱい"); Check(AppSettings.Load(folder).StripWidth == 0, "settings: full width");
        File.WriteAllText(AppSettings.PathIn(folder), "{\"TaskbarMode\":1,\"StripWidth\":9,\"StripNoEvents\":true,\"StripNoTodos\":true}");
        var odd = AppSettings.Load(folder); Check(odd.StripWidth == 0 && !odd.StripNoEvents && !odd.StripNoTodos, "settings: odd strip values fixed");
        File.WriteAllText(AppSettings.PathIn(folder), "{\"TaskbarMode\":1}");
        var older = AppSettings.Load(folder); Check(older.StripWidth == 0 && !older.StripNoMark && !older.StripDate && !older.StripSideBySide, "settings: file from 2.3.2 keeps the old look, full width");
        if (shots != null) { Set(d, "page", 5); Shot5(d, shots + "\\strip-settings.png"); }

        // The strip itself, drawn off screen: wider text asks for more width.
        Set(d, "settings", new AppSettings()); Set(d, "entries", list);
        var mini = new Window { Width = 900, Height = 48, WindowStyle = WindowStyle.None, ShowInTaskbar = false, Left = -5000, Top = -5000, AllowsTransparency = true };
        Set(d, "mini", mini); typeof(Dayledge).GetMethod("DrawMini", Any).Invoke(d, null);
        double one = (double)Get(d, "stripNeed");
        var ss = new AppSettings { StripSideBySide = true, StripDate = true, StripCount = true }; Set(d, "settings", ss); typeof(Dayledge).GetMethod("DrawMini", Any).Invoke(d, null);
        double all = (double)Get(d, "stripNeed");
        Check(one > 150 && all > one + 200, "strip: needed width " + one + " / " + all);
        if (shots != null) StripShot(mini, (int)all, shots + "\\strip-wide.png");
        ss.StripSideBySide = false; ss.StripDate = false; ss.StripCount = false; ss.StripNoMark = true; ss.StripNoToday = true; typeof(Dayledge).GetMethod("DrawMini", Any).Invoke(d, null);
        Check((double)Get(d, "stripNeed") < one, "strip: less shown, narrower");
        Set(d, "settings", new AppSettings()); typeof(Dayledge).GetMethod("DrawMini", Any).Invoke(d, null);
        if (shots != null) StripShot(mini, (int)one, shots + "\\strip-default.png");
        Set(d, "mini", null); Set(d, "miniPopup", null); mini.Close();
        File.Delete(AppSettings.PathIn(folder)); Set(d, "settings", keepSettings); Set(d, "entries", keep); Set(d, "page", 0); typeof(Dayledge).GetMethod("Draw", Any).Invoke(d, null);
    }
    static void Shot5(Dayledge d, string file)
    {
        typeof(Dayledge).GetMethod("Draw", Any).Invoke(d, null);
        var v = (FrameworkElement)d.Content; v.Measure(new Size(1000, 1500)); v.Arrange(new Rect(0, 0, 1000, 1500)); v.UpdateLayout();
        var r = new RenderTargetBitmap(1000, 1500, 96, 96, PixelFormats.Pbgra32); r.Render(v);
        var p = new PngBitmapEncoder(); p.Frames.Add(BitmapFrame.Create(r)); using (var st = File.Create(file)) p.Save(st);
    }
    static void StripShot(Window mini, int width, string file)
    {
        var bg = new System.Windows.Controls.Border { Background = new SolidColorBrush(Color.FromRgb(32, 32, 32)), Child = (UIElement)null };
        var v = (FrameworkElement)mini.Content; mini.Content = null; bg.Child = v;
        bg.Measure(new Size(width, 48)); bg.Arrange(new Rect(0, 0, width, 48)); bg.UpdateLayout();
        var r = new RenderTargetBitmap(width, 48, 96, 96, PixelFormats.Pbgra32); r.Render(bg);
        var p = new PngBitmapEncoder(); p.Frames.Add(BitmapFrame.Create(r)); using (var st = File.Create(file)) p.Save(st);
        bg.Child = null; mini.Content = v;
    }
    // 2.4.0: colours, icons, theme colour, calendar, more for the strip.
    static double Luma(Color c) { Func<double, double> f = v => { v /= 255; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }; return 0.2126 * f(c.R) + 0.7152 * f(c.G) + 0.0722 * f(c.B); }
    static double Contrast(Color a, Color b) { double x = Luma(a), y = Luma(b); return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05); }
    static void Call(Dayledge d, string n, params object[] a) { typeof(Dayledge).GetMethod(n, Any).Invoke(d, a); }
    static void PageShot(FrameworkElement v, int w, int h, string file)
    {
        v.Measure(new Size(w, h)); v.Arrange(new Rect(0, 0, w, h)); v.UpdateLayout();
        var r = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32); r.Render(v);
        var p = new PngBitmapEncoder(); p.Frames.Add(BitmapFrame.Create(r)); using (var s = File.Create(file)) p.Save(s);
    }
    static void V240(Dayledge d, string shots)
    {
        var folder = Path.GetDirectoryName((string)typeof(EntryStore).GetField("path", Any).GetValue(Get(d, "store")));
        var keep = E(d); var keepSettings = Get(d, "settings");
        // Icons from the title.
        Func<string, string> auto = q => { var i = EntryIcons.Auto(q); return i == null ? null : i.Key; };
        Check(auto("数学の宿題") == "study" && auto("ゲームのイベント周回") == "game" && auto("ﾊﾟｿｺﾝのバックアップ") == "pc" && auto("ＰＣ作業") == "pc",
            "icons: by the title, half and full width " + auto("数学の宿題") + auto("ゲームのイベント周回"));
        Check(auto("げーむ") == "game" && auto("友達とランチ") == "meal" && auto("歯医者") == "health" && auto("Dayledge の開発") == "code" && auto("英会話レッスン") == "language",
            "icons: hiragana, longest word wins " + auto("げーむ") + auto("友達とランチ") + auto("歯医者") + auto("Dayledge の開発") + auto("英会話レッスン"));
        Check(auto("pcb の基板") == "hardware" && auto("pcb") == null && auto("ミーティング") == "meeting" && auto("なにもない") == null, "icons: latin words stand alone, no match is null");
        var face = new Typeface(new FontFamily("Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal); GlyphTypeface gt; face.TryGetGlyphTypeface(out gt);
        Check(EntryIcons.All.Length >= 35 && EntryIcons.All.All(i => gt.CharacterToGlyphMap.ContainsKey(i.Glyph[0])) && EntryIcons.All.Select(i => i.Key).Distinct().Count() == EntryIcons.All.Length,
            "icons: " + EntryIcons.All.Length + " icons, every glyph in the font, keys unique; words " + EntryIcons.All.Sum(i => i.Words.Length));
        var chosen = new Entry { Title = "数学の宿題", Icon = "game" }; var none = new Entry { Title = "数学の宿題", Icon = EntryIcons.NoneKey }; var unknown = new Entry { Title = "数学の宿題", Icon = "future-icon" };
        Check(EntryIcons.For(chosen).Key == "game" && EntryIcons.For(none) == null && EntryIcons.For(unknown).Key == "study", "icons: chosen by hand, none, unknown key falls back to the title");
        // Colours.
        Check(Palette.Hues.Length == 10 && Palette.Hues.Select(h => h.Key).Distinct().Count() == 10 && Palette.Find("blue").Light == Theme.LogoLight && Palette.Find("blue").Dark == Theme.LogoDark, "palette: ten colours, blue is the logo blue");
        Check(Palette.Hues.All(h => Contrast(h.Light, Colors.White) >= 4.5 && Contrast(h.Dark, Color.FromRgb(0x17, 0x17, 0x1A)) >= 4.5 && Contrast(h.Dark, Color.FromRgb(0x2B, 0x2B, 0x2D)) >= 4.5),
            "palette: readable " + string.Join(" ", Palette.Hues.Select(h => h.Key + Math.Round(Contrast(h.Light, Colors.White), 1) + "/" + Math.Round(Contrast(h.Dark, Color.FromRgb(0x2B, 0x2B, 0x2D)), 1))));
        var light = new Theme(false, "red"); Check(((SolidColorBrush)light.Accent).Color == Palette.Find("red").Light && ((SolidColorBrush)new Theme(false).Accent).Color == Theme.LogoLight
            && ((SolidColorBrush)new Theme(true, "nope").Accent).Color == Theme.LogoDark, "theme: chosen colour, blue by default and for unknown");
        // Saved data: new fields kept, old files read, nothing written when unset.
        var path = Path.Combine(folder, "v240-test.json"); var st = new EntryStore(path);
        var ev = new Entry { Id = Guid.NewGuid(), Title = "色つき", Date = DateTime.Today, IsEvent = true, Time = "10:00", Color = "pink", Icon = "music" };
        var plain = new Entry { Id = Guid.NewGuid(), Title = "plain" };
        st.Save(new List<Entry> { ev, plain }); var json = File.ReadAllText(path); var back = st.Load();
        Check(back[0].Color == "pink" && back[0].Icon == "music" && back[1].Color == null && json.Split(new[] { "\"Color\"" }, StringSplitOptions.None).Length == 2, "data: colour and icon saved, not written when unset");
        File.WriteAllText(path, "[{\"Date\":\"2026-12-04\",\"Done\":false,\"Id\":\"" + Guid.NewGuid() + "\",\"IsEvent\":true,\"Notes\":\"\",\"Time\":\"09:00\",\"Title\":\"old\"}]");
        back = st.Load(); Check(back.Count == 1 && back[0].Color == null && back[0].Icon == null, "data: file of 2.3.3 still loads");
        File.WriteAllText(path, "[{\"Color\":\"gold\",\"Icon\":\"x\",\"Id\":\"" + Guid.NewGuid() + "\",\"IsEvent\":false,\"Title\":\"newer\",\"Done\":false,\"Notes\":\"\",\"Time\":\"\"}]");
        back = st.Load(); Check(back[0].Color == "gold" && ((SolidColorBrush)light.EntryInk(back[0].Color)).Color == ((SolidColorBrush)light.Accent).Color, "data: unknown colour is kept and shown in the theme colour");
        File.Delete(path);
        var copy = ev.Copy(); Check(copy != ev && copy.Color == "pink" && copy.Icon == "music" && copy.Time == "10:00" && copy.Date == ev.Date, "entry copy keeps every field");
        // Sync: a colour change is a change; an older computer does not erase it.
        var old = new Entry { Id = ev.Id, Title = ev.Title, Date = ev.Date, IsEvent = true, Time = ev.Time };
        Check(SyncMerge.Detect(new[] { new SyncRecord { Id = ev.Id, Stamp = 5, Entry = old } }, new List<Entry> { ev })[ev.Id].Stamp > 5, "sync: colour change is detected");
        var mine = new Dictionary<Guid, SyncRecord> { { ev.Id, new SyncRecord { Id = ev.Id, Stamp = 9, Entry = ev } } };
        SyncMerge.Merge(mine, new[] { new SyncRecord { Id = ev.Id, Stamp = 9, Entry = old } });
        Check(mine[ev.Id].Entry.Color == "pink" && mine[ev.Id].Entry.Icon == "music", "sync: older version does not erase colour and icon");
        // Done and drag keep the colour.
        var todo = new Entry { Id = Guid.NewGuid(), Title = "宿題", Date = DateTime.Today, Color = "lime", Icon = "goal" };
        var z = Open(Path.Combine(folder, "v240-toggle")); Save(z, new List<Entry> { todo }); Call(z, "Toggle", todo); var t2 = E(z)[0]; z.Close();
        Check(t2.Done && t2.Color == "lime" && t2.Icon == "goal", "done keeps colour and icon");

        // Editor: colour and icon.
        var w = new Window(); Entry got = null;
        w.Content = typeof(Dayledge).GetMethod("EditorContent", Any).Invoke(d, new object[] { w, null, true, DateTime.Today, (Action<Entry>)(x => got = x), "10:00", "11:00" });
        w.Width = 444; w.SizeToContent = SizeToContent.Height; w.ShowInTaskbar = false; w.Left = -5000; w.Show();
        var title = LogicalChildren(w).OfType<System.Windows.Controls.TextBox>().First(); title.Text = "ピアノの練習";
        var wt = WinTexts(w); Check(wt.Contains("自動：音楽・楽器") &&wt.Contains("色") && wt.Contains("アイコン"), "editor: icon follows the title");
        Press(w, "色 紫"); Press(w, "保存"); Check(got != null && got.Color == "purple" && got.Icon == null, "editor: colour saved, icon stays automatic");
        Press(w, "アイコン ゲーム"); got = null; Press(w, "保存"); Check(got.Icon == "game" && WinTexts(w).Contains("ゲーム"), "editor: icon chosen by hand");
        Press(w, "アイコン なし"); Press(w, "色 テーマの色"); got = null; Press(w, "保存"); Check(got.Icon == EntryIcons.NoneKey && got.Color == null, "editor: no icon, theme colour");
        if (shots != null) { Press(w, "アイコン 自動"); Press(w, "色 オレンジ"); w.UpdateLayout(); PageShot((FrameworkElement)w.Content, 444, (int)((FrameworkElement)w.Content).ActualHeight + 10, shots + "\\v240-editor.png"); }
        w.Close();

        // Calendar: taller days, three each, right click shows the day.
        var day = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 15);
        Func<string, string, string, string, Entry> at = (n, sa, e, c) => new Entry { Id = Guid.NewGuid(), Title = n, Date = day, IsEvent = true, Time = sa, EndTime = e, Color = c };
        var list = new List<Entry> { at("数学の宿題", "17:00", "18:00", "green"), at("ゲーム", "21:00", "22:00", "purple"), at("友達とランチ", "12:00", "13:00", "orange"),
            at("歯医者", "09:00", "09:30", "red"), new Entry { Id = Guid.NewGuid(), Title = "パソコンのバックアップ", Date = day, Icon = "pc" } };
        Set(d, "entries", list); Set(d, "page", 2); Set(d, "selectedDay", day); Set(d, "month", new DateTime(day.Year, day.Month, 1));
        var tx = Texts(d); Check(tx.Contains("ほか 2 件") && tx.Contains("09:00 歯医者") && tx.Contains("12:00 友達とランチ"), "calendar: three a day, the rest counted");
        var peek = (FrameworkElement)typeof(Dayledge).GetMethod("DayPeekContent", Any).Invoke(d, new object[] { day });
        var pt = new List<string>(); Action<DependencyObject> walk = null;
        walk = x => { var l = x as System.Windows.Controls.TextBlock; if (l != null) pt.Add(l.Text); var cc = x as System.Windows.Controls.ContentControl; if (cc != null && cc.Content is string) pt.Add((string)cc.Content); foreach (var y in LogicalTreeHelper.GetChildren(x).OfType<DependencyObject>()) walk(y); }; walk(peek);
        Check(pt.Contains(day.ToString("M月d日（ddd）", System.Globalization.CultureInfo.GetCultureInfo("ja-JP"))) && pt.Contains("数学の宿題") && pt.Contains("パソコンのバックアップ") && pt.Contains("09:00–09:30")
            && pt.Contains("スケジュールで見る"), "calendar: right click shows the day's events and To Dos " + string.Join("|", pt));
        var empty = (FrameworkElement)typeof(Dayledge).GetMethod("DayPeekContent", Any).Invoke(d, new object[] { day.AddDays(1) });
        pt.Clear(); walk(empty); Check(pt.Contains("この日の予定・To Do はありません。"), "calendar: right click on an empty day");
        if (shots != null)
        {
            PageShot((FrameworkElement)d.Content, 1000, 1150, shots + "\\v240-calendar.png");
            var holder = new System.Windows.Controls.Border { Background = Brushes.White, Padding = new Thickness(10), Child = peek }; PageShot(holder, 360, 460, shots + "\\v240-peek.png");
            Set(d, "page", 4); Set(d, "scheduleDay", day); Set(d, "scheduleOffset", 8 * 52.0); Set(d, "scheduleJump", false); Call(d, "Draw"); PageShot((FrameworkElement)d.Content, 1000, 900, shots + "\\v240-schedule.png");
        }

        // Strip: now only, now and next, events at the same time, all-day, notes, icons.
        var now = DateTime.Today.AddHours(12);
        Func<string, int, int, Entry> ev2 = (n, sm, e) => new Entry { Id = Guid.NewGuid(), Title = n, Date = DateTime.Today, IsEvent = true,
            Time = DateTime.Today.AddMinutes(sm).ToString("HH:mm"), EndTime = e < 0 ? null : DateTime.Today.AddMinutes(e).ToString("HH:mm") };
        var a1 = ev2("A", 660, 780); var b1 = ev2("B", 690, 750); var c1 = ev2("C", 780, 840); var d1 = ev2("D", 900, 960); var p1 = ev2("P", 540, 600);
        var allday = new Entry { Id = Guid.NewGuid(), Title = "終日", Date = DateTime.Today, IsEvent = true, Time = "", Notes = "持ち物\n二行目" };
        Set(d, "entries", new List<Entry> { p1, a1, b1, c1, d1, allday });
        var s = new AppSettings { StripNoTodos = true }; Set(d, "settings", s);
        Func<string> lines = () => string.Join("|", d.StripLines(DateTime.Today, now));
        Check(lines() == "終日　終日|09:00–10:00　P|11:00–13:00　A|11:30–12:30　B|13:00–14:00　C|15:00–16:00　D", "strip: all by default " + lines());
        s.StripRange = AppSettings.RangeNow; Check(lines() == "終日　終日|11:00–13:00　A|11:30–12:30　B", "strip: now only " + lines());
        s.StripRange = AppSettings.RangeNowAndNext; Check(lines() == "終日　終日|11:00–13:00　A|11:30–12:30　B|13:00–14:00　C", "strip: now and next " + lines());
        s.StripOverlap = AppSettings.OverlapLatest; Check(lines() == "終日　終日|11:30–12:30　B|13:00–14:00　C", "strip: two at once, the later one " + lines());
        s.StripOverlap = AppSettings.OverlapEarliest; Check(lines() == "終日　終日|11:00–13:00　A|13:00–14:00　C", "strip: two at once, the earlier one " + lines());
        s.StripOverlap = AppSettings.OverlapCombine; Check(lines() == "終日　終日|11:00–13:00　A　＋　11:30–12:30　B|13:00–14:00　C", "strip: two at once, one line " + lines());
        s.StripNoAllDay = true; s.StripNotes = true; s.StripRange = AppSettings.RangeNow; s.StripOverlap = 0; a1.Notes = "教室 3"; Check(lines() == "11:00–13:00　A・教室 3|11:30–12:30　B", "strip: no all-day, first line of the notes " + lines());
        s.StripNoAllDay = false; Check(lines().StartsWith("終日　終日・持ち物|"), "strip: notes of an all-day event");
        var gap = DateTime.Today.AddHours(14).AddMinutes(30); s.StripNoAllDay = true;
        Check(d.StripLines(DateTime.Today, gap).Count() == 0 && ((string)typeof(Dayledge).GetProperty("StripEmptyText", Any).GetValue(d)) == "いまの予定なし", "strip: nothing now, says so");
        var open = ev2("O", 715, -1); Set(d, "entries", new List<Entry> { open }); Check(lines() == "11:55　O", "strip: an event without an end is on for 30 minutes");
        Check(d.StripLines(DateTime.Today, DateTime.Today.AddHours(12).AddMinutes(30)).Count() == 0, "strip: and then over");
        // The strip with icons, colours, clock and larger bold text, drawn off screen.
        Set(d, "entries", new List<Entry> { at("数学の宿題", "11:00", "13:00", "green"), at("ゲーム", "13:00", "14:00", "purple") }.Select(x => { x.Date = DateTime.Today; return x; }).ToList());
        var mini = new Window { Width = 900, Height = 48, WindowStyle = WindowStyle.None, ShowInTaskbar = false, Left = -5000, Top = -5000, AllowsTransparency = true };
        Set(d, "mini", mini); Set(d, "settings", new AppSettings()); Call(d, "DrawMini"); double plainNeed = (double)Get(d, "stripNeed");
        var rich = new AppSettings { StripIcon = true, StripColorMark = true, StripClock = true, StripBold = true, StripFontSize = 2, StripSideBySide = true, StripNoTodos = true };
        Set(d, "settings", rich); Call(d, "DrawMini"); double richNeed = (double)Get(d, "stripNeed");
        var summary = (System.Windows.Controls.TextBlock)Get(d, "miniSummary"); var stripText = string.Concat(summary.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text));
        Check(richNeed > plainNeed && Get(d, "miniClock") != null && summary.FontSize == 15 && stripText.Contains("●") && stripText.Contains("\uE7BE") && stripText.Contains("数学の宿題"), "strip: icon, colour mark, clock, larger bold text " + richNeed + "/" + plainNeed + " " + (Get(d, "miniClock") != null) + " " + summary.FontSize + " " + stripText);
        if (shots != null) StripShot(mini, (int)richNeed, shots + "\\v240-strip.png");
        Set(d, "mini", null); Set(d, "miniPopup", null); Set(d, "miniClock", null); mini.Close();

        // Settings: theme colour and the new strip rows.
        Set(d, "settings", new AppSettings()); Set(d, "page", 5); tx = Texts(d);
        Check(tx.Contains("見た目") && tx.Contains("テーマカラー") && tx.Contains("表示する予定") && tx.Contains("同時に複数の予定があるとき") && tx.Contains("文字の大きさ") && tx.Contains("切り替える間隔"), "settings: 2.4.0 rows");
        Click(d, "テーマカラー 緑"); var saved = AppSettings.Load(folder);
        Check(saved.ThemeColor == "green" && ((Theme)Get(d, "theme")).Hue.Key == "green", "settings: theme colour saved and used");
        if (shots != null) { Set(d, "page", 5); Shot5(d, shots + "\\v240-settings-green.png"); }
        Click(d, "テーマカラー 青"); Check(AppSettings.Load(folder).ThemeColor == null && ((Theme)Get(d, "theme")).Hue.Key == "blue", "settings: back to blue writes nothing");
        Click(d, "表示する予定 今の予定だけ"); Click(d, "同時に複数の予定があるとき 1 行にまとめる"); Click(d, "切り替える間隔 10 秒"); Click(d, "文字の大きさ 大きめ"); Click(d, "文字の太さ 太字");
        Click(d, "表示する内容 時計（非表示）"); Click(d, "予定のアイコン 表示する"); Click(d, "表示する内容 色の印（非表示）"); Click(d, "予定と To Do 終日の予定（表示中）"); Click(d, "予定と To Do メモ（非表示）");
        saved = AppSettings.Load(folder);
        Check(saved.StripRange == 2 && saved.StripOverlap == 3 && saved.StripInterval == 2 && saved.StripFontSize == 2 && saved.StripBold && saved.StripClock && saved.StripIcon && saved.StripColorMark && saved.StripNoAllDay && saved.StripNotes,
            "settings: strip choices of 2.4.0 saved");
        Click(d, "切り替える間隔 3 秒"); Click(d, "文字の大きさ 小さめ"); saved = AppSettings.Load(folder); Check(saved.StripInterval == 1 && saved.StripFontSize == 1, "settings: 3 seconds, smaller");
        if (shots != null) Shot5(d, shots + "\\v240-settings.png");
        File.WriteAllText(AppSettings.PathIn(folder), "{\"TaskbarMode\":1,\"ThemeColor\":\"gold\",\"StripRange\":7,\"StripOverlap\":-1,\"StripInterval\":9,\"StripFontSize\":5}");
        var odd = AppSettings.Load(folder); Check(odd.ThemeColor == null && odd.StripRange == 0 && odd.StripOverlap == 0 && odd.StripInterval == 0 && odd.StripFontSize == 0, "settings: odd 2.4.0 values fixed");
        File.WriteAllText(AppSettings.PathIn(folder), "{\"TaskbarMode\":1,\"StripWidth\":2}");
        odd = AppSettings.Load(folder); Check(odd.ThemeColor == null && odd.StripRange == 0 && !odd.StripIcon && odd.StripWidth == 2, "settings: file from 2.3.3 keeps its look");
        Check(odd.AppMode == 0 && odd.UiScale == 0 && odd.FontChoice == 0 && odd.Corners == 0 && !odd.TintedBackground && !odd.PlainWeekends, "looks: file from before 2.4.2 keeps its look");
        File.WriteAllText(AppSettings.PathIn(folder), "{\"TaskbarMode\":1,\"AppMode\":5,\"UiScale\":9,\"FontChoice\":-1,\"Corners\":3}");
        odd = AppSettings.Load(folder); Check(odd.AppMode == 0 && odd.UiScale == 0 && odd.FontChoice == 0 && odd.Corners == 0, "looks: odd values fixed");
        File.Delete(AppSettings.PathIn(folder));

        // 2.4.2: more about the looks.
        Func<Brush, Color> rgb = b => ((SolidColorBrush)b).Color;
        var before = new Theme(false); var same = new Theme(false, null, new AppSettings());
        Check(rgb(same.Canvas) == rgb(before.Canvas) && rgb(same.Sidebar) == rgb(before.Sidebar) && rgb(same.Saturday) == rgb(before.Saturday) && same.CardCorner == 9 && same.ButtonCorner == 6,
            "looks: default settings look as before");
        Set(d, "settings", new AppSettings()); Set(d, "page", 5); Call(d, "RefreshTheme"); tx = Texts(d);
        Check(tx.Contains("明るさ") && tx.Contains("背景の色") && tx.Contains("画面の大きさ") && tx.Contains("文字の書体") && tx.Contains("角の形") && tx.Contains("土曜日・日曜日の色"), "looks: 2.4.2 rows in the settings");
        Click(d, "明るさ ダーク"); Check(AppSettings.Load(folder).AppMode == 2 && ((Theme)Get(d, "theme")).Dark, "looks: dark");
        Click(d, "明るさ ライト"); Check(AppSettings.Load(folder).AppMode == 1 && !((Theme)Get(d, "theme")).Dark, "looks: light");
        Click(d, "背景の色 テーマカラーで色づける"); var looked = (Theme)Get(d, "theme");
        Check(AppSettings.Load(folder).TintedBackground && rgb(looked.Canvas) != rgb(before.Canvas) && rgb(looked.Sidebar) != rgb(before.Sidebar) && rgb(looked.Card) == rgb(before.Card), "looks: background tinted, cards stay white");
        Click(d, "画面の大きさ とても大きく"); var zoom = ((FrameworkElement)d.Content).LayoutTransform as ScaleTransform;
        Check(AppSettings.Load(folder).UiScale == 3 && zoom != null && zoom.ScaleX == 1.25 && zoom.ScaleY == 1.25, "looks: largest size");
        Click(d, "文字の書体 UD ゴシック"); Check(AppSettings.Load(folder).FontChoice == 2 && d.FontFamily.Source.StartsWith("BIZ UDPGothic"), "looks: UD font " + d.FontFamily.Source);
        Click(d, "角の形 四角"); looked = (Theme)Get(d, "theme"); Check(AppSettings.Load(folder).Corners == 2 && looked.CardCorner == 2 && looked.ButtonCorner == 2, "looks: square corners");
        Click(d, "土曜日・日曜日の色 色をつけない"); looked = (Theme)Get(d, "theme");
        Check(AppSettings.Load(folder).PlainWeekends && rgb(looked.Saturday) == rgb(looked.Ink) && rgb(looked.Sunday) == rgb(looked.Ink), "looks: plain weekends");
        if (shots != null) { Click(d, "明るさ ダーク"); Click(d, "画面の大きさ 標準"); Shot5(d, shots + "\\v242-settings-looks-dark.png"); Set(d, "page", 2); Call(d, "Draw"); HostShot(d, 1100, 1000, shots + "\\v242-calendar-looks-dark.png"); Set(d, "page", 5); Call(d, "Draw"); }
        Click(d, "画面の大きさ 小さめ"); zoom = ((FrameworkElement)d.Content).LayoutTransform as ScaleTransform; Check(AppSettings.Load(folder).UiScale == 1 && zoom != null && zoom.ScaleX == 0.9, "looks: smaller size");
        Click(d, "明るさ Windows に合わせる"); Click(d, "背景の色 グレー"); Click(d, "画面の大きさ 標準"); Click(d, "文字の書体 標準（游ゴシック）"); Click(d, "角の形 標準"); Click(d, "土曜日・日曜日の色 色をつける");
        saved = AppSettings.Load(folder);
        Check(saved.LooksKey == new AppSettings().LooksKey && ((FrameworkElement)d.Content).LayoutTransform == Transform.Identity && d.FontFamily.Source == AppSettings.Fonts[0], "looks: all back to standard");
        File.Delete(AppSettings.PathIn(folder));

        // The tour of 2.4.0, with each page drawn.
        var changes = ((Array)typeof(Dayledge).GetField("Changes", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null)).Cast<object>().ToList();
        var mine240 = changes.Where(c => (string)c.GetType().GetField("Version").GetValue(c) == "2.4.0").ToList();
        Check(mine240.Count == 7, "tour: seven pages for 2.4.0");
        var listType = typeof(List<>).MakeGenericType(changes[0].GetType()); var tourList = (System.Collections.IList)Activator.CreateInstance(listType);
        foreach (var c in mine240) tourList.Add(c);
        Set(d, "tour", tourList);
        for (int i = 0; i < mine240.Count; i++)
        {
            Set(d, "tourStep", i); Call(d, "Draw"); var tt = WinTexts(d);
            Check(tt.Contains((i + 1) + " / 7") && tt.Any(x => x.Contains("2.4.0 の新しいところ")), "tour: page " + (i + 1));
            if (shots != null) HostShot(d, 1000, 820, shots + "\\v240-tour-" + (i + 1) + ".png");
        }
        Set(d, "tour", null);
        // Dark mode and another theme colour, drawn for a look.
        if (shots != null)
        {
            Set(d, "entries", list); Set(d, "theme", new Theme(true, "pink")); Set(d, "page", 2); Call(d, "Draw"); PageShot((FrameworkElement)d.Content, 1000, 1150, shots + "\\v240-calendar-dark-pink.png");
            Set(d, "page", 0); Call(d, "Draw"); PageShot((FrameworkElement)d.Content, 1000, 900, shots + "\\v240-today-dark-pink.png");
            Set(d, "theme", new Theme(false)); Set(d, "page", 2); Call(d, "Draw"); HostShot(d, 1100, 1100, shots + "\\v240-calendar-light.png"); Set(d, "page", 0); Call(d, "Draw"); HostShot(d, 1100, 900, shots + "\\v240-today-light.png");
        }
        Set(d, "settings", keepSettings); Set(d, "entries", keep); Set(d, "page", 0); Call(d, "Draw");
        // This part draws a lot without letting the dispatcher run, so a sync the earlier steps asked for in 3 seconds
        // (syncSoon) would start in the middle of the next steps. Let it run now, as the earlier sections do in passing.
        var soon = (DispatcherTimer)Get(d, "syncSoon"); if (soon.IsEnabled) { soon.Stop(); Sync(d); }
    }
    /// <summary>The second part of 2.4.0: repeating events, the scope question, wake and sleep times, and the rest.</summary>
    static void V240b(Dayledge d, string shots)
    {
        var folder = Path.GetDirectoryName((string)typeof(EntryStore).GetField("path", Any).GetValue(Get(d, "store")));
        var keep = E(d); var keepSettings = Get(d, "settings");
        var ja = System.Globalization.CultureInfo.GetCultureInfo("ja-JP");
        // Which days a repeating event is on.
        var mon = new DateTime(2026, 12, 7); // A Monday.
        Func<int, int, Entry> rep = (kind, days) => new Entry { Id = Guid.NewGuid(), Title = "r", IsEvent = true, Date = mon, Time = "09:00", Repeat = kind, RepeatDays = days };
        var daily = rep(RepeatKind.Daily, 0); var weekly = rep(RepeatKind.Weekly, 0); var monthly = rep(RepeatKind.Monthly, 0); var mwf = rep(RepeatKind.Days, 0x2A);
        Check(RepeatKind.Occurs(daily, mon) && RepeatKind.Occurs(daily, mon.AddDays(5)) && !RepeatKind.Occurs(daily, mon.AddDays(-1)), "repeat: daily, not before its start");
        Check(RepeatKind.Occurs(weekly, mon.AddDays(7)) && !RepeatKind.Occurs(weekly, mon.AddDays(8)) && RepeatKind.Occurs(monthly, new DateTime(2027, 1, 7)) && !RepeatKind.Occurs(monthly, new DateTime(2027, 1, 8)), "repeat: weekly, monthly");
        Check(RepeatKind.Occurs(mwf, mon) && !RepeatKind.Occurs(mwf, mon.AddDays(1)) && RepeatKind.Occurs(mwf, mon.AddDays(2)) && RepeatKind.Occurs(mwf, mon.AddDays(4)) && !RepeatKind.Occurs(mwf, mon.AddDays(5)), "repeat: chosen days");
        var ended = rep(RepeatKind.Daily, 0); ended.RepeatEnd = "2026-12-09"; ended.Skip = new List<string> { "2026-12-08" };
        Check(RepeatKind.Occurs(ended, mon) && !RepeatKind.Occurs(ended, mon.AddDays(1)) && RepeatKind.Occurs(ended, mon.AddDays(2)) && !RepeatKind.Occurs(ended, mon.AddDays(3)), "repeat: a skipped day and an end");
        var odd = rep(9, 0); var todo = rep(RepeatKind.Daily, 0); todo.IsEvent = false;
        Check(RepeatKind.Occurs(odd, mon) && !RepeatKind.Occurs(odd, mon.AddDays(1)) && !RepeatKind.Occurs(todo, mon.AddDays(1)), "repeat: a kind from a newer version shows on its day; To Dos do not repeat");
        Check(RepeatKind.Text(weekly) == "毎週月曜日" && RepeatKind.Text(monthly) == "毎月7日" && RepeatKind.Text(mwf) == "毎週月・水・金曜日" && RepeatKind.Text(rep(RepeatKind.Days, RepeatKind.Weekdays)) == "平日（月〜金）"
            && RepeatKind.Text(ended) == "毎日（12/9まで）", "repeat: words " + RepeatKind.Text(mwf));
        // Saved data: the new fields are kept and not written when unset; sync sees a change.
        var path = Path.Combine(folder, "v240b-test.json"); var st = new EntryStore(path);
        st.Save(new List<Entry> { ended, new Entry { Id = Guid.NewGuid(), Title = "plain" } }); var json = File.ReadAllText(path); var back = st.Load();
        Check(back[0].Repeat == 1 && back[0].RepeatEnd == "2026-12-09" && back[0].Skip.SequenceEqual(new[] { "2026-12-08" }) && json.Split(new[] { "\"Repeat\"" }, StringSplitOptions.None).Length == 2 && !json.Contains("Occurrence") && !json.Contains("Routine"),
            "data: repetition saved, nothing written when unset");
        File.Delete(path);
        var older = new Entry { Id = ended.Id, Title = ended.Title, Date = ended.Date, IsEvent = true, Time = ended.Time };
        Check(SyncMerge.Detect(new[] { new SyncRecord { Id = ended.Id, Stamp = 5, Entry = older } }, new List<Entry> { ended })[ended.Id].Stamp > 5, "sync: a repetition is a change");
        var mine = new Dictionary<Guid, SyncRecord> { { ended.Id, new SyncRecord { Id = ended.Id, Stamp = 9, Entry = ended } } };
        SyncMerge.Merge(mine, new[] { new SyncRecord { Id = ended.Id, Stamp = 9, Entry = older } });
        Check(mine[ended.Id].Entry.Repeat == 1 && mine[ended.Id].Entry.Skip != null, "sync: an older version does not erase the repetition");
        // Every view shows a repeating event on each of its days.
        var today = DateTime.Today;
        var lesson = new Entry { Id = Guid.NewGuid(), Title = "英会話レッスン", IsEvent = true, Date = today.AddDays(-7), Time = "11:00", EndTime = "13:00", Repeat = RepeatKind.Weekly, Color = "pink" };
        var gym = new Entry { Id = Guid.NewGuid(), Title = "ジム", IsEvent = true, Date = today.AddDays(-30), Time = "", Repeat = RepeatKind.Daily };
        Set(d, "entries", new List<Entry> { lesson, gym }); Set(d, "settings", new AppSettings { StripNoTodos = true });
        var on = ((IEnumerable<Entry>)typeof(Dayledge).GetMethod("EventsOn", Any).Invoke(d, new object[] { today })).ToList();
        Check(on.Count == 2 && on.All(x => x.Date == today && x.Occurrence == today) && lesson.Date == today.AddDays(-7), "repeat: the day's copies, the saved event unchanged");
        Check(string.Join("|", d.StripLines(today, today.AddHours(12))) == "終日　ジム|11:00–13:00　英会話レッスン", "repeat: on the strip " + string.Join("|", d.StripLines(today, today.AddHours(12))));
        Set(d, "page", 0); var tx = Texts(d); Check(tx.Contains("英会話レッスン") && tx.Any(x => x.Contains("毎週" + today.ToString("ddd", ja) + "曜日")), "repeat: on today, with its words");
        Set(d, "page", 2); Set(d, "selectedDay", today.AddDays(7)); Set(d, "month", new DateTime(today.AddDays(7).Year, today.AddDays(7).Month, 1));
        tx = Texts(d); Check(tx.Contains("11:00 英会話レッスン") && tx.Contains("英会話レッスン"), "repeat: in the calendar a week on");
        Set(d, "page", 4); Set(d, "scheduleDay", today.AddDays(14)); Set(d, "scheduleOffset", 8 * 52.0); Set(d, "scheduleJump", false); tx = Texts(d);
        Check(tx.Contains("英会話レッスン") && tx.Contains("ジム"), "repeat: in the schedule two weeks on");
        if (shots != null) PageShot((FrameworkElement)d.Content, 1000, 900, shots + "\\v240-repeat-schedule.png");

        // Changing one day of a repeating event asks which ones; a separate data folder, so nothing else changes.
        var dir = Path.Combine(folder, "v240-repeat"); if (Directory.Exists(dir)) Directory.Delete(dir, true);
        var z = Open(dir); var series = new Entry { Id = Guid.NewGuid(), Title = "朝練", IsEvent = true, Date = mon, Time = "07:00", EndTime = "08:00", Repeat = RepeatKind.Daily };
        Func<Entry> fresh = () => series.Copy();
        Func<DateTime, Entry> day = x => ((IEnumerable<Entry>)typeof(Dayledge).GetMethod("EventsOn", Any).Invoke(z, new object[] { x })).First();
        Func<Entry, DateTime, string, Entry> changed = (x, dd, time) => { var c = x.Copy(); c.Date = dd; c.Time = time; c.EndTime = null; return c; };
        Func<Entry, Entry, bool> commit = (o, e) => (bool)typeof(Dayledge).GetMethod("CommitEdit", Any).Invoke(z, new object[] { o, e, z });
        var asked = new List<string>(); int? answer = null;
        z.askRepeatScope = (ow, verb) => { asked.Add(verb); return answer; };
        Save(z, new List<Entry> { fresh() });
        var wed = mon.AddDays(2);
        answer = null; Check(!commit(day(wed), changed(day(wed), wed, "06:00")) && asked.Count == 1 && E(z).Count == 1 && E(z)[0].Time == "07:00", "scope: cancel changes nothing");
        answer = 0; commit(day(wed), changed(day(wed), wed, "06:00"));
        Check(E(z).Count == 2 && day(wed).Time == "06:00" && day(wed).Repeat == 0 && day(mon.AddDays(3)).Time == "07:00" && day(mon).Time == "07:00" && E(z).First(x => x.Id == series.Id).Skip.Contains("2026-12-09"), "scope: this one only");
        Save(z, new List<Entry> { fresh() }); answer = 1; commit(day(wed), changed(day(wed), wed, "06:30"));
        Check(E(z).Count == 2 && day(mon.AddDays(1)).Time == "07:00" && day(wed).Time == "06:30" && day(mon.AddDays(20)).Time == "06:30" && E(z).First(x => x.Id == series.Id).RepeatEnd == "2026-12-08", "scope: this and later");
        Save(z, new List<Entry> { fresh() }); answer = 2; commit(day(wed), changed(day(wed), wed.AddDays(1), "05:30"));
        Check(E(z).Count == 1 && E(z)[0].Id == series.Id && E(z)[0].Time == "05:30" && E(z)[0].Date == mon.AddDays(1) && E(z)[0].Repeat == 1, "scope: all of them, moved by a day");
        Save(z, new List<Entry> { fresh() }); answer = 1; commit(day(mon), changed(day(mon), mon, "06:45"));
        Check(E(z).Count == 1 && E(z)[0].Id == series.Id && E(z)[0].Time == "06:45", "scope: this and later from the first day is all");
        Func<Entry, bool> remove = o => (bool)typeof(Dayledge).GetMethod("CommitDelete", Any).Invoke(z, new object[] { o, z });
        Save(z, new List<Entry> { fresh() }); answer = 0; asked.Clear(); remove(day(wed));
        Check(asked.SequenceEqual(new[] { "削除する" }) && E(z).Count == 1 && !RepeatKind.Occurs(E(z)[0], wed) && RepeatKind.Occurs(E(z)[0], wed.AddDays(1)), "scope: delete this one");
        Save(z, new List<Entry> { fresh() }); answer = 1; remove(day(wed));
        Check(E(z).Count == 1 && E(z)[0].RepeatEnd == "2026-12-08", "scope: delete this and later");
        Save(z, new List<Entry> { fresh() }); answer = 2; remove(day(wed)); Check(E(z).Count == 0, "scope: delete all");
        var single = new Entry { Id = Guid.NewGuid(), Title = "単発", IsEvent = true, Date = mon, Time = "10:00" };
        Save(z, new List<Entry> { single }); asked.Clear(); commit(single, changed(single, mon, "11:00"));
        Check(asked.Count == 0 && E(z)[0].Time == "11:00", "scope: not asked for an event that does not repeat");
        // The editor: the repeat field.
        var w = new Window(); Entry got = null;
        w.Content = typeof(Dayledge).GetMethod("EditorContent", Any).Invoke(d, new object[] { w, null, true, mon, (Action<Entry>)(x => got = x), "10:00", "11:00" });
        w.Width = 444; w.SizeToContent = SizeToContent.Height; w.ShowInTaskbar = false; w.Left = -5000; w.Show();
        LogicalChildren(w).OfType<System.Windows.Controls.TextBox>().First().Text = "英会話";
        Check(WinTexts(w).Contains("繰り返し") && WinTexts(w).Contains("この日だけの予定です。"), "editor: repeat field, none by default");
        Press(w, "繰り返し 毎週"); Check(WinTexts(w).Any(x => x.StartsWith("毎週月曜日、12月7日から")), "editor: weekly hint");
        Press(w, "保存"); Check(got.Repeat == RepeatKind.Weekly && got.RepeatDays == 0, "editor: weekly saved");
        Press(w, "繰り返し 曜日を選ぶ"); Press(w, "曜日 水"); Press(w, "曜日 金"); got = null; Press(w, "保存");
        Check(got.Repeat == RepeatKind.Days && got.RepeatDays == 0x2A, "editor: chosen days saved " + (got == null ? "" : got.RepeatDays.ToString()));
        if (shots != null) { w.UpdateLayout(); PageShot((FrameworkElement)w.Content, 444, (int)((FrameworkElement)w.Content).ActualHeight + 10, shots + "\\v240-editor-repeat.png"); }
        if (shots != null)
        {
            var pop = LogicalChildren(w).OfType<System.Windows.Controls.Primitives.Popup>().First(); var frame = (FrameworkElement)pop.Child; pop.Child = null;
            var holder = new System.Windows.Controls.Border { Background = ((Theme)Get(d, "theme")).Canvas, Padding = new Thickness(10), Child = frame };
            PageShot(holder, 420, 560, shots + "\\v240-icon-picker.png"); holder.Child = null; pop.Child = frame;
        }
        Press(w, "曜日 月（選択中）"); Press(w, "曜日 水（選択中）"); Press(w, "曜日 金（選択中）"); got = null; Press(w, "保存");
        Check(got == null && WinTexts(w).Contains("繰り返す曜日を選んでください。"), "editor: no day chosen is not saved");
        w.Close();

        // Wake and sleep times: settings of their own since 2.4.1 (the marks in the schedule are in V241).
        var times = new string[7]; for (int i = 1; i <= 5; i++) times[i] = "07:00"; times[0] = times[6] = "09:00";
        var rs = new AppSettings();
        Check(Routine.Week(rs, Routine.Wake).All(x => x == null) && Routine.On(rs, Routine.Wake, mon) == null, "routine: none by default");
        Routine.SetWeek(rs, Routine.Wake, times);
        Check(Routine.Same(Routine.Week(rs, Routine.Wake), times) && Routine.On(rs, Routine.Wake, mon) == "07:00" && Routine.On(rs, Routine.Wake, mon.AddDays(5)) == "09:00", "routine: the times of the week");
        Check(Routine.Summary(times) == "平日（月〜金） 07:00、土日 09:00" && Routine.Summary(new string[7]) == "設定しない", "routine: summary " + Routine.Summary(times));
        Routine.SetDay(rs, Routine.Wake, wed, "05:30"); Routine.SetDay(rs, Routine.Wake, mon.AddDays(3), null);
        Check(Routine.On(rs, Routine.Wake, wed) == "05:30" && Routine.On(rs, Routine.Wake, mon.AddDays(3)) == null && Routine.On(rs, Routine.Wake, wed.AddDays(7)) == "07:00"
            && Routine.Changed(rs, Routine.Wake, wed) && !Routine.Changed(rs, Routine.Sleep, wed), "routine: a day of its own, or none that day");
        Routine.ClearDay(rs, Routine.Wake, wed);
        Check(Routine.On(rs, Routine.Wake, wed) == "07:00" && rs.RoutineDays.Length == 1, "routine: back to the time of the weekday");
        var odd2 = new AppSettings { WakeTimes = new[] { "7:00x", "07:00" }, SleepTimes = new[] { "25:00", null, null, null, null, null, "23:00" }, RoutineDays = new[] { "bad", "2026-12-09|wake|06:00", "2026-12-09|nap|06:00" } };
        Routine.Clean(odd2);
        Check(odd2.WakeTimes == null && odd2.SleepTimes[0] == null && odd2.SleepTimes[6] == "23:00" && odd2.RoutineDays.Length == 1, "routine: odd settings put right");
        var copy2 = rs.Copy(); copy2.WakeTimes[1] = "04:00"; Check(rs.WakeTimes[1] == "07:00", "routine: a copy of the settings has its own times");
        // The guide asks for them, on a page of its own (a separate data folder).
        z.StartGuide(); var g = Get(z, "guide");
        g.GetType().GetField("Step").SetValue(g, 3); Call(z, "Draw"); var gt = WinTexts(z);
        Check(gt.Contains("起きる・寝る時刻") && gt.Contains("4 / 5") && gt.Contains("月曜日") && gt.Contains("日曜日") && gt.Contains("毎日"), "guide: wake and sleep page");
        var gw = (string[])g.GetType().GetField("Wake").GetValue(g); var gs = (string[])g.GetType().GetField("Sleep").GetValue(g);
        for (int i = 0; i < 7; i++) { gw[i] = times[i]; gs[i] = "23:30"; }
        Call(z, "Draw"); if (shots != null) GuideShot(z, shots + "\\guide-routine.png");
        Press(z, "毎日 寝る なし"); Check(gs.All(x => x == null), "guide: none for every day at once");
        for (int i = 0; i < 7; i++) gs[i] = i == 5 || i == 6 ? "01:00" : "23:30";
        Press(z, "次へ"); gt = WinTexts(z); Check(gt.Contains("5 / 5") && gt.Contains("平日（月〜金） 07:00、土日 09:00") && gt.Any(x => x.Contains("01:00")), "guide: summary has the times");
        if (shots != null) GuideShot(z, shots + "\\guide-5.png");
        Save(z, new List<Entry> { single }); Press(z, "始める");
        var zs = AppSettings.Load(dir);
        Check(Routine.Same(Routine.Week(zs, Routine.Wake), times) && Routine.Week(zs, Routine.Sleep)[5] == "01:00" && E(z).Count == 1 && E(z)[0].Id == single.Id, "guide: times saved in the settings, no events made");
        // Settings show the same times, and change them.
        Set(z, "page", 5); gt = Texts(z); Check(gt.Contains("起きる・寝る時刻") && gt.Contains("予定のアイコン"), "settings: wake and sleep group, strip icon row");
        Click(z, "毎日 起きる なし"); zs = AppSettings.Load(dir);
        Check(Routine.Week(zs, Routine.Wake).All(x => x == null) && Routine.Week(zs, Routine.Sleep)[5] == "01:00", "settings: wake times cleared");
        if (shots != null) Shot5(z, shots + "\\v240-settings-routine.png");
        Click(z, "予定のアイコン 表示する"); Check(AppSettings.Load(dir).StripIcon, "settings: strip icon on");
        Click(z, "予定のアイコン 表示しない"); Check(!AppSettings.Load(dir).StripIcon, "settings: strip icon off");
        z.Close();

        // Double click on a calendar day opens the schedule of that day.
        Set(d, "entries", new List<Entry> { lesson }); Set(d, "page", 2); Set(d, "selectedDay", today); Set(d, "month", new DateTime(today.Year, today.Month, 1)); Call(d, "Draw");
        var target = new DateTime(today.Year, today.Month, 20); string cellName = target.ToString("M月d日", ja);
        System.Windows.Controls.Button cellButton = null; Action<DependencyObject> walk = null;
        walk = x => { var b = x as System.Windows.Controls.Button; if (b != null && (System.Windows.Automation.AutomationProperties.GetName(b) ?? "").StartsWith(cellName)) cellButton = b; foreach (var y in LogicalTreeHelper.GetChildren(x).OfType<DependencyObject>()) walk(y); };
        walk(d);
        var press = new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent };
        typeof(System.Windows.Input.MouseButtonEventArgs).GetProperty("ClickCount").GetSetMethod(true).Invoke(press, new object[] { 2 });
        cellButton.RaiseEvent(press);
        Check(press.Handled && (int)Get(d, "page") == 4 && (DateTime)Get(d, "scheduleDay") == target, "calendar: double click opens the day's schedule");
        // The tour: pressing a colour uses it.
        var changes = ((Array)typeof(Dayledge).GetField("Changes", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null)).Cast<object>().ToList();
        var themePage = changes.First(c => (string)c.GetType().GetField("Title").GetValue(c) == "テーマカラーを選べます");
        var listType = typeof(List<>).MakeGenericType(changes[0].GetType()); var tourList = (System.Collections.IList)Activator.CreateInstance(listType); tourList.Add(themePage);
        Set(d, "settings", new AppSettings()); Set(d, "tour", tourList); Set(d, "tourStep", 0); Call(d, "Draw");
        Check(WinTexts(d).Any(x => x.Contains("いまの色：青")), "tour: theme page says the colour");
        Click(d, "テーマカラー 緑");
        Check(AppSettings.Load(folder).ThemeColor == "green" && ((Theme)Get(d, "theme")).Hue.Key == "green" && Get(d, "tour") != null && WinTexts(d).Any(x => x.Contains("いまの色：緑")), "tour: pressing a colour uses it, the tour stays");
        if (shots != null) HostShot(d, 1000, 820, shots + "\\v240-tour-theme-green.png");
        Click(d, "テーマカラー 青"); Check(AppSettings.Load(folder).ThemeColor == null && ((Theme)Get(d, "theme")).Hue.Key == "blue", "tour: back to blue");
        Set(d, "tour", null); File.Delete(AppSettings.PathIn(folder));
        Set(d, "settings", keepSettings); Set(d, "entries", keep); Set(d, "page", 0); Call(d, "Draw");
        var soon = (DispatcherTimer)Get(d, "syncSoon"); if (soon.IsEnabled) { soon.Stop(); Sync(d); }
    }
    /// <summary>2.4.1: more icons, wake and sleep marks, To Dos in an event.</summary>
    static void V241(Dayledge d, string shots)
    {
        var folder = Path.GetDirectoryName((string)typeof(EntryStore).GetField("path", Any).GetValue(Get(d, "store")));
        var keep = E(d); var keepSettings = Get(d, "settings");
        var today = DateTime.Today; var mon = new DateTime(2026, 12, 7);
        Func<Dayledge, DateTime, List<Entry>> eventsOn = (x, day) => ((IEnumerable<Entry>)typeof(Dayledge).GetMethod("EventsOn", Any).Invoke(x, new object[] { day })).ToList();
        // Icons.
        Func<string, string> auto = q => { var i = EntryIcons.Auto(q); return i == null ? null : i.Key; };
        Check(EntryIcons.All.Length >= 80 && EntryIcons.Find("code").Glyph == "\uE756" && auto("ホームページの更新") == "website" && auto("Dayledge の開発") == "code" && auto("銀行に行く") == "bank",
            "icons 2.4.1: " + EntryIcons.All.Length + " icons, a new one for programming " + auto("ホームページの更新") + auto("銀行に行く"));

        // Wake and sleep times are marks of their own in the schedule, not events.
        var rs = new AppSettings(); var wk = new string[7]; var sl = new string[7];
        for (int i = 0; i < 7; i++) { wk[i] = "07:00"; sl[i] = "23:30"; }
        Routine.SetWeek(rs, Routine.Wake, wk); Routine.SetWeek(rs, Routine.Sleep, sl);
        Routine.SetDay(rs, Routine.Sleep, today.AddDays(1), "01:00"); // Late that night: drawn early the day after.
        Set(d, "settings", rs); Set(d, "entries", new List<Entry>()); Set(d, "page", 4); Set(d, "scheduleOffset", 6 * 52.0); Set(d, "scheduleJump", false);
        Set(d, "scheduleDay", today); var tx = Texts(d);
        Check(tx.Contains("起きる  07:00") && tx.Contains("寝る  23:30") && tx.Any(x => x.Contains("起きる 07:00・寝る 23:30")) && eventsOn(d, today).Count == 0, "routine: marks and the day's words, no events");
        Set(d, "scheduleDay", today.AddDays(1)); tx = Texts(d);
        Check(tx.Contains("起きる  07:00") && !tx.Contains("寝る  23:30") && !tx.Contains("寝る  01:00"), "routine: going to bed after midnight is not drawn that evening");
        Set(d, "scheduleDay", today.AddDays(2)); tx = Texts(d);
        Check(tx.Contains("寝る  01:00") && tx.Contains("寝る  23:30"), "routine: but early the day after");
        // The dialog of a mark: this day only or every week, and back to the weekly time.
        var rw = new Window(); int scope = -1; string wd = RepeatKind.DayNames[(int)today.AddDays(1).DayOfWeek] + "曜日";
        rw.Content = d.RoutineDayContent(rw, today.AddDays(1), Routine.Sleep, "01:00", x => { }, x => scope = x, () => { }, () => { });
        rw.Width = 400; rw.SizeToContent = SizeToContent.Height; rw.ShowInTaskbar = false; rw.Left = -5000; rw.Show();
        var rt = WinTexts(rw);
        Check(rt.Contains("寝る時刻") && rt.Contains("変える範囲") && rt.Contains("毎週" + wd) && rt.Contains("毎週の時刻に戻す"), "routine: the day's dialog, with going back");
        Press(rw, "変える範囲 毎週" + wd); Check(scope == 1, "routine: every week chosen");
        if (shots != null) BoxShot(d, rw, 400, shots + "\\v241-routine-day.png");
        rw.Close();
        // 2.4.0 kept them as repeating events: they move into the settings once, and leave the data (a separate data folder).
        var mdir = Path.Combine(folder, "v241-move"); if (Directory.Exists(mdir)) Directory.Delete(mdir, true); Directory.CreateDirectory(mdir);
        var plain = new Entry { Id = Guid.NewGuid(), Title = "単発", IsEvent = true, Date = mon, Time = "10:00" };
        new EntryStore(Path.Combine(mdir, "entries.json")).Save(new List<Entry> {
            new Entry { Id = Guid.NewGuid(), Title = "起きる", IsEvent = true, Date = mon.AddDays(-14), Time = "06:30", Repeat = RepeatKind.Days, RepeatDays = RepeatKind.Weekdays, Routine = Routine.Wake },
            new Entry { Id = Guid.NewGuid(), Title = "起きる", IsEvent = true, Date = mon.AddDays(-14), Time = "08:00", Repeat = RepeatKind.Days, RepeatDays = 0x41, Routine = Routine.Wake },
            new Entry { Id = Guid.NewGuid(), Title = "寝る", IsEvent = true, Date = mon.AddDays(-14), Time = "23:00", Repeat = RepeatKind.Daily, Routine = Routine.Sleep },
            plain });
        var mz = Open(mdir); var ms = AppSettings.Load(mdir);
        Check(E(mz).Count == 1 && E(mz)[0].Id == plain.Id && new EntryStore(Path.Combine(mdir, "entries.json")).Load().Count == 1
            && Routine.On(ms, Routine.Wake, mon) == "06:30" && Routine.On(ms, Routine.Wake, mon.AddDays(-1)) == "08:00" && Routine.On(ms, Routine.Sleep, mon) == "23:00",
            "routine: 2.4.0 events move into the settings");
        mz.Close();

        // To Dos in an event (a separate data folder).
        var tdir = Path.Combine(folder, "v241-tasks"); if (Directory.Exists(tdir)) Directory.Delete(tdir, true);
        var y = Open(tdir); int? answer = 0; y.askRepeatScope = (ow, verb) => answer;
        Func<Entry, Entry, bool> commit = (o, e) => (bool)typeof(Dayledge).GetMethod("CommitEdit", Any).Invoke(y, new object[] { o, e, y });
        Func<Entry, bool> remove = o => (bool)typeof(Dayledge).GetMethod("CommitDelete", Any).Invoke(y, new object[] { o, y });
        Func<DateTime, Entry> dayOf = x => eventsOn(y, x).First();
        Func<string, Entry> named = n => E(y).First(x => x.Title == n);
        var series = new Entry { Id = Guid.NewGuid(), Title = "英会話", IsEvent = true, Date = mon, Time = "19:00", EndTime = "20:00", Repeat = RepeatKind.Weekly };
        Func<string, DateTime, Guid?, Entry> task = (n, dd, ev) => new Entry { Id = Guid.NewGuid(), Title = n, Notes = "", Time = "", Date = dd, EventId = ev };
        var words = task("単語を覚える", mon, series.Id); var homework = task("宿題", mon.AddDays(7), series.Id); var other = task("ほか", mon, null);
        Save(y, new List<Entry> { series.Copy(), words, homework, other });
        Check(y.TasksOf(dayOf(mon)).Select(x => x.Title).SequenceEqual(new[] { "単語を覚える" }) && y.TasksOf(dayOf(mon.AddDays(7))).Single().Title == "宿題"
            && y.EventOf(words).Title == "英会話" && y.EventOf(other) == null, "tasks: each day of a repeating event has its own");
        // The event editor: the day's To Dos, checked and added there, saved with the event.
        Func<Entry, bool, DateTime?, Window> editor = null; Entry got = null;
        editor = (entry, isEvent, date) =>
        {
            var ew = new Window(); got = null;
            ew.Content = typeof(Dayledge).GetMethod("EditorContent", Any).Invoke(y, new object[] { ew, entry, isEvent, date, (Action<Entry>)(x => got = x), null, null });
            ew.Width = 444; ew.SizeToContent = SizeToContent.Height; ew.ShowInTaskbar = false; ew.Left = -5000; ew.Show(); return ew;
        };
        var w = editor(dayOf(mon), true, mon);
        Check(WinTexts(w).Contains("やること（To Do）") && WinTexts(w).Contains("単語を覚える"), "tasks: in the event editor");
        var box = LogicalChildren(w).OfType<System.Windows.Controls.TextBox>().First(x => System.Windows.Automation.AutomationProperties.GetName(x) == "やることを入力");
        box.Text = "発音の練習"; Press(w, "やることを追加"); box.Text = "  "; Press(w, "やることを追加");
        Press(w, "完了にする 単語を覚える");
        Check(WinTexts(w).Contains("発音の練習") && y.editorTasks.Count == 2 && y.editorTasks.First(x => x.Title == "単語を覚える").Done && !named("単語を覚える").Done,
            "tasks: added and checked in the editor, not saved before the event");
        if (shots != null) BoxShot(y, w, 444, shots + "\\v241-editor-tasks.png");
        Press(w, "保存"); answer = 0; commit(dayOf(mon), got); w.Close();
        var one = E(y).Single(x => x.IsEvent && x.Repeat == RepeatKind.None); var onMon = y.TasksOf(dayOf(mon));
        Check(dayOf(mon).Id == one.Id && onMon.Count == 2 && onMon.All(x => x.Date == mon && x.EventId == one.Id) && named("単語を覚える").Done
            && y.TasksOf(dayOf(mon.AddDays(7))).Single().Title == "宿題" && E(y).Count == 6, "tasks: this day only, its To Dos go with it");
        y.editorTasks = null; w = editor(one, true, mon); Press(w, "削除 発音の練習"); Press(w, "保存"); commit(one, got); w.Close();
        Check(!E(y).Any(x => x.Title == "発音の練習") && E(y).Count == 5, "tasks: removed in the editor");
        // Moving an event takes its To Dos along; deleting it leaves them as they are.
        y.editorTasks = null; var moved = one.Copy(); moved.Date = mon.AddDays(1); commit(one, moved);
        Check(named("単語を覚える").Date == mon.AddDays(1) && y.EventOf(named("単語を覚える")).Id == one.Id, "tasks: they move with the event");
        answer = 2; var occ = dayOf(mon.AddDays(7)); var shifted = occ.Copy(); shifted.Date = mon.AddDays(8); commit(occ, shifted);
        Check(named("宿題").Date == mon.AddDays(8) && y.EventOf(named("宿題")).Id == series.Id, "tasks: and with a whole series");
        answer = 1; remove(eventsOn(y, mon.AddDays(8)).First(x => x.Id == series.Id));
        Check(named("宿題").EventId == null && named("宿題").Date == mon.AddDays(8), "tasks: a deleted event leaves its To Dos");
        // The To Do editor: the events of its day to give it to.
        w = editor(named("単語を覚える"), false, mon.AddDays(1));
        Check(WinTexts(w).Contains("予定（省略可）") && Buttons(w).Any(x => System.Windows.Automation.AutomationProperties.GetName(x) == "予定 19:00 英会話（選択中）"), "tasks: the To Do editor shows its event");
        if (shots != null) BoxShot(y, w, 444, shots + "\\v241-todo-event.png");
        Press(w, "予定 なし"); Press(w, "保存"); Check(got != null && got.EventId == null, "tasks: taken out of the event");
        Press(w, "予定 19:00 英会話"); got = null; Press(w, "保存"); Check(got != null && got.EventId.HasValue && eventsOn(d, mon.AddDays(1)).Count == 0 && new[] { one.Id, series.Id }.Contains(got.EventId.Value), "tasks: given to an event of its day (the series goes on that day too)");
        w.Close(); y.Close();

        // The tour of 2.4.1.
        var changes = ((Array)typeof(Dayledge).GetField("Changes", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null)).Cast<object>().ToList();
        var mine241 = changes.Where(c => (string)c.GetType().GetField("Version").GetValue(c) == "2.4.1").ToList();
        var tourList = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(changes[0].GetType()));
        foreach (var c in mine241) tourList.Add(c);
        Set(d, "tour", tourList);
        for (int i = 0; i < mine241.Count; i++)
        {
            Set(d, "tourStep", i); Call(d, "Draw"); var tt = WinTexts(d);
            Check(mine241.Count == 2 && tt.Contains((i + 1) + " / 2") && tt.Any(x => x.Contains("2.4.1 の新しいところ")), "tour: 2.4.1 page " + (i + 1));
            if (shots != null) HostShot(d, 1000, 820, shots + "\\v241-tour-" + (i + 1) + ".png");
        }
        Set(d, "tour", null);        // Shown in the views: under the event with a count, and the event by the To Do.
        var talk = new Entry { Id = Guid.NewGuid(), Title = "英会話", IsEvent = true, Date = today, Time = "19:00", EndTime = "20:00", Color = "pink" };
        var t1 = new Entry { Id = Guid.NewGuid(), Title = "単語テスト", Notes = "", Time = "", Date = today, EventId = talk.Id, Done = true };
        var t2 = new Entry { Id = Guid.NewGuid(), Title = "音読", Notes = "", Time = "", Date = today, EventId = talk.Id };
        var t3 = new Entry { Id = Guid.NewGuid(), Title = "買い物", Notes = "", Time = "", Date = today };
        Set(d, "entries", new List<Entry> { talk, t1, t2, t3 }); Set(d, "page", 0); tx = Texts(d);
        Check(tx.Any(x => x.Contains("To Do 1/2")) && tx.Count(x => x == "音読") >= 2 && tx.Any(x => x.Contains("予定：19:00 英会話")) && tx.Any(x => x.Contains("起きる 07:00")),
            "tasks: today shows the count, the To Dos under the event, the event of a To Do; the wake time");
        if (shots != null) HostShot(d, 1100, 1000, shots + "\\v241-today.png");
        Set(d, "page", 4); Set(d, "scheduleDay", today); Set(d, "scheduleOffset", 6 * 52.0); tx = Texts(d);
        Check(tx.Any(x => x.Contains("・To Do 1/2")), "tasks: the count in the schedule");
        if (shots != null) HostShot(d, 1300, 1900, shots + "\\v241-schedule.png");
        // Saved only when set; sync sees it.
        var jpath = Path.Combine(folder, "v241-test.json"); var js = new EntryStore(jpath); js.Save(new List<Entry> { t1, t3 }); var jj = File.ReadAllText(jpath); var jb = js.Load();
        Check(jb[0].EventId == talk.Id && jb[1].EventId == null && jj.Split(new[] { "\"EventId\"" }, StringSplitOptions.None).Length == 2, "data: the event of a To Do saved, nothing when none");
        File.Delete(jpath);
        var t1old = t1.Copy(); t1old.EventId = null;
        Check(SyncMerge.Detect(new[] { new SyncRecord { Id = t1.Id, Stamp = 5, Entry = t1old } }, new List<Entry> { t1 })[t1.Id].Stamp > 5, "sync: giving a To Do to an event is a change");
        var mine = new Dictionary<Guid, SyncRecord> { { t1.Id, new SyncRecord { Id = t1.Id, Stamp = 9, Entry = t1 } } };
        SyncMerge.Merge(mine, new[] { new SyncRecord { Id = t1.Id, Stamp = 9, Entry = t1old } });
        Check(mine[t1.Id].Entry.EventId == talk.Id, "sync: an older version does not erase the event of a To Do");
        Set(d, "settings", keepSettings); Set(d, "entries", keep); Set(d, "page", 0); Call(d, "Draw");
        var soon = (DispatcherTimer)Get(d, "syncSoon"); if (soon.IsEnabled) { soon.Stop(); Sync(d); }
    }    static void BoxShot(Dayledge d, Window w, int width, string file)
    {
        w.UpdateLayout(); var v = (FrameworkElement)w.Content; int height = (int)v.ActualHeight + 46; w.Content = null;
        var holder = new System.Windows.Controls.Border { Background = ((Theme)Get(d, "theme")).Canvas, Child = v, Width = width };
        PageShot(holder, width, height, file); holder.Child = null; w.Content = v;
    }    static void HostShot(Dayledge d, int w, int h, string file)
    {
        var v = (FrameworkElement)d.Content; d.Content = null;
        var host = new System.Windows.Controls.Border { Width = w, Height = h, Child = v, Background = ((Theme)Get(d, "theme")).Canvas };
        PageShot(host, w, h, file); host.Child = null; d.Content = v;
    }
    static List<object> LogicalChildren(Window w)
    {
        var list = new List<object>(); Action<DependencyObject> walk = null;
        walk = x => { list.Add(x); foreach (var y in LogicalTreeHelper.GetChildren(x).OfType<DependencyObject>()) walk(y); };
        walk((DependencyObject)w.Content); return list;
    }
    static string shotDir;
    static void EditorShot(Window w) { var v = (FrameworkElement)w.Content; var r = new RenderTargetBitmap((int)v.ActualWidth + 46, (int)v.ActualHeight + 46, 96, 96, PixelFormats.Pbgra32); r.Render(v); var p = new PngBitmapEncoder(); p.Frames.Add(BitmapFrame.Create(r)); using (var s = File.Create(shotDir + "\\editor.png")) p.Save(s); }
    static void Durations(Dayledge d)
    {
        Check(Dayledge.DurationOf("10:00", "11:30") == 90 && Dayledge.DurationOf("10:00", "") == null && Dayledge.DurationOf("10:00", "09:00") == null, "duration from times");
        Check(Dayledge.EndAfter("10:00", 45) == "10:45" && Dayledge.EndAfter("23:30", 60) == "23:59" && Dayledge.EndAfter("", 30) == "", "end from duration");
        Check(Dayledge.DurationText(45) == "45分" && Dayledge.DurationText(90) == "1時間30分" && Dayledge.DurationText(120) == "2時間", "duration text");
        // The editor: end and length follow each other.
        var ev = new Entry { Id = Guid.NewGuid(), Title = "dur", Date = DateTime.Today, IsEvent = true, Time = "10:00", EndTime = "11:00" };
        var w = new Window(); Entry got = null;
        w.Content = typeof(Dayledge).GetMethod("EditorContent", Any).Invoke(d, new object[] { w, ev, true, DateTime.Today, (Action<Entry>)(x => got = x), null, null });
        w.Background = Brushes.Black; w.Width = 444; w.SizeToContent = SizeToContent.Height; w.Show(); EditorShot(w); var t = WinTexts(w); Check(t.Contains("所要時間") && t.Contains("1時間") && t.Contains("11:00"), "editor shows end and duration");
        Press(w, "所要時間 30分"); t = WinTexts(w); Check(t.Contains("10:30") && t.Contains("30分"), "duration sets the end");
        Press(w, "保存"); Check(got != null && got.EndTime == "10:30", "saved end from duration");
        Press(w, "所要時間 なし"); got = null; Press(w, "保存"); Check(got != null && got.EndTime == null, "no duration: no end");
        // Drag: top, bottom, move; rounded to 5 minutes, kept within the day.
        Func<Tuple<int, int>, string> s = x => x.Item1 + "-" + x.Item2;
        Check(s(Dayledge.DragTimes(2, 600, 660, 31)) == "630-660" && s(Dayledge.DragTimes(2, 600, 660, 200)) == "655-660" && s(Dayledge.DragTimes(2, 30, 60, -100)) == "0-60", "drag top edge");
        Check(s(Dayledge.DragTimes(3, 600, 660, 14)) == "600-675" && s(Dayledge.DragTimes(3, 600, 660, -200)) == "600-605" && s(Dayledge.DragTimes(3, 1400, 1430, 100)) == "1400-1439", "drag bottom edge");
        Check(s(Dayledge.DragTimes(4, 600, 660, 62)) == "660-720" && s(Dayledge.DragTimes(4, 600, 660, -1000)) == "0-60" && s(Dayledge.DragTimes(4, 600, 660, 2000)) == "1379-1439", "move keeps the length");
        w.Close();
        // Each event in the schedule shows its length (2.2.3).
        var keep = E(d);
        var shortEv = new Entry { Id = Guid.NewGuid(), Title = "short", Date = DateTime.Today, IsEvent = true, Time = "13:00", EndTime = "13:30" };
        var openEv = new Entry { Id = Guid.NewGuid(), Title = "open", Date = DateTime.Today, IsEvent = true, Time = "15:00" };
        Set(d, "entries", new List<Entry> { ev, shortEv, openEv }); Set(d, "scheduleDay", DateTime.Today); Set(d, "page", 4);
        var st = Texts(d);
        Check(st.Contains("10:00–11:00（1時間）") && st.Any(x => x.StartsWith("13:00–13:30（30分）")) && st.Any(x => x.StartsWith("15:00  open")), "schedule shows each length: " + string.Join("|", st.Where(x => x.Contains(":"))));
        Set(d, "entries", keep); Set(d, "page", 0); typeof(Dayledge).GetMethod("Draw", Any).Invoke(d, null);
    }    static void Links(Dayledge d, string state)
    {
        var opened = new List<string>(); var keep = GoogleDrive.OpenBrowser;
        Set(d, "page", 3); typeof(Dayledge).GetMethod("Draw", Any).Invoke(d, null);
        var found = new Dictionary<string, System.Windows.Controls.Button>();
        Action<DependencyObject> walk = null;
        walk = x => { var b = x as System.Windows.Controls.Button; if (b != null) found[System.Windows.Automation.AutomationProperties.GetName(b)] = b; foreach (var c in LogicalTreeHelper.GetChildren(x).OfType<DependencyObject>()) walk(c); };
        walk((DependencyObject)d.Content);
        Action<string> click = n => found[n].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        GoogleDrive.OpenBrowser = opened.Add;
        click("プライバシーポリシーをブラウザーで開く"); click("利用規約をブラウザーで開く");
        Check(opened.SequenceEqual(new[] { "https://sodane001.pages.dev/daybook-privacy", "https://sodane001.pages.dev/daybook-terms" }), "links open the right pages: " + state);
        GoogleDrive.OpenBrowser = u => { throw new InvalidOperationException("x"); };
        click("利用規約をブラウザーで開く"); Check(Err(d).Contains("daybook-terms"), "browser failure is shown: " + state);
        GoogleDrive.OpenBrowser = keep; Set(d, "syncError", null); Set(d, "page", 0);
    }
    static object Get(Dayledge d, string n) { return typeof(Dayledge).GetField(n, Any).GetValue(d); }
    static void Set(Dayledge d, string n, object v) { typeof(Dayledge).GetField(n, Any).SetValue(d, v); }
    static List<Entry> E(Dayledge d) { return (List<Entry>)Get(d, "entries"); }
    static bool Save(Dayledge d, List<Entry> e) { return (bool)typeof(Dayledge).GetMethod("Save", Any).Invoke(d, new object[] { e, d }); }
    static void Add(Dayledge d, string t) { Save(d, E(d).Concat(new[] { new Entry { Id = Guid.NewGuid(), Title = t, Date = DateTime.Today, IsEvent = true, Time = "10:30", Notes = "メモ" } }).ToList()); }
    static void Put(Dayledge d, string from, string to) { Save(d, E(d).Select(x => x.Title == from ? new Entry { Id = x.Id, Title = to, Date = x.Date, IsEvent = x.IsEvent, Time = x.Time, Notes = x.Notes } : x).ToList()); }
    static void Del(Dayledge d, string t) { Save(d, E(d).Where(x => x.Title != t).ToList()); }
    static string T(Dayledge d) { return string.Join(",", E(d).Select(x => x.Title).OrderBy(x => x, StringComparer.Ordinal)); }
    static bool Sync(Dayledge d) { return Wait(d.SyncAsync()); }
    static void Both(Dayledge a, Dayledge b) { Sync(a); Sync(b); Sync(a); }
    static string Err(Dayledge d) { return (string)Get(d, "syncError"); }
    static Dayledge Open(string dir)
    {
        var d = new Dayledge(new EntryStore(Path.Combine(dir, "entries.json")));
        d.googleClient = new GoogleClient { Id = "test-id", Secret = "test" };
        d.confirmGoogle = s => true;
        return d;
    }
    static void Shot(Dayledge d, string file)
    {
        Set(d, "page", 3); typeof(Dayledge).GetMethod("Draw", Any).Invoke(d, null);
        var v = (FrameworkElement)d.Content; v.Measure(new Size(1000, 620)); v.Arrange(new Rect(0, 0, 1000, 620)); v.UpdateLayout();
        var r = new RenderTargetBitmap(1000, 620, 96, 96, PixelFormats.Pbgra32); r.Render(v);
        var p = new PngBitmapEncoder(); p.Frames.Add(BitmapFrame.Create(r)); using (var s = File.Create(file)) p.Save(s);
        Set(d, "page", 0);
    }

    [STAThread]
    static int Main(string[] args)
    {
        string root = Path.Combine(args[0], "data" + Guid.NewGuid().ToString("N"));
        new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var probe = new TcpListener(IPAddress.Loopback, 0); probe.Start(); int port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
        var http = new HttpListener(); http.Prefixes.Add("http://localhost:" + port + "/"); http.Start();
        Task.Run(() => { while (true) { var c = http.GetContext(); Task.Run(() => { try { Serve(c); } catch (Exception x) { Console.WriteLine("server " + x.Message); c.Response.Abort(); } }); } });
        GoogleDrive.TokenUrl = "http://localhost:" + port + "/token"; GoogleDrive.ApiUrl = "http://localhost:" + port;
        bool deny = false, mute = false;
        GoogleDrive.OpenBrowser = url => Task.Run(() =>
        {
            if (mute) return;
            Func<string, string> g = n => Uri.UnescapeDataString(Regex.Match(url, "[?&]" + n + "=([^&]+)").Groups[1].Value);
            challenge = g("code_challenge"); lastScope = g("scope"); string back = g("redirect_uri");
            using (var w = new WebClient()) { try { w.DownloadString(back + "?state=wrong&code=evil"); } catch (WebException) { } }
            using (var w = new WebClient { Encoding = Encoding.UTF8 }) { lastPage = w.DownloadString(back + "?state=" + g("state") + (deny ? "&error=access_denied" : "&code=C%2F1")); lastPolicy = w.ResponseHeaders["Content-Security-Policy"] + w.ResponseHeaders["Cache-Control"]; }
        });

        Dayledge a = Open(root + "\\a"), b = Open(root + "\\b");
        Shot(a, args[0] + "\\page-off.png"); Links(a, "not connected");
        var clientless = a.googleClient; a.googleClient = null; Links(a, "no client"); a.googleClient = clientless;
        Add(a, "A1"); Add(b, "B1");
        Check(!Sync(a) && files.Count == 0, "not connected: nothing sent");
        deny = true; WaitAny(a.ConnectAsync()); Check(Get(a, "login") == null && Err(a) != null, "denied sign-in"); deny = false;
        for (int i = 0; i < 50 && lastPage == null; i++) Thread.Sleep(50);
        Check(lastPage != null && lastPage.Contains("連携をキャンセルしました") && lastPage.TrimEnd().EndsWith("</html>"), "cancel page arrives whole");
        lastPage = null;
        mode = "noscope"; WaitAny(a.ConnectAsync()); Check(Get(a, "login") == null, "scope not granted"); mode = "";
        mute = true; var pending = a.ConnectAsync(); ((CancellationTokenSource)Get(a, "signingIn")).Cancel(); WaitAny(pending); mute = false;
        Check(Get(a, "login") == null && Get(a, "signingIn") == null, "sign-in cancelled");
        a.confirmGoogle = s => false; WaitAny(a.ConnectAsync()); Check(Get(a, "login") == null && files.Count == 0, "confirm No sends nothing"); a.confirmGoogle = s => true;
        WaitAny(a.ConnectAsync()); Check(Get(a, "login") != null && files.Count == 1, "sign-in with PKCE, wrong state ignored");
        Check(lastPage.Contains("ログインを確認しました") && lastPage.TrimEnd().EndsWith("</html>") && !lastPage.Contains("C/1"), "login page arrives whole");
        Check(!Regex.IsMatch(lastPage, "https?://") && lastPolicy.Contains("default-src 'none'") && lastPolicy.Contains("no-store"), "login page loads nothing and is not cached");
        File.WriteAllText(args[0] + "\\login-done.html", GoogleDrive.LoginPage(true)); File.WriteAllText(args[0] + "\\login-stop.html", GoogleDrive.LoginPage(false));
        Today(a);
        Schedule(a);
        Settings(a);
        Guide(a, args[0]);
        Strip(a, args[0]);
        shotDir = args[0]; Durations(a);
        V240(a, args[0]);
        V240b(a, args[0]);
        V241(a, args[0]);
        Check(lastScope == GoogleDrive.Scope, "only drive.appdata requested");
        WaitAny(b.ConnectAsync()); Sync(a);
        Check(T(a) == "A1,B1" && T(b) == "A1,B1" && files.Count == 2, "first connect merges both (paging)");
        Check(!Encoding.UTF8.GetString(File.ReadAllBytes(root + "\\a\\google-login.dat")).Contains("RefreshToken"), "login encrypted");
        Shot(a, args[0] + "\\page-on.png"); Links(a, "connected");
        int u = uploads; Sync(a); Sync(b); Check(uploads == u, "no change: no upload");
        Put(a, "A1", "A1x"); Both(a, b); Check(T(b) == "A1x,B1", "edit travels: a=" + T(a) + " b=" + T(b) + " ea=" + Err(a) + " eb=" + Err(b));
        var x1 = E(b).First(e => e.Title == "A1x"); Check(x1.IsEvent && x1.Time == "10:30" && x1.Notes == "メモ" && x1.Date == DateTime.Today, "all fields travel");
        Save(a, E(a).Select(x => x.Title == "A1x" ? new Entry { Id = x.Id, Title = x.Title, Date = x.Date, IsEvent = true, Time = x.Time, EndTime = "11:45", Notes = x.Notes } : x).ToList()); Both(a, b);
        Check(E(b).First(e => e.Title == "A1x").EndTime == "11:45", "end time travels");
        Save(b, E(b).Concat(new[] { new Entry { Id = Guid.NewGuid(), Title = "T", Priority = Priority.High, Done = true } }).ToList()); Both(b, a);
        var t1 = E(a).First(e => e.Title == "T"); Check(t1.Done && !t1.IsEvent && t1.Date == null && t1.Priority == Priority.High, "to-do fields travel"); Del(a, "T"); Both(a, b);
        Del(b, "B1"); Both(b, a); Check(T(a) == "A1x", "delete travels"); Both(a, b); Check(T(a) == "A1x" && T(b) == "A1x", "deleted stays deleted");
        Put(a, "A1x", "fromA"); Sync(a); Put(b, "A1x", "fromB"); Both(b, a); Check(T(a) == T(b), "conflict converges: " + T(a));
        Check(T(a) == "fromB" , "newer detected edit wins");
        Put(a, "fromB", "older"); Thread.Sleep(50); Put(b, "fromB", "fromC"); Sync(b); Both(a, b); Check(T(a) == "fromC" && T(b) == "fromC", "older offline edit loses: " + T(a)); Put(a, "fromC", "fromB"); Both(a, b);
        Add(a, "oA"); Add(b, "oB"); var ta = a.SyncAsync(); var tb = b.SyncAsync(); WaitAny(Task.WhenAll(ta, tb)); Both(a, b); Check(T(a) == "fromB,oA,oB" && T(a) == T(b), "simultaneous sync loses nothing");
        mode = "down"; Add(a, "offline"); Check(!Sync(a) && T(a).Contains("offline") && (bool)Get(a, "syncDirty"), "offline keeps local change"); mode = ""; Both(a, b); Check(T(b).Contains("offline"), "sent after recovery");
        mode = "noupload"; Add(a, "up"); Check(!Sync(a) && (bool)Get(a, "syncDirty"), "upload refused stays pending"); mode = ""; Both(a, b); Check(T(b).Contains("up"), "sent after refusal");
        mode = "401once"; Check(Sync(a) && refreshes > 0, "access token renewed after 401");
        a.Close(); a = Open(root + "\\a"); Check(Get(a, "login") != null, "login kept after restart"); u = uploads; Sync(a); Check(T(a) == T(b) && uploads == u, "restart syncs cleanly");
        string full = T(a);
        // Version 1.0 edits the same data file while this version is not running.
        a.Close(); var store = new EntryStore(root + "\\a\\entries.json"); var l = store.Load(); l.RemoveAll(e => e.Title == "up"); l[0].Title = "by10"; store.Save(l);
        a = Open(root + "\\a"); Both(a, b); Check(T(b) == T(a) && T(b).Contains("by10") && !T(b).Split(',').Contains("up"), "1.0 edits are picked up");
        full = T(b);
        a.Close(); File.Delete(root + "\\a\\entries.json"); a = Open(root + "\\a"); Add(a, "afterloss"); Set(a, "closeAllowed", true); a.Close(); a = Open(root + "\\a"); Both(a, b);
        Check(T(b) == string.Join(",", (full + ",afterloss").Split(',').OrderBy(s => s, StringComparer.Ordinal)) && T(a) == T(b), "lost data file never deletes remote");
        full = T(a); a.Close(); File.WriteAllText(root + "\\a\\google-sync.json", "{broken"); a = Open(root + "\\a"); Both(a, b); Check(T(a) == full && T(b) == full, "broken state file is safe");
        a.Close(); File.WriteAllText(root + "\\a\\entries.json", "{broken"); a = Open(root + "\\a"); Check(!Sync(a) && File.ReadAllText(root + "\\a\\entries.json") == "{broken", "broken data file is not synced"); a.Close();
        File.Delete(root + "\\a\\entries.json"); a = Open(root + "\\a"); Both(a, b); Check(T(a) == full && T(b) == full, "recovers from Google");
        string key = "acct1/f99"; files[key] = new KeyValuePair<string, byte[]>("daybook-sync-z.json", Encoding.UTF8.GetBytes("{bad")); Check(!Sync(a) && T(a) == full, "damaged remote stops sync");
        files[key] = new KeyValuePair<string, byte[]>("daybook-sync-z.json", Encoding.UTF8.GetBytes("{\"Version\":2,\"Records\":[]}")); Check(!Sync(a) && Err(a).Contains("新しいバージョン"), "newer format stops sync"); files.Remove(key);
        mode = "expired"; Check(!Sync(a) && Get(a, "login") == null && T(a) == full, "expired login disconnects, data stays"); mode = "";
        Del(a, "afterloss"); WaitAny(a.ConnectAsync()); Sync(b); Check(!T(b).Contains("afterloss") && T(a) == T(b), "delete while disconnected travels after reconnect");
        full = T(a); a.Disconnect(null); Check(T(a) == full && !File.Exists(root + "\\a\\google-login.dat") && Sync(b), "disconnect keeps data and the other PC");
        account = "acct2"; string seen = ""; a.confirmGoogle = s => { seen = s; return true; }; WaitAny(a.ConnectAsync()); Check(seen.Contains("別のアカウント") && T(a) == full, "other account: warned, nothing deleted");
        // Edits made while a sync is in flight are kept and sent.
        var run = a.SyncAsync(); Add(a, "inflight"); WaitAny(run); Sync(a); Check(files.Where(f => f.Key.StartsWith("acct2")).Any(f => Encoding.UTF8.GetString(f.Value.Value).Contains("inflight")), "edit during sync is sent");
        // Closing with unsent changes sends them first.
        a.ShowInTaskbar = false; a.WindowStartupLocation = WindowStartupLocation.Manual; a.Left = -5000; a.Show(); Sync(a);
        Add(a, "onclose"); var closed = new TaskCompletionSource<bool>(); a.Closed += (s, e) => closed.SetResult(true); a.Close(); WaitAny(closed.Task);
        Check(files.Where(f => f.Key.StartsWith("acct2")).Any(f => Encoding.UTF8.GetString(f.Value.Value).Contains("onclose")), "closing sends pending changes");
        Console.WriteLine(passed + " passed, " + failed + " failed");
        return failed;
    }
}
