using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

internal enum Priority { Low = -1, Normal, High }

[DataContract]
internal sealed class Entry
{
    [DataMember] public Guid Id;
    [DataMember] public string Title;
    [DataMember] public string Notes;
    public DateTime? Date;
    [DataMember(Name = "Date")]
    private string DateText
    {
        get { return Date.HasValue ? Date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null; }
        set { Date = value == null ? (DateTime?)null : DateTime.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture); }
    }
    [DataMember] public string Time;
    [DataMember(EmitDefaultValue = false)] public string EndTime; // Added in 2.1.0; older versions ignore it.
    [DataMember(EmitDefaultValue = false)] public bool NotInSchedule; // Added in 2.2.0: shown in the calendar only.
    [DataMember] public bool IsEvent;
    [DataMember] public bool Done;
    [DataMember(EmitDefaultValue = false)] public Priority Priority;
    // Added in 2.4.0; older versions read the file without them. Null colour is the theme colour;
    // null icon follows the title, "none" is no icon (see Appearance.cs).
    [DataMember(EmitDefaultValue = false)] public string Color;
    [DataMember(EmitDefaultValue = false)] public string Icon;
    // Also 2.4.0: an event that repeats (see Repeat.cs). Older versions show it on its first day only.
    [DataMember(EmitDefaultValue = false)] public int Repeat;
    [DataMember(EmitDefaultValue = false)] public int RepeatDays; // Days of the week, bit 0 Sunday, for RepeatKind.Days.
    [DataMember(EmitDefaultValue = false)] public string RepeatEnd; // The last day, yyyy-MM-dd, or null for no end.
    [DataMember(EmitDefaultValue = false)] public List<string> Skip; // Days left out, yyyy-MM-dd.
    [DataMember(EmitDefaultValue = false)] public string Routine; // "wake" or "sleep": set from the times to get up and go to bed.
    // Added in 2.4.1: on a To Do, the event it is part of (see Tasks.cs). Older versions keep it as a plain To Do.
    [DataMember(EmitDefaultValue = false)] public Guid? EventId;
    /// <summary>Not saved: on the copy of a repeating event shown for one day, that day.</summary>
    public DateTime? Occurrence;

    /// <summary>A copy with every field, so a change made here never drops a field added later.</summary>
    public Entry Copy()
    {
        var copy = (Entry)MemberwiseClone();
        if (Skip != null) copy.Skip = new List<string>(Skip);
        return copy;
    }
}

internal sealed class EntryStore
{
    private readonly string path;
    private readonly DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(List<Entry>));

    public EntryStore(string path) { this.path = Path.GetFullPath(path); }
    public string FolderPath { get { return Path.GetDirectoryName(path); } }
    public bool Exists { get { return File.Exists(path); } }
    public string MiniSidePath { get { return Path.Combine(Path.GetDirectoryName(path), "mini-side.txt"); } }

    public List<Entry> Load()
    {
        if (!File.Exists(path)) return new List<Entry>();
        using (var stream = File.OpenRead(path))
        {
            var entries = (List<Entry>)serializer.ReadObject(stream);
            if (entries == null || entries.Any(entry => entry == null || string.IsNullOrWhiteSpace(entry.Title)
                || (entry.IsEvent && !entry.Date.HasValue)))
                throw new SerializationException("保存データに無効な項目があります。");
            return entries;
        }
    }

    public void Save(List<Entry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                serializer.WriteObject(stream, entries);
                stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}

internal sealed class Theme
{
    public Brush Canvas, Sidebar, Card, Hover, Line, Ink, Muted, Accent, AccentInk, Tint, Warning;
    public Brush Saturday, Sunday, SaturdayTint, SundayTint, HighPriority;
    public bool Dark, HighContrast;

    // The accent of the whole app is the blue of the logo (2.3.2), no longer the Windows accent colour.
    // Measured in Dayledge.ico: its darkest blue for light mode; for dark mode the light blue of the sign-in pages
    // (GoogleSync.cs), so text and buttons in the accent stay readable on each background.
    public static readonly Color LogoLight = Color.FromRgb(0x1C, 0x53, 0xB9), LogoDark = Color.FromRgb(0x9D, 0xC1, 0xFB);
    /// <summary>The theme colour (2.4.0): one of the ten of <see cref="Palette"/>, the logo blue unless another is chosen.</summary>
    public Hue Hue;

    public Theme() : this((string)null) { }

    public Theme(string accent) : this(WindowsIsDark(), accent) { }

    /// <summary>The theme of the settings (2.4.2): the mode chosen there, or the Windows app mode.</summary>
    public Theme(AppSettings looks) : this(looks.AppMode == AppSettings.ModeDark
        || looks.AppMode != AppSettings.ModeLight && WindowsIsDark(), looks.ThemeColor, looks) { }

    private static bool WindowsIsDark()
    {
        return Equals(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme", 1), 0);
    }

    /// <summary>How round cards and buttons are (2.4.2).</summary>
    public double CardCorner = 9, ButtonCorner = 6;

    /// <summary>With the app mode given, so the tests can draw both modes on any PC.</summary>
    internal Theme(bool dark, string accent = null, AppSettings looks = null)
    {
        Dark = dark;
        Hue = Palette.Theme(accent);
        if (looks != null)
        {
            CardCorner = AppSettings.CardCorners[looks.Corners];
            ButtonCorner = AppSettings.ButtonCorners[looks.Corners];
        }
        HighContrast = SystemParameters.HighContrast;
        if (HighContrast)
        {
            Canvas = Sidebar = Card = SystemColors.WindowBrush;
            Ink = Muted = Line = Warning = SystemColors.WindowTextBrush;
            Accent = SystemColors.HighlightBrush;
            AccentInk = SystemColors.HighlightTextBrush;
            Tint = Hover = SystemColors.WindowBrush;
            Saturday = Sunday = HighPriority = Ink;
            SaturdayTint = SundayTint = Brushes.Transparent;
            return;
        }
        Canvas = Paint(Dark ? "#202020" : "#F7F7FA");
        Sidebar = Paint(Dark ? "#252526" : "#EFF1F6");
        Card = Paint(Dark ? "#2B2B2D" : "#FFFFFF");
        Hover = Paint(Dark ? "#38383A" : "#EBEEF5");
        Line = Paint(Dark ? "#424247" : "#E1E4EC");
        Ink = Paint(Dark ? "#F4F4F5" : "#20242F");
        Muted = Paint(Dark ? "#BBBCC5" : "#565C6D");
        Warning = Paint(Dark ? "#FFB4AA" : "#A4262C");
        Saturday = Paint(Dark ? "#9DC5FF" : "#2059A8");
        Sunday = Paint(Dark ? "#FFACA8" : "#A72D39");
        SaturdayTint = Paint(Dark ? "#263446" : "#F0F6FF");
        SundayTint = Paint(Dark ? "#3A2C32" : "#FFF2F3");
        HighPriority = Paint(Dark ? "#FFBD78" : "#8C430D");
        var color = Dark ? Hue.Dark : Hue.Light;
        Accent = new SolidColorBrush(color);
        AccentInk = Paint(Dark ? "#17171A" : "#FFFFFF");
        Tint = new SolidColorBrush(Blend(((SolidColorBrush)Card).Color, color, Dark ? 0.20 : 0.09));
        if (looks == null) return;
        if (looks.TintedBackground)
        {
            Canvas = new SolidColorBrush(Blend(((SolidColorBrush)Canvas).Color, color, Dark ? 0.07 : 0.06));
            Sidebar = new SolidColorBrush(Blend(((SolidColorBrush)Sidebar).Color, color, Dark ? 0.12 : 0.11));
            Line = new SolidColorBrush(Blend(((SolidColorBrush)Line).Color, color, Dark ? 0.10 : 0.12));
        }
        if (looks.PlainWeekends)
        {
            Saturday = Sunday = Ink;
            SaturdayTint = SundayTint = Card;
        }
    }

    /// <summary>The strong colour of an event or To Do (2.4.0): its own colour, or the theme colour.</summary>
    public Brush EntryInk(string key)
    {
        var hue = Palette.Find(key);
        if (hue == null || HighContrast) return Accent;
        return new SolidColorBrush(Dark ? hue.Dark : hue.Light);
    }

    /// <summary>The pale colour behind an event or To Do, a little stronger than the theme's tint so colours tell apart.</summary>
    public Brush EntryTint(string key)
    {
        var hue = Palette.Find(key);
        if (hue == null || HighContrast) return Tint;
        return new SolidColorBrush(Blend(((SolidColorBrush)Card).Color, Dark ? hue.Dark : hue.Light, Dark ? 0.24 : 0.13));
    }

    public static Brush Paint(string hex)
    {
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    }

    private static Color Blend(Color start, Color end, double amount)
    {
        return Color.FromRgb((byte)(start.R + (end.R - start.R) * amount),
            (byte)(start.G + (end.G - start.G) * amount), (byte)(start.B + (end.B - start.B) * amount));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    public void ApplyCaption(Window window)
    {
        int dark = Dark && !HighContrast ? 1 : 0;
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        if (DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int)) != 0)
            DwmSetWindowAttribute(handle, 19, ref dark, sizeof(int));
    }
}

/// <summary>
/// Colours for the strip on the taskbar. The taskbar follows the Windows mode (SystemUsesLightTheme),
/// which can differ from the app mode the windows follow.
/// </summary>
internal sealed class TaskbarColors
{
    public Brush Ink, Muted, Accent, Hover, Pressed, Frame, Rest;
    public bool Dark;

    public static TaskbarColors Current(Theme theme)
    {
        var colors = new TaskbarColors();
        colors.Dark = Equals(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "SystemUsesLightTheme", 0), 0);
        if (theme.HighContrast)
        {
            colors.Ink = colors.Muted = colors.Frame = SystemColors.WindowTextBrush;
            colors.Accent = SystemColors.HighlightBrush;
            colors.Rest = SystemColors.WindowBrush;
            colors.Hover = colors.Pressed = SystemColors.HighlightBrush;
            return colors;
        }
        bool dark = colors.Dark;
        colors.Ink = Theme.Paint(dark ? "#FFFFFF" : "#1B1B1B");
        colors.Muted = Theme.Paint(dark ? "#C8C8C8" : "#5D5D5D");
        colors.Accent = new SolidColorBrush(dark ? theme.Hue.Dark : theme.Hue.Light);
        colors.Hover = new SolidColorBrush(dark ? Color.FromArgb(0x1F, 255, 255, 255) : Color.FromArgb(0x12, 0, 0, 0));
        colors.Pressed = new SolidColorBrush(dark ? Color.FromArgb(0x14, 255, 255, 255) : Color.FromArgb(0x0B, 0, 0, 0));
        colors.Frame = colors.Rest = Brushes.Transparent;
        return colors;
    }
}

internal sealed partial class Dayledge : Window
{
    private static readonly CultureInfo Ja = CultureInfo.GetCultureInfo("ja-JP");
    private static readonly Priority[] Priorities = { Priority.High, Priority.Normal, Priority.Low };
    private readonly EntryStore store;
    private List<Entry> entries;
    private Theme theme;
    private Style scrollbarStyle;
    private int page, filter;
    private Priority? priorityFilter;
    private DateTime selectedDay = DateTime.Today;
    private DateTime month = FirstOfMonth(DateTime.Today);
    private Grid shell;
    private StackPanel sidebar, content;
    private ScrollViewer scroll;
    private string loadError;

    [STAThread]
    private static void Main(string[] args)
    {
        bool atStartup = args.Contains("--startup");
        // The Daybook names of the mutex, the signals and the data folder stay as they were before 2.2.3,
        // so a running older version, the installer's closer and the saved To Do and schedule still match.
        using (var instance = new System.Threading.Mutex(false, @"Local\Daybook.ScheduleAndTodo"))
        {
            bool acquired;
            try { acquired = instance.WaitOne(0); }
            catch (System.Threading.AbandonedMutexException) { acquired = true; }
            if (!acquired)
            {
                if (atStartup) return;
                try
                {
                    AllowSetForegroundWindow(-1); // Let the running Dayledge come to the front.
                    using (var show = System.Threading.EventWaitHandle.OpenExisting(ShowSignal)) show.Set();
                }
                catch (System.Threading.WaitHandleCannotBeOpenedException)
                {
                    MessageBox.Show("Dayledge はすでに起動しています。", "Dayledge");
                }
                return;
            }
            try
            {
                var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Daybook", "entries.json");
                var window = new Dayledge(new EntryStore(path));
                window.RunWithTray(atStartup);
            }
            finally { instance.ReleaseMutex(); }
        }
    }

    internal Dayledge(EntryStore store)
    {
        this.store = store;
        miniOnLeft = MiniStartsOnLeft(store.MiniSidePath);
        settings = AppSettings.Load(store.FolderPath);
        try { entries = store.Load(); }
        catch (Exception error)
        {
            entries = new List<Entry>();
            loadError = error.Message;
        }
        MoveRoutineEvents(); // 2.4.1: wake and sleep events of 2.4.0 become marks of their own.
        Title = "Dayledge";
        using (var icon = typeof(Dayledge).Assembly.GetManifestResourceStream("Dayledge.ico"))
        {
            if (icon != null)
                Icon = BitmapFrame.Create(icon, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        }
        Width = 1120;
        Height = 800;
        MinWidth = 820;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen; // Until PlaceInFreeSpace finds the free space at the left.
        FontFamily = new FontFamily("Segoe UI, Yu Gothic UI, Meiryo");
        UseLayoutRounding = true;
        SourceInitialized += (sender, args) => { theme.ApplyCaption(this); PlaceInFreeSpace(); };
        ContentRendered += (sender, args) => FitFrameOnce();
        SystemEvents.UserPreferenceChanged += PreferencesChanged;
        SystemParameters.StaticPropertyChanged += SystemParametersChanged;
        Closed += (sender, args) =>
        {
            SystemEvents.UserPreferenceChanged -= PreferencesChanged;
            SystemParameters.StaticPropertyChanged -= SystemParametersChanged;
        };
        StartGoogle();
        RefreshTheme();
    }

    private void RunWithTray(bool atStartup)
    {
        var app = new Application();
        app.SessionEnding += (sender, args) => closeAllowed = true; // Never hold up a Windows shutdown.
        using (var stream = typeof(Dayledge).Assembly.GetManifestResourceStream("Dayledge.ico"))
        {
            if (stream == null)
            {
                app.Run(this);
                return;
            }
            using (var show = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.AutoReset, ShowSignal))
            using (var quit = new System.Threading.EventWaitHandle(false, System.Threading.EventResetMode.ManualReset, QuitSignal))
            using (var icon = new Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize))
            using (var menu = new Forms.ContextMenuStrip())
            using (var tray = new Forms.NotifyIcon { Icon = icon, Text = "Dayledge", ContextMenuStrip = menu })
            {
                menu.Items.Add("今日のミニ表示", null, (sender, args) => ShowMini());
                menu.Items.Add("Dayledge を開く", null, (sender, args) => OpenFromTray());
                menu.Items.Add(new Forms.ToolStripSeparator());
                var autoStart = new Forms.ToolStripMenuItem("Windows の起動時に自動で起動");
                autoStart.Click += (sender, args) =>
                {
                    try { SetAutoStart(!AutoStart); }
                    catch (Exception error) { MessageBox.Show("自動起動の設定を変更できませんでした。\n" + error.Message, "Dayledge"); }
                };
                menu.Opening += (sender, args) => autoStart.Checked = AutoStart;
                menu.Items.Add(autoStart);
                menu.Items.Add("終了", null, (sender, args) => Quit());
                var waiting = System.Threading.ThreadPool.RegisterWaitForSingleObject(show,
                    (state, timedOut) => Dispatcher.BeginInvoke(new Action(OpenFromTray)), null, -1, false);
                // The installer asks for this before replacing the files.
                var quitWaiting = System.Threading.ThreadPool.RegisterWaitForSingleObject(quit,
                    (state, timedOut) => Dispatcher.BeginInvoke(new Action(QuitForUpdate)), null, -1, true);
                hiddenInTray = () => ShowTrayHint(tray);
                tray.MouseClick += (sender, args) =>
                {
                    if (args.Button == Forms.MouseButtons.Left) ShowMini();
                };
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
                string lastSummary = null, lastStrip = null;
                DateTime lastDate = DateTime.MinValue;
                Action refresh = () =>
                {
                    var date = DateTime.Today;
                    var lines = MiniLines(date).ToList();
                    string summary = lines.Count == 0 ? "今日の予定・To Do はありません" : string.Join("  /  ", lines);
                    if (mini != null) PositionMini();
                    // The strip's own lines too: a time left changes every minute (2.3.3).
                    string strip = string.Join("\n", StripLines(date)) + "\n" + StripCountText(date);
                    if (lastSummary == summary && lastStrip == strip && lastDate == date) return;
                    bool listChanged = lastSummary != summary || lastDate != date;
                    lastStrip = strip;
                    if (!listChanged)
                    {
                        if (mini != null && (miniPopup == null || !miniPopup.IsOpen)) { DrawMini(); PositionMini(); }
                        else lastStrip = null; // Try again next minute, once the list is closed.
                        return;
                    }
                    lastSummary = summary;
                    lastDate = date;
                    tray.Text = "Dayledge\n" + (summary.Length > 54 ? summary.Substring(0, 53) + "…" : summary);
                    TaskbarItemInfo = new System.Windows.Shell.TaskbarItemInfo { Description = summary };
                    if (mini != null) { DrawMini(); PositionMini(); }
                };
                timer.Tick += (sender, args) => refresh();
                stripTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(StripSeconds) };
                stripTimer.Tick += (sender, args) =>
                {
                    if (mini == null) return;
                    var button = mini.Content as Button;
                    if (button == null || button.IsMouseOver || miniPopup.IsOpen) return;
                    PositionMini();
                    var lines = StripItems(DateTime.Today);
                    if (lines.Count > 1 && !settings.StripSideBySide)
                    {
                        miniIndex = (miniIndex + 1) % lines.Count;
                        FillStripText(miniSummary, new[] { lines[miniIndex] }, TaskbarColors.Current(theme));
                    }
                };
                StateChanged += (sender, args) =>
                {
                    refresh();
                    if (WindowState == WindowState.Minimized) Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (IsLoaded && WindowState == WindowState.Minimized && mini == null
                            && settings.TaskbarMode == AppSettings.TaskbarWhenMinimized) ShowMini();
                    }));
                    else if (mini != null && settings.TaskbarMode != AppSettings.TaskbarAlways) mini.Close();
                };
                Activated += (sender, args) => refresh();
                Closed += (sender, args) => { timer.Stop(); stripTimer.Stop(); if (mini != null) mini.Close(); };
                refresh();
                timer.Start();
                stripTimer.Start();
                if (settings.TaskbarMode == AppSettings.TaskbarAlways) Dispatcher.BeginInvoke(new Action(ApplyTaskbarMode));
                tray.Visible = true;
                OfferSetupGuide();
                OfferWhatsNew();
                // An update writes the startup entry again, so keep the choice to turn it off.
                if (File.Exists(AutoStartOffPath))
                    try { SetAutoStart(false); } catch (Exception) { }
                if (atStartup)
                {
                    // Stay in the notification area until the window is asked for.
                    app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    Closed += (sender, args) => app.Shutdown();
                    new WindowInteropHelper(this).EnsureHandle();
                    syncTimer.Start();
                    Dispatcher.BeginInvoke(new Action(SyncLater));
                    app.Run();
                }
                else app.Run(this);
                waiting.Unregister(null);
                quitWaiting.Unregister(null);
                tray.Visible = false;
            }
        }
    }

    // Kept from Daybook: DayledgeCloser.cs signals Quit by this name, also for versions before 2.2.3.
    private const string ShowSignal = @"Local\Daybook.Show";
    private const string QuitSignal = @"Local\Daybook.Quit";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private string AutoStartOffPath { get { return Path.Combine(store.FolderPath, "autostart-off.txt"); } }

    private static bool AutoStart
    {
        get
        {
            using (var run = Registry.CurrentUser.OpenSubKey(RunKey))
            using (var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey))
            {
                // Windows Settings and Task Manager turn an entry off with an odd first byte.
                var state = approved == null ? null : approved.GetValue("Dayledge") as byte[];
                return run != null && run.GetValue("Dayledge") != null && (state == null || state.Length == 0 || state[0] % 2 == 0);
            }
        }
    }

    private void SetAutoStart(bool on)
    {
        if (on)
        {
            using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                run.SetValue("Dayledge", "\"" + typeof(Dayledge).Assembly.Location + "\" --startup");
                run.DeleteValue(LegacyRunName, false);
            }
            using (var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, true))
                if (approved != null) approved.DeleteValue("Dayledge", false);
            if (File.Exists(AutoStartOffPath)) File.Delete(AutoStartOffPath);
            return;
        }
        Directory.CreateDirectory(store.FolderPath);
        File.WriteAllText(AutoStartOffPath, "1");
        using (var run = Registry.CurrentUser.OpenSubKey(RunKey, true))
            if (run != null)
            {
                run.DeleteValue("Dayledge", false);
                run.DeleteValue(LegacyRunName, false);
            }
    }

    // Before 2.2.3 the app was called Daybook and started with this entry; it is removed when the choice is changed.
    private const string LegacyRunName = "Daybook";

    private Action hiddenInTray; // Set only while the notification icon is available.
    private bool quitting;

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int process);
    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr window);

    protected override void OnClosing(System.ComponentModel.CancelEventArgs args)
    {
        if (hiddenInTray != null && !quitting && !closeAllowed && !settings.QuitOnClose)
        {
            args.Cancel = true;
            Hide();
            if (syncDirty) SyncLater();
            hiddenInTray();
            return;
        }
        base.OnClosing(args);
    }

    private void Quit()
    {
        // An open editor or message must be answered first.
        if (OwnedWindows.Cast<Window>().Any(w => w.IsVisible) || !IsWindowEnabled(new WindowInteropHelper(this).Handle))
        {
            OpenFromTray();
            return;
        }
        if (quitting) return;
        quitting = true;
        Close();
    }

    private void QuitForUpdate()
    {
        if (quitting) return;
        quitting = true;
        // Open editors are closed without saving; everything already saved is kept.
        foreach (var owned in OwnedWindows.Cast<Window>().ToList()) owned.Close();
        Close();
    }

    private void ShowTrayHint(Forms.NotifyIcon tray)
    {
        var path = Path.Combine(store.FolderPath, "tray-hint.txt");
        try
        {
            if (File.Exists(path)) return;
            Directory.CreateDirectory(store.FolderPath);
            File.WriteAllText(path, "1");
        }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }
        tray.ShowBalloonTip(5000, "Dayledge は起動しています", "終了するときは、通知領域のアイコンを右クリックして「終了」を選びます。", Forms.ToolTipIcon.None);
    }

    private Window mini;

    /// <summary>With the strip always shown, closing only folds the list away.</summary>
    private void CloseMiniOrList()
    {
        if (mini == null) return;
        if (settings.TaskbarMode == AppSettings.TaskbarAlways) { if (miniPopup != null) miniPopup.IsOpen = false; }
        else mini.Close();
    }
    private int miniIndex;
    private Popup miniPopup;
    private TextBlock miniSummary, miniClock;
    private System.Windows.Threading.DispatcherTimer stripTimer;

    /// <summary>Seconds between the lines shown one at a time (2.4.0: chosen in the settings).</summary>
    private int StripSeconds { get { return AppSettings.StripIntervals[settings.StripInterval]; } }

    private IEnumerable<string> MiniLines(DateTime date)
    {
        return MiniItems(date).Select(item => item.Text);
    }

    /// <summary>Everything of the day, for the list that opens from the strip and the tooltip of the notification icon.</summary>
    private IEnumerable<StripLine> MiniItems(DateTime date)
    {
        foreach (var item in EventsOn(date).OrderBy(e => e.Time))
            yield return new StripLine { Text = TimeRange(item) + "　" + item.Title, Entry = item };
        foreach (var item in entries.Where(e => !e.IsEvent && !e.Done && e.Date <= date)
            .OrderByDescending(e => e.Priority).ThenBy(e => e.Date).ThenBy(e => e.Title))
            yield return new StripLine { Text = "To Do　" + (item.Date < date ? "期限切れ・" : "") + PriorityName(item.Priority) + "　" + item.Title, Entry = item };
    }

    /// <summary>The lines on the taskbar strip, with what the settings leave out (2.3.3). The list shows everything.</summary>
    private IEnumerable<string> StripLines(DateTime date)
    {
        return StripLines(date, DateTime.Now);
    }

    internal IEnumerable<string> StripLines(DateTime date, DateTime now)
    {
        return StripItems(date, now).Select(item => item.Text);
    }

    /// <summary>One line of the strip, with the entry it is about for its icon and colour (2.4.0).</summary>
    internal sealed class StripLine
    {
        public string Text;
        public Entry Entry;
    }

    private List<StripLine> StripItems(DateTime date)
    {
        return StripItems(date, DateTime.Now);
    }

    internal List<StripLine> StripItems(DateTime date, DateTime now)
    {
        var lines = new List<StripLine>();
        int minute = now.Date == date ? now.Hour * 60 + now.Minute : now.Date < date ? -1 : 24 * 60;
        if (!settings.StripNoEvents)
        {
            var events = new List<Tuple<Entry, int, int, bool>>(); // Entry, start, end (start without one), timed.
            foreach (var item in EventsOn(date).OrderBy(e => e.Time))
            {
                int start, end;
                bool timed = TryMinutes(item.Time, out start);
                if (!timed) start = end = -1;
                else if (!TryMinutes(item.EndTime, out end) || end < start) end = start;
                if (!timed && settings.StripNoAllDay) continue;
                if (settings.StripNoPast && timed && end < minute) continue;
                events.Add(Tuple.Create(item, start, end, timed));
            }
            // 2.4.0: what is going on now. An event without an end counts as on for its first 30 minutes, as in the schedule.
            Func<Tuple<Entry, int, int, bool>, bool> current = e => e.Item4 && e.Item2 <= minute
                && minute < (e.Item3 > e.Item2 ? e.Item3 : e.Item2 + ShortEvent);
            if (settings.StripRange != AppSettings.RangeAll)
            {
                var upcoming = events.Where(e => e.Item4 && e.Item2 > minute).ToList();
                int next = upcoming.Count == 0 ? -1 : upcoming.Min(e => e.Item2);
                events = events.Where(e => !e.Item4 || current(e)
                    || (settings.StripRange == AppSettings.RangeNowAndNext && e.Item4 && e.Item2 == next)).ToList();
            }
            // 2.4.0: two or more events at the same time.
            var nowEvents = events.Where(current).ToList();
            List<StripLine> combined = null;
            if (nowEvents.Count > 1 && settings.StripOverlap != AppSettings.OverlapAll)
            {
                Tuple<Entry, int, int, bool> keep = null;
                if (settings.StripOverlap == AppSettings.OverlapLatest)
                    keep = nowEvents.OrderByDescending(e => e.Item2).ThenBy(e => e.Item3).First();
                else if (settings.StripOverlap == AppSettings.OverlapEarliest)
                    keep = nowEvents.OrderBy(e => e.Item2).ThenBy(e => e.Item3).First();
                int at = events.IndexOf(nowEvents[0]);
                events = events.Where(e => !nowEvents.Contains(e) || e == keep).ToList();
                if (keep == null)
                {
                    // One line for all of them, where the first of them was.
                    combined = new List<StripLine> { new StripLine {
                        Text = string.Join("　＋　", nowEvents.Select(e => StripEventText(e.Item1, e.Item2, e.Item3, true, minute))), Entry = nowEvents[0].Item1 } };
                    events.Insert(Math.Min(at, events.Count), null);
                }
            }
            foreach (var e in events)
            {
                if (e == null) { lines.AddRange(combined); continue; }
                lines.Add(new StripLine { Text = StripEventText(e.Item1, e.Item2, e.Item3, e.Item4, minute), Entry = e.Item1 });
            }
            if (settings.StripTomorrow && settings.StripRange == AppSettings.RangeAll)
                foreach (var item in EventsOn(date.AddDays(1)).OrderBy(e => e.Time))
                {
                    if (string.IsNullOrEmpty(item.Time) && settings.StripNoAllDay) continue;
                    lines.Add(new StripLine { Text = "明日　" + (settings.StripNoTimes ? "" : TimeRange(item) + "　") + item.Title + StripNote(item), Entry = item });
                }
        }
        if (!settings.StripNoTodos)
            foreach (var item in entries.Where(e => !e.IsEvent && !e.Done && e.Date <= date)
                .OrderByDescending(e => e.Priority).ThenBy(e => e.Date).ThenBy(e => e.Title))
            {
                var marks = new List<string>();
                if (item.Date < date) marks.Add("期限切れ");
                if (!settings.StripNoPriority) marks.Add(PriorityName(item.Priority));
                lines.Add(new StripLine { Text = "To Do　" + (marks.Count == 0 ? "" : string.Join("・", marks) + "　") + item.Title + StripNote(item), Entry = item });
            }
        return lines;
    }

    private string StripEventText(Entry item, int start, int end, bool timed, int minute)
    {
        string left = "";
        if (settings.StripCountdown && timed)
        {
            if (start > minute) left = "（あと" + DurationText(start - minute) + "）";
            else if (end > minute) left = "（いま・残り" + DurationText(end - minute) + "）";
        }
        return (settings.StripNoTimes ? "" : TimeRange(item) + "　") + item.Title + left + StripNote(item);
    }

    /// <summary>The first line of the notes, when chosen (2.4.0).</summary>
    private string StripNote(Entry item)
    {
        if (!settings.StripNotes || string.IsNullOrWhiteSpace(item.Notes)) return "";
        string first = item.Notes.Trim().Split('\n')[0].Trim();
        return "・" + (first.Length > 30 ? first.Substring(0, 29) + "…" : first);
    }

    /// <summary>How many events and open To Dos there are today, for the strip.</summary>
    private string StripCountText(DateTime date)
    {
        int events = EventsOn(date).Count();
        int todos = entries.Count(e => !e.IsEvent && !e.Done && e.Date <= date);
        var parts = new List<string>();
        if (!settings.StripNoEvents) parts.Add("予定 " + events);
        if (!settings.StripNoTodos) parts.Add("To Do " + todos);
        return string.Join("・", parts);
    }

    private string StripEmptyText
    {
        get
        {
            string events = settings.StripRange == AppSettings.RangeNow ? "いまの予定" : settings.StripRange == AppSettings.RangeNowAndNext ? "これからの予定" : "予定";
            return settings.StripNoEvents ? "To Do なし" : settings.StripNoTodos ? events + "なし" : events + "・To Do なし";
        }
    }

    private const string StripSeparator = "　／　";

    /// <summary>The size of the strip's text (2.4.0: smaller, standard or larger).</summary>
    private double StripFontSize { get { return AppSettings.StripFontSizes[settings.StripFontSize]; } }

    private TextBlock StripText(IList<StripLine> lines, TaskbarColors bar)
    {
        var text = Label("", StripFontSize, bar.Ink, settings.StripBold ? FontWeights.SemiBold : FontWeights.Normal);
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        FillStripText(text, lines, bar);
        return text;
    }

    /// <summary>
    /// Puts the lines into the strip's one text, so a long text is cut with "…" as a whole.
    /// With the choice on, each line starts with the colour mark and the icon of its event or To Do (2.4.0).
    /// </summary>
    private void FillStripText(TextBlock block, IList<StripLine> lines, TaskbarColors bar)
    {
        block.Inlines.Clear();
        var parts = new List<string>();
        for (int index = 0; index < lines.Count; index++)
        {
            var line = lines[index];
            if (index > 0) block.Inlines.Add(new System.Windows.Documents.Run(StripSeparator) { Foreground = bar.Muted });
            if (line.Entry != null && settings.StripColorMark)
            {
                var hue = Palette.Find(line.Entry.Color) ?? theme.Hue;
                block.Inlines.Add(new System.Windows.Documents.Run("● ")
                {
                    Foreground = theme.HighContrast ? bar.Accent : new SolidColorBrush(bar.Dark ? hue.Dark : hue.Light)
                });
            }
            string glyph = line.Entry == null || !settings.StripIcon ? null : EntryGlyph(line.Entry);
            if (glyph != null)
            {
                block.Inlines.Add(new System.Windows.Documents.Run(glyph)
                {
                    FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = StripFontSize - 1, FontWeight = FontWeights.Normal,
                    BaselineAlignment = BaselineAlignment.Center
                });
                block.Inlines.Add(new System.Windows.Documents.Run(" "));
            }
            block.Inlines.Add(new System.Windows.Documents.Run(line.Text));
            parts.Add(line.Text);
        }
        System.Windows.Automation.AutomationProperties.SetName(block, string.Join(StripSeparator, parts));
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    private void ShowMini()
    {
        var dialog = OwnedWindows.Cast<Window>().FirstOrDefault(w => w.IsVisible);
        if (dialog != null) { dialog.Activate(); return; }
        if (settings.TaskbarMode != AppSettings.TaskbarAlways && IsVisible && WindowState != WindowState.Minimized)
            WindowState = WindowState.Minimized;
        if (mini != null) { mini.Activate(); return; }
        miniIndex = 0;
        mini = new Window
        {
            Title = "Dayledge · 今日", Width = 250, Height = 32, AllowsTransparency = true, ShowActivated = false, WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = true, FontFamily = FontFamily
        };
        mini.Closed += (sender, args) =>
        {
            if (miniPopup != null) miniPopup.IsOpen = false;
            miniPopup = null;
            miniSummary = null;
            miniClock = null;
            mini = null;
        };
        mini.PreviewKeyDown += (sender, args) => { if (args.Key == Key.Escape) CloseMiniOrList(); };
        DrawMini();
        mini.Show();
        PositionMini();
        var visibilityTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        visibilityTimer.Tick += (sender, args) =>
        {
            if (mini != null && KeepMiniVisible() && !miniPopup.IsOpen) PositionMini();
            // The clock on the strip (2.4.0) turns with the minute, not with the one-minute refresh, which can be late.
            string clock = DateTime.Now.ToString("H:mm", CultureInfo.InvariantCulture);
            if (miniClock != null && miniClock.Text != clock) miniClock.Text = clock;
        };
        // When another window or the taskbar comes to the front, put the strip back on top at once
        // instead of waiting for the timer, so it does not vanish for a moment (2.2.3).
        foregroundHook = (hook, kind, window, objectId, child, thread, time) =>
        {
            if (mini != null && mini.IsVisible && miniPopup != null && !miniPopup.IsOpen) PositionMini();
        };
        var hookHandle = SetWinEventHook(3, 3, IntPtr.Zero, foregroundHook, 0, 0, 0); // EVENT_SYSTEM_FOREGROUND, out of context.
        mini.Closed += (sender, args) =>
        {
            visibilityTimer.Stop();
            if (hookHandle != IntPtr.Zero) UnhookWinEvent(hookHandle);
        };
        visibilityTimer.Start();
    }

    private delegate void WinEventProc(IntPtr hook, uint kind, IntPtr window, int objectId, int child, uint thread, uint time);
    private WinEventProc foregroundHook; // Kept here so the collector does not take it while Windows still calls it.
    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint process, uint thread, uint flags);
    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hook);

    private bool miniOnLeft;

    /// <summary>
    /// The taskbar strip starts on the left until a side is chosen (2.4.2; before, it started on the right).
    /// A side chosen before, saved in mini-side.txt, stays as it is.
    /// </summary>
    internal static bool MiniStartsOnLeft(string sidePath)
    {
        try { return !File.Exists(sidePath) || File.ReadAllText(sidePath).Trim() != "Right"; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BarRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string className, string title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string title);
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out BarRect rect);
    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Drawing.Point point);
    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    private static void RestoreMiniAboveTaskbar(IntPtr miniHandle, IntPtr taskbar, Drawing.Point center)
    {
        // A taskbar click can reorder two topmost windows without moving either.
        if (GetAncestor(WindowFromPoint(center), 2) == taskbar)
            SetWindowPos(miniHandle, new IntPtr(-1), 0, 0, 0, 0, 0x0013); // No move, resize or activation.
    }

    private void PositionMini()
    {
        var handle = new WindowInteropHelper(mini).Handle;
        var bar = FindWindow("Shell_TrayWnd", null);
        BarRect bounds;
        if (handle == IntPtr.Zero || !GetWindowRect(bar, out bounds)) return;
        var source = HwndSource.FromHwnd(handle);
        if (source == null || source.CompositionTarget == null) return;
        var scale = source.CompositionTarget.TransformToDevice;
        int left = bounds.Left + (int)(48 * scale.M11);
        int right = bounds.Right - (int)(150 * scale.M11);
        BarRect tray;
        bool hasTray = GetWindowRect(FindWindowEx(bar, IntPtr.Zero, "TrayNotifyWnd", null), out tray) && tray.Left > left;
        if (hasTray) right = tray.Left - 4;
        bool vertical = bounds.Bottom - bounds.Top > bounds.Right - bounds.Left;
        int width = vertical ? bounds.Right - bounds.Left : Math.Min((int)(250 * scale.M11), Math.Max(1, right - left));
        int x = vertical ? bounds.Left : miniOnLeft ? left : right - width;
        if (!vertical)
        {
            ReadStripRoom(bar, bounds, hasTray ? tray : (BarRect?)null, scale.M11);
            var room = stripRoom == null ? null : miniOnLeft ? stripRoom[0] : stripRoom[1];
            if (room.HasValue)
            {
                // 2.3.3: as wide as the text needs, up to the chosen width and the free part of the taskbar.
                int most = AppSettings.StripWidths[settings.StripWidth];
                int wanted = Math.Max(1, (int)Math.Ceiling(Math.Min(stripNeed, most == 0 ? double.MaxValue : most) * scale.M11));
                int least = Math.Min(wanted, (int)(100 * scale.M11));
                // With too little room, a narrow strip still shows; it then covers part of the buttons, as before 2.3.3.
                width = room.Value.Width >= least ? Math.Min(wanted, room.Value.Width) : Math.Min(wanted, (int)(140 * scale.M11));
                x = miniOnLeft ? room.Value.Left : room.Value.Right - width;
            }
        }
        // Fill the taskbar from top to bottom, so no gap shows above or below the strip (2.2.2).
        int height = vertical ? Math.Min((int)(48 * scale.M22), bounds.Bottom - bounds.Top) : bounds.Bottom - bounds.Top;
        int y = vertical ? (miniOnLeft ? bounds.Top + 48 : bounds.Bottom - height - 150) : bounds.Top;
        BarRect current;
        if (GetWindowRect(handle, out current) && current.Left == x && current.Top == y &&
            current.Right == x + width && current.Bottom == y + height)
        {
            RestoreMiniAboveTaskbar(handle, bar, new Drawing.Point(x + width / 2, y + height / 2));
            return;
        }
        SetWindowPos(handle, new IntPtr(-1), x, y, width, height, 0x0010);
    }

    private TaskbarSpace.Span?[] stripRoom; // The free part of the taskbar for the left and the right side, or null.
    private DateTime stripRoomRead = DateTime.MinValue;
    private bool stripRoomReading;
    private double stripNeed = 250; // The width the strip's content asks for, set by DrawMini.

    /// <summary>
    /// Reads again, every 2 seconds, where the taskbar buttons are, away from this thread.
    /// Apps opening and closing move the icons, and the screen size can change.
    /// </summary>
    private void ReadStripRoom(IntPtr bar, BarRect bounds, BarRect? tray, double scale)
    {
        if (stripRoomReading || DateTime.UtcNow - stripRoomRead < TimeSpan.FromSeconds(2)) return;
        stripRoomReading = true;
        System.Threading.Tasks.Task.Run(() =>
        {
            var occupied = TaskbarSpace.Occupied(bar, bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
            if (occupied == null) return null;
            if (tray.HasValue) occupied.Add(new TaskbarSpace.Span(tray.Value.Left, tray.Value.Right));
            int enough = (int)(100 * scale), margin = (int)(6 * scale);
            return new[]
            {
                TaskbarSpace.Free(occupied, bounds.Left, bounds.Right, true, enough, margin),
                TaskbarSpace.Free(occupied, bounds.Left, bounds.Right, false, enough, margin)
            };
        }).ContinueWith(read => Dispatcher.BeginInvoke(new Action(() =>
        {
            stripRoomReading = false;
            stripRoomRead = DateTime.UtcNow;
            var found = read.IsFaulted ? null : read.Result;
            bool changed = found == null ? stripRoom != null : stripRoom == null || !found.SequenceEqual(stripRoom);
            stripRoom = found;
            if (changed && mini != null) PositionMini();
        })));
    }

    private void ChooseMiniSide(bool left)
    {
        try
        {
            var path = store.MiniSidePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, left ? "Left" : "Right");
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        catch (Exception error)
        {
            MessageBox.Show(mini ?? (Window)this, "表示位置を保存できませんでした。\n" + error.Message, "Dayledge");
            return;
        }
        miniOnLeft = left;
        if (mini != null) PositionMini();
    }

    private void DrawMini()
    {
        var lines = StripItems(DateTime.Today);
        if (miniPopup != null) miniPopup.IsOpen = false;
        miniIndex = lines.Count == 0 ? 0 : miniIndex % lines.Count;
        var bar = TaskbarColors.Current(theme);
        var shown = lines.Count == 0 ? new[] { new StripLine { Text = StripEmptyText } }
            : settings.StripSideBySide ? lines.ToArray() : new[] { lines[miniIndex] };
        miniSummary = StripText(shown, bar);
        var strip = new DockPanel();
        miniClock = null;
        if (settings.StripClock)
        {
            // 2.4.0: the time now, at the very left.
            miniClock = Label(DateTime.Now.ToString("H:mm", CultureInfo.InvariantCulture), StripFontSize, bar.Ink, FontWeights.SemiBold);
            miniClock.Margin = new Thickness(0, 0, 8, 0);
            strip.Children.Add(miniClock);
        }
        if (!settings.StripNoMark)
        {
            var mark = BrandMark(22, 12);
            mark.Margin = new Thickness(0, 0, 7, 0);
            strip.Children.Add(mark);
        }
        if (!settings.StripNoToday)
        {
            var today = Label("今日", 12, bar.Accent, FontWeights.SemiBold);
            today.Margin = new Thickness(0, 0, 7, 0);
            strip.Children.Add(today);
        }
        if (settings.StripDate)
        {
            var date = Label(DateTime.Today.ToString("M/d（ddd）", Ja), 12, bar.Muted);
            date.Margin = new Thickness(0, 0, 7, 0);
            strip.Children.Add(date);
        }
        var expand = Glyph("\uE70E", bar.Muted, 10);
        expand.Margin = new Thickness(4, 0, 0, 0);
        DockPanel.SetDock(expand, Dock.Right);
        strip.Children.Add(expand);
        if (settings.StripCount)
        {
            var count = Label(StripCountText(DateTime.Today), 11, bar.Muted);
            count.Margin = new Thickness(7, 0, 0, 0);
            DockPanel.SetDock(count, Dock.Right);
            strip.Children.Add(count);
        }
        // Measured before the text goes in: the rest of the strip, then the longest text it shows in turn.
        strip.SetValue(System.Windows.Documents.TextElement.FontFamilyProperty, FontFamily);
        strip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double rest = strip.DesiredSize.Width;
        var texts = lines.Count == 0 || settings.StripSideBySide ? new[] { shown } : lines.Select(line => new[] { line }).ToArray();
        double longest = texts.Max(text =>
        {
            var probe = StripText(text, bar);
            probe.FontFamily = FontFamily;
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return probe.DesiredSize.Width;
        });
        stripNeed = Math.Ceiling(rest + longest + 6 + 8 + 4); // The button's padding, and a little room so nothing is cut.
        strip.Children.Add(miniSummary);

        miniPopup = new Popup { Placement = PlacementMode.Top, StaysOpen = false, AllowsTransparency = true };
        Action open = () =>
        {
            miniPopup.Child = MiniAgenda();
            miniPopup.IsOpen = true;
            miniPopup.Child.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        };
        var button = StripButton(strip, open, bar);
        button.ToolTip = "今日の一覧と表示位置";
        button.MouseRightButtonUp += (sender, args) => { args.Handled = true; open(); };
        miniPopup.PlacementTarget = button;
        mini.Background = Brushes.Transparent;
        mini.Content = button;
    }

    /// <summary>
    /// The strip fills the taskbar from top to bottom and has no frame of its own, so it looks like part of the taskbar.
    /// It shows no highlight or frame, even when pointed at.
    /// </summary>
    private Button StripButton(UIElement content, Action action, TaskbarColors bar)
    {
        var button = new Button
        {
            Content = content, Foreground = bar.Ink, Background = Brushes.Transparent, BorderBrush = Brushes.Transparent,
            Padding = new Thickness(6, 0, 8, 0), FontSize = 13, MinHeight = 0, Focusable = true,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center
        };
        // Almost transparent, so the whole height takes clicks while the taskbar shows through.
        var area = new FrameworkElementFactory(typeof(Grid));
        area.SetValue(Panel.BackgroundProperty, new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)));
        var frame = new FrameworkElementFactory(typeof(Border), "Frame");
        frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        frame.SetValue(Border.MarginProperty, new Thickness(0, 4, 0, 4));
        frame.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        frame.SetValue(Border.BorderBrushProperty, bar.Frame);
        frame.SetValue(Border.BackgroundProperty, bar.Rest);
        area.AppendChild(frame);
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.MarginProperty, new TemplateBindingExtension(Control.PaddingProperty));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, new TemplateBindingExtension(Control.VerticalContentAlignmentProperty));
        area.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = area };
        // No highlight or frame when pointed at (2.2.2): the strip stays flat on the taskbar.
        button.Template = template;
        button.Click += (sender, args) => action();
        return button;
    }

    private Border BrandMark(int size, int glyphSize)
    {
        return new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 4.0),
            Background = theme.Accent, Child = Glyph("\uE787", theme.AccentInk, glyphSize) };
    }

    private Border MiniAgenda()
    {
        var body = new StackPanel { Width = 300, Margin = new Thickness(13) };
        var heading = new DockPanel();
        var close = Button("×", CloseMiniOrList);
        close.ToolTip = settings.TaskbarMode == AppSettings.TaskbarAlways ? "一覧を閉じる" : "ミニ表示を閉じる";
        DockPanel.SetDock(close, Dock.Right);
        heading.Children.Add(close);
        heading.Children.Add(Label(DateTime.Today.ToString("M月d日（ddd）", Ja), 18, theme.Ink, FontWeights.SemiBold));
        body.Children.Add(heading);

        var rows = new StackPanel();
        var agenda = MiniItems(DateTime.Today).ToList();
        if (agenda.Count == 0) agenda.Add(new StripLine { Text = "今日の予定・To Do はありません。" });
        foreach (var line in agenda)
        {
            var row = new DockPanel { Margin = new Thickness(2, 5, 2, 5) };
            // 2.4.0: each row with the icon and colour of its event or To Do.
            FrameworkElement icon = line.Entry == null ? (FrameworkElement)Glyph("\uE787", theme.Accent, 14) : IconBadge(line.Entry, 24, 12);
            icon.Margin = new Thickness(0, 0, 9, 0);
            row.Children.Add(icon);
            var text = Label(line.Text, 13, theme.Ink);
            text.TextWrapping = TextWrapping.Wrap;
            row.Children.Add(text);
            rows.Children.Add(row);
        }
        var scroll = new ScrollViewer { Content = rows, MaxHeight = 230, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        scroll.Resources.Add(typeof(ScrollBar), scrollbarStyle);
        body.Children.Add(scroll);
        body.Children.Add(new Border { Height = 1, Background = theme.Line, Margin = new Thickness(0, 8, 0, 8) });
        var actions = new DockPanel();
        var openMain = Button("本体を開く", OpenFromTray, card: true);
        DockPanel.SetDock(openMain, Dock.Right);
        actions.Children.Add(openMain);
        actions.Children.Add(Label("表示位置", 12, theme.Muted));
        foreach (bool left in new[] { true, false })
        {
            var side = Button(left ? "左側" : "右側", () => { ChooseMiniSide(left); DrawMini(); }, selected: miniOnLeft == left);
            side.Margin = new Thickness(4, 0, 0, 0);
            side.HorizontalAlignment = HorizontalAlignment.Left;
            actions.Children.Add(side);
        }
        body.Children.Add(actions);
        var frame = Card(body, new Thickness(0));
        frame.SetValue(System.Windows.Documents.TextElement.FontFamilyProperty, FontFamily);
        frame.PreviewKeyDown += (sender, args) =>
        {
            if (args.Key == Key.Escape) { miniPopup.IsOpen = false; args.Handled = true; }
        };
        return frame;
    }
    private void OpenFromTray()
    {
        var dialog = OwnedWindows.Cast<Window>().FirstOrDefault(window => window.IsVisible);
        if (dialog != null)
        {
            dialog.Activate();
            return;
        }
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (mini != null && settings.TaskbarMode != AppSettings.TaskbarAlways) mini.Close();
        else if (miniPopup != null) miniPopup.IsOpen = false;
        Activate();
    }

    private void PreferencesChanged(object sender, UserPreferenceChangedEventArgs args)
    {
        Dispatcher.BeginInvoke(new Action(RefreshTheme));
    }

    private void SystemParametersChanged(object sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == "WindowGlassColor" || args.PropertyName == "HighContrast")
            Dispatcher.BeginInvoke(new Action(RefreshTheme));
    }

    private void RefreshTheme()
    {
        theme = new Theme(settings);
        FontFamily = new FontFamily(AppSettings.Fonts[settings.FontChoice]);
        scrollbarStyle = ScrollbarStyle();
        Background = theme.Canvas;
        Foreground = theme.Ink;
        theme.ApplyCaption(this);
        Draw();
        if (mini != null) DrawMini();
    }

    /// <summary>Every page of the main window is drawn at the size chosen in the settings (2.4.2).</summary>
    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        var view = newContent as FrameworkElement;
        if (view == null || settings == null) return;
        double scale = AppSettings.UiScales[settings.UiScale];
        view.LayoutTransform = scale == 1.0 ? Transform.Identity : new ScaleTransform(scale, scale);
    }

    private static DateTime FirstOfMonth(DateTime date) { return new DateTime(date.Year, date.Month, 1); }

    private void Navigate(int destination)
    {
        if (destination != page) scroll = null;
        if (destination == SchedulePage && destination != page) scheduleJump = true;
        page = destination;
        Draw();
    }

    private void Draw()
    {
        if (guide != null) { DrawGuide(); return; }
        if (tour != null) { DrawWhatsNew(); return; }
        double offset = scroll == null ? 0 : scroll.VerticalOffset;
        shell = new Grid { Background = theme.Canvas };
        shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(204) });
        shell.ColumnDefinitions.Add(new ColumnDefinition());
        Content = shell;

        sidebar = new StackPanel { Margin = new Thickness(14, 24, 14, 14) };
        shell.Children.Add(new Border
        {
            Background = theme.Sidebar, BorderBrush = theme.Line, BorderThickness = new Thickness(0, 0, 1, 0),
            Child = sidebar
        });
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 2, 0, 30) };
        brand.Children.Add(BrandMark(34, 16));
        var name = Label("Dayledge", 21, theme.Ink, FontWeights.SemiBold);
        name.Margin = new Thickness(10, 0, 0, 0);
        brand.Children.Add(name);
        sidebar.Children.Add(brand);
        AddNav("今日", "\uE823", 0);
        AddNav("スケジュール", "\uE8BF", SchedulePage);
        AddNav("To Do", "\uE73A", 1);
        AddNav("カレンダー", "\uE787", 2);
        AddNav("Google 連携", "\uE895", 3);
        AddNav("設定", "\uE713", SettingsPage);

        content = new StackPanel { Margin = new Thickness(26, 24, 26, 26) };
        scroll = new ScrollViewer
        {
            Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        scroll.Resources.Add(typeof(ScrollBar), scrollbarStyle);
        Grid.SetColumn(scroll, 1);
        shell.Children.Add(scroll);

        if (loadError != null)
        {
            var warning = Label("保存データを読み込めませんでした。データを保護するため、この起動中は編集できません。", 13, theme.Warning);
            warning.ToolTip = loadError;
            content.Children.Add(warning);
        }
        if (page == 0) DrawToday();
        if (page == 1) DrawTasks();
        if (page == 2) DrawCalendar();
        if (page == 3) DrawGoogle();
        if (page == SchedulePage) DrawSchedule();
        if (page == SettingsPage) DrawSettings();
        if (offset > 0) scroll.ScrollToVerticalOffset(offset);
    }

    private void AddNav(string caption, string glyph, int destination)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Glyph(glyph, page == destination ? theme.Accent : theme.Muted, 16));
        var text = Label(caption, 14, theme.Ink, FontWeights.SemiBold);
        text.Margin = new Thickness(11, 0, 0, 0);
        row.Children.Add(text);
        var button = Button(row, () => Navigate(destination), selected: page == destination);
        System.Windows.Automation.AutomationProperties.SetName(button, caption);
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(0, 0, 0, 4);
        sidebar.Children.Add(button);
    }

    private void Header(string title, string subtitle, string action, Action onClick)
    {
        var line = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 23) };
        var add = Button("＋  " + action, onClick, primary: true);
        add.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(add, Dock.Right);
        line.Children.Add(add);
        var heading = new StackPanel();
        heading.Children.Add(Label(title, 32, theme.Ink, FontWeights.SemiBold));
        var sub = Label(subtitle, 14, theme.Muted);
        sub.Margin = new Thickness(0, 5, 0, 0);
        heading.Children.Add(sub);
        line.Children.Add(heading);
        content.Children.Add(line);
    }

    private void DrawToday()
    {
        DateTime today = DateTime.Today;
        Header("今日", today.ToString("yyyy年M月d日（dddd）", Ja), "タスクを追加", () => Edit(null, false, today));
        var summary = new UniformGrid { Columns = 3, Margin = new Thickness(-4, 0, -4, 22) };
        AddMetric(summary, "未完了の To Do", entries.Count(e => !e.IsEvent && !e.Done), "\uE73A", () => OpenTasks(1));
        AddMetric(summary, "今日の予定", EventsOn(today).Count(), "\uE787", () => ShowDay(today));
        AddMetric(summary, "期限切れ", entries.Count(e => !e.IsEvent && !e.Done && e.Date < today), "\uE7BA", () => OpenTasks(3));
        content.Children.Add(summary);
        AddTodaySchedule(today);

        var due = entries.Where(e => !e.IsEvent && !e.Done && e.Date <= today)
            .OrderBy(e => e.Date).ThenByDescending(e => e.Priority).ThenBy(e => e.Title);
        if (due.Any()) AddSection(content, "今日までの To Do", due, null);
        else
        {
            // Nothing is due yet, so show everything that is still open instead.
            var open = entries.Where(e => !e.IsEvent && !e.Done)
                .OrderBy(e => e.Date ?? DateTime.MaxValue).ThenByDescending(e => e.Priority).ThenBy(e => e.Title);
            AddSection(content, "全体の To Do", open, "未完了の To Do はありません。");
        }
        var events = EventsOn(today).OrderBy(e => e.Time);
        AddSection(content, "今日の予定", events, "今日の予定はありません。", Button("＋  予定を追加", () => Edit(null, true, today)));
    }

    private void AddMetric(Panel panel, string caption, int count, string glyph, Action action)
    {
        var row = new DockPanel();
        var badge = new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(8),
            Background = theme.Tint, Child = Glyph(glyph, theme.Accent, 16),
            Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(badge, Dock.Left);
        row.Children.Add(badge);
        var words = new StackPanel();
        words.Children.Add(Label(count.ToString(Ja), 25, theme.Ink, FontWeights.SemiBold));
        words.Children.Add(Label(caption, 12, theme.Muted));
        row.Children.Add(words);
        var button = Button(row, action, card: true);
        System.Windows.Automation.AutomationProperties.SetName(button, caption + " " + count);
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(4, 0, 4, 0);
        button.Padding = new Thickness(12, 12, 10, 12);
        panel.Children.Add(button);
    }

    private void DrawTasks()
    {
        Header("To Do", "やることや期限を管理", "タスクを追加", () => Edit(null, false, null));
        var filters = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var labels = new[] { "すべて", "未完了", "完了", "期限切れ" };
        for (int i = 0; i < labels.Length; i++)
        {
            int value = i;
            var button = Button(labels[i], () => { filter = value; Draw(); }, selected: filter == value);
            button.Margin = new Thickness(0, 0, 6, 0);
            filters.Children.Add(button);
        }
        content.Children.Add(filters);
        var priorities = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };
        var caption = Label("重要度", 12, theme.Muted, FontWeights.SemiBold);
        caption.Margin = new Thickness(0, 0, 8, 0);
        priorities.Children.Add(caption);
        foreach (Priority? priority in new Priority?[] { null, Priority.High, Priority.Normal, Priority.Low })
        {
            var button = Button(priority.HasValue ? PriorityName(priority.Value) : "すべて",
                () => { priorityFilter = priority; Draw(); }, selected: priorityFilter == priority);
            button.Margin = new Thickness(0, 0, 6, 0);
            System.Windows.Automation.AutomationProperties.SetName(button, "重要度 " + button.Content);
            priorities.Children.Add(button);
        }
        content.Children.Add(priorities);
        var tasks = entries.Where(e => !e.IsEvent &&
            (!priorityFilter.HasValue || e.Priority == priorityFilter.Value) &&
            (filter == 0 || (filter == 1 && !e.Done) || (filter == 2 && e.Done)
            || (filter == 3 && !e.Done && e.Date < DateTime.Today)))
            .OrderBy(e => e.Done).ThenByDescending(e => e.Priority)
            .ThenBy(e => e.Date ?? DateTime.MaxValue).ThenBy(e => e.Title);
        AddSection(content, null, tasks, "表示する To Do はありません。");
    }

    private void OpenTasks(int status)
    {
        filter = status;
        priorityFilter = null;
        Navigate(1);
    }

    private static string PriorityName(Priority value)
    {
        if (value == Priority.High) return "高";
        if (value == Priority.Low) return "低";
        return "通常";
    }

    private void ShowDay(DateTime day)
    {
        month = FirstOfMonth(day);
        selectedDay = day;
        Navigate(2);
    }

    private void MoveMonth(int offset)
    {
        var next = month.AddMonths(offset);
        int day = Math.Min(selectedDay.Day, DateTime.DaysInMonth(next.Year, next.Month));
        ShowDay(next.AddDays(day - 1));
    }

    private void DrawCalendar()
    {
        Header("カレンダー", "予定と To Do の期限を確認。日付を右クリックすると、その日の予定を表示します", "予定を追加", () => Edit(null, true, selectedDay));
        var card = new StackPanel { Margin = new Thickness(13) };
        content.Children.Add(Card(card, new Thickness(0, 0, 0, 19)));
        var toolbar = new DockPanel { Margin = new Thickness(2, 0, 2, 10) };
        var controls = new StackPanel { Orientation = Orientation.Horizontal };
        controls.Children.Add(CalendarButton("今日", "今日へ移動", () => ShowDay(DateTime.Today)));
        var previous = CalendarButton("‹", "前の月", () => MoveMonth(-1));
        previous.IsEnabled = month > new DateTime(1, 1, 1);
        controls.Children.Add(previous);
        var next = CalendarButton("›", "次の月", () => MoveMonth(1));
        next.IsEnabled = month < new DateTime(9999, 12, 1);
        controls.Children.Add(next);
        DockPanel.SetDock(controls, Dock.Right);
        toolbar.Children.Add(controls);
        toolbar.Children.Add(Label(month.ToString("yyyy年 M月", Ja), 22, theme.Ink, FontWeights.SemiBold));
        card.Children.Add(toolbar);

        card.Children.Add(WeekdayHeaders());
        var days = new UniformGrid { Columns = 7 };
        foreach (DateTime? date in CalendarDays(month))
        {
            if (!date.HasValue)
            {
                days.Children.Add(new Border());
                continue;
            }
            // 2.4.0: a repeating event shows on every day it reaches.
            var items = DayItems(date.Value).Where(e => e.IsEvent || !e.Done).ToList();
            if (items.Count == 0) items = null;
            days.Children.Add(DayCell(date.Value, items));
        }
        card.Children.Add(days);
        var agenda = DayItems(selectedDay)
            .OrderBy(e => !e.IsEvent).ThenBy(e => e.Done).ThenByDescending(e => e.Priority).ThenBy(e => e.Time);
        var add = Button("＋  To Do", () => Edit(null, false, selectedDay));
        DateTime shown = selectedDay;
        var open = Button("スケジュールで見る", () => ShowSchedule(shown));
        AddSection(content, selectedDay.ToString("M月d日（ddd）", Ja), agenda, "この日の予定・To Do はありません。", add, open);
    }

    private UniformGrid WeekdayHeaders()
    {
        var headers = new UniformGrid { Columns = 7, Margin = new Thickness(0, 2, 0, 4) };
        var weekdays = new[] { "日", "月", "火", "水", "木", "金", "土" };
        for (int index = 0; index < weekdays.Length; index++)
        {
            var header = Label(weekdays[index], 12, WeekendInk((DayOfWeek)index, theme.Muted), FontWeights.SemiBold);
            header.HorizontalAlignment = HorizontalAlignment.Center;
            headers.Children.Add(header);
        }
        return headers;
    }

    private Brush WeekendInk(DayOfWeek day, Brush weekday)
    {
        if (day == DayOfWeek.Saturday) return theme.Saturday;
        if (day == DayOfWeek.Sunday) return theme.Sunday;
        return weekday;
    }

    private static IEnumerable<DateTime?> CalendarDays(DateTime first)
    {
        int leading = (int)first.DayOfWeek;
        int cells = ((leading + DateTime.DaysInMonth(first.Year, first.Month) + 6) / 7) * 7;
        for (int index = 0; index < cells; index++)
        {
            long ticks = first.Ticks + (index - leading) * TimeSpan.TicksPerDay;
            yield return ticks >= DateTime.MinValue.Ticks && ticks <= DateTime.MaxValue.Ticks
                ? new DateTime(ticks) : (DateTime?)null;
        }
    }

    private Button CalendarButton(string caption, string accessibleName, Action action)
    {
        var button = Button(caption, action);
        button.Margin = new Thickness(4, 0, 0, 0);
        System.Windows.Automation.AutomationProperties.SetName(button, accessibleName);
        return button;
    }

    // 2.4.0: days are taller (58 before), so three events fit in each.
    private const double CalendarDayHeight = 104;
    private const int CalendarPreviews = 3;

    private Button DayCell(DateTime date, List<Entry> items)
    {
        var column = new StackPanel();
        bool today = date == DateTime.Today;
        bool currentMonth = date.Month == month.Month;
        var weekdayInk = today ? theme.Accent : currentMonth ? theme.Ink : theme.Muted;
        column.Children.Add(Label(date.Day.ToString(Ja), 13, WeekendInk(date.DayOfWeek, weekdayInk),
            today ? FontWeights.Bold : FontWeights.Normal));
        if (items != null)
        {
            // 2.4.0: taller days show up to three, each in its own colour and with its icon.
            var sorted = items.OrderBy(e => !e.IsEvent).ThenBy(e => string.IsNullOrEmpty(e.Time) ? "" : e.Time).ToList();
            foreach (var item in sorted.Take(CalendarPreviews))
            {
                var chip = new DockPanel { Margin = new Thickness(-3, 2, 0, 0) };
                var back = new Border { CornerRadius = new CornerRadius(4), Background = theme.EntryTint(item.Color), Padding = new Thickness(3, 1, 3, 1), Child = chip };
                string glyph = EntryGlyph(item);
                if (glyph != null)
                {
                    var mark = Glyph(glyph, theme.EntryInk(item.Color), 10);
                    mark.Margin = new Thickness(0, 0, 3, 0);
                    chip.Children.Add(mark);
                }
                var preview = Label((item.IsEvent && !string.IsNullOrEmpty(item.Time) ? item.Time + " " : "") + item.Title, 11, theme.Ink);
                preview.TextTrimming = TextTrimming.CharacterEllipsis;
                chip.Children.Add(preview);
                column.Children.Add(back);
            }
            if (items.Count > CalendarPreviews) column.Children.Add(Label("ほか " + (items.Count - CalendarPreviews) + " 件", 10, theme.Muted));
        }
        var button = Button(column, () => ShowDay(date), selected: date == selectedDay);
        button.ToolTip = (items == null ? "" : string.Join("\n", items.OrderBy(e => !e.IsEvent).ThenBy(e => e.Time ?? "")
                .Select(e => (e.IsEvent ? TimeRange(e) : "To Do") + "　" + e.Title)) + "\n") + "ダブルクリックでスケジュールを開く・右クリックでこの日の予定を表示";
        // 2.4.0: a double click opens the day in the schedule.
        button.PreviewMouseLeftButtonDown += (sender, args) =>
        {
            if (args.ClickCount != 2) return;
            args.Handled = true;
            ShowSchedule(date);
        };
        // 2.4.0: a right click (or the menu key) shows the day's events and To Dos at once.
        button.MouseRightButtonUp += (sender, args) => { args.Handled = true; OpenDayPeek(button, date, true); };
        button.PreviewKeyDown += (sender, args) =>
        {
            if (args.Key == Key.Apps || (args.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift))
            {
                args.Handled = true;
                OpenDayPeek(button, date, false);
            }
        };
        if (date != selectedDay)
        {
            button.BorderBrush = today ? theme.Accent : theme.Line;
            if (currentMonth && date.DayOfWeek == DayOfWeek.Saturday) button.Background = theme.SaturdayTint;
            if (currentMonth && date.DayOfWeek == DayOfWeek.Sunday) button.Background = theme.SundayTint;
        }
        button.Height = CalendarDayHeight;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.VerticalContentAlignment = VerticalAlignment.Top;
        button.Padding = new Thickness(7, 4, 6, 2);
        button.Margin = new Thickness(1);
        System.Windows.Automation.AutomationProperties.SetName(button, date.ToString("M月d日", Ja) +
            (items == null ? "" : "、" + items.Count + "件"));
        return button;
    }

    private static bool IsDay(Entry entry, DateTime date)
    {
        return entry.Date.HasValue && entry.Date.Value.Date == date.Date;
    }

    private void AddSection(Panel panel, string title, IEnumerable<Entry> items, string empty, Button action = null, Button second = null)
    {
        if (title != null)
        {
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            if (action != null)
            {
                DockPanel.SetDock(action, Dock.Right);
                header.Children.Add(action);
            }
            if (second != null)
            {
                second.Margin = new Thickness(0, 0, 6, 0);
                DockPanel.SetDock(second, Dock.Right);
                header.Children.Add(second);
            }
            header.Children.Add(Label(title, 18, theme.Ink, FontWeights.SemiBold));
            panel.Children.Add(header);
        }
        var rows = new StackPanel();
        foreach (Entry entry in items)
        {
            if (rows.Children.Count > 0)
                rows.Children.Add(new Border { Height = 1, Background = theme.Line, Margin = new Thickness(13, 0, 13, 0) });
            rows.Children.Add(EntryRow(entry));
            // 2.4.1: an event shows its To Dos under it, to check off there.
            var tasks = entry.IsEvent ? TaskRows(entry) : null;
            if (tasks != null) rows.Children.Add(tasks);
        }
        if (rows.Children.Count == 0)
        {
            var hint = Label(empty, 13, theme.Muted);
            hint.Margin = new Thickness(15, 15, 15, 15);
            rows.Children.Add(hint);
        }
        panel.Children.Add(Card(rows, new Thickness(0, 0, 0, 20)));
    }

    private UIElement EntryRow(Entry entry)
    {
        var row = new DockPanel { Margin = new Thickness(12, 6, 8, 6), MinHeight = 46 };
        if (entry.IsEvent)
        {
            // 2.4.0: the event's icon on its own colour.
            var badge = IconBadge(entry, 32, 16);
            row.Children.Add(badge);
        }
        else
        {
            var toggle = Button(Glyph(entry.Done ? "\uE73A" : "\uE739", entry.Done ? theme.Accent : theme.Muted, 17),
                () => Toggle(entry));
            toggle.Width = 32;
            toggle.Padding = new Thickness(0);
            toggle.ToolTip = entry.Done ? "未完了に戻す" : "完了にする";
            System.Windows.Automation.AutomationProperties.SetName(toggle, toggle.ToolTip + " " + entry.Title);
            row.Children.Add(toggle);
            // A To Do shows its icon too when it has one or a colour (2.4.0).
            if (EntryIcons.For(entry) != null || Palette.Find(entry.Color) != null)
            {
                var badge = IconBadge(entry, 26, 13);
                badge.Margin = new Thickness(4, 0, 0, 0);
                if (entry.Done) badge.Opacity = 0.55;
                row.Children.Add(badge);
            }
        }
        var edit = Button(Glyph("\uE70F", theme.Muted, 15), () => Edit(entry, entry.IsEvent, entry.Date));
        edit.ToolTip = "編集";
        System.Windows.Automation.AutomationProperties.SetName(edit, "編集 " + entry.Title);
        DockPanel.SetDock(edit, Dock.Right);
        row.Children.Add(edit);
        if (!entry.IsEvent)
        {
            var badge = PriorityBadge(entry.Priority);
            DockPanel.SetDock(badge, Dock.Right);
            row.Children.Add(badge);
        }
        var words = new StackPanel { Margin = new Thickness(9, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
        var title = Label(entry.Title, 14, entry.Done ? theme.Muted : theme.Ink, FontWeights.SemiBold);
        title.TextWrapping = TextWrapping.Wrap;
        if (entry.Done) title.TextDecorations = TextDecorations.Strikethrough;
        words.Children.Add(title);
        string detail = entry.Date.HasValue ? entry.Date.Value.ToString("M月d日（ddd）", Ja) : "期限なし";
        if (entry.IsEvent) detail += "  " + TimeRange(entry);
        if (entry.IsEvent && entry.Repeat != RepeatKind.None) detail += "  ・" + RepeatKind.Text(entry);
        if (entry.IsEvent && entry.NotInSchedule) detail += "  ・カレンダーだけ";
        // 2.4.1: how many of an event's To Dos are done, and the event a To Do is part of.
        string count = entry.IsEvent ? TaskCount(entry) : "";
        if (count.Length > 0) detail += "  ・" + count;
        var owner = entry.IsEvent ? null : EventOf(entry);
        if (owner != null) detail += "  ・予定：" + (string.IsNullOrEmpty(owner.Time) ? "" : owner.Time + " ") + owner.Title;
        bool overdue = !entry.IsEvent && !entry.Done && entry.Date < DateTime.Today;
        if (overdue) detail += "  ・期限切れ";
        words.Children.Add(Label(detail, 12, overdue ? theme.Warning : theme.Muted));
        if (!string.IsNullOrWhiteSpace(entry.Notes))
        {
            var notes = Label(entry.Notes, 12, theme.Muted);
            notes.TextWrapping = TextWrapping.Wrap;
            notes.MaxHeight = 48;
            words.Children.Add(notes);
        }
        row.Children.Add(words);
        return row;
    }

    private Border PriorityBadge(Priority value)
    {
        var color = value == Priority.High ? theme.HighPriority : value == Priority.Normal ? theme.Ink : theme.Muted;
        var label = Label(PriorityName(value), 11, color, FontWeights.SemiBold);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        System.Windows.Automation.AutomationProperties.SetName(label, "重要度 " + label.Text);
        return new Border
        {
            Child = label, Background = value == Priority.High ? theme.Hover : theme.Card,
            BorderBrush = theme.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
            Padding = new Thickness(7, 3, 7, 3), Margin = new Thickness(5, 0, 3, 0),
            MinWidth = 39, VerticalAlignment = VerticalAlignment.Center
        };
    }

    private void Toggle(Entry entry)
    {
        var updated = entry.Copy();
        updated.Done = !entry.Done;
        Save(entries.Select(item => item.Id == entry.Id ? updated : item).ToList(), this);
    }

    private bool Save(List<Entry> updated, Window owner)
    {
        if (loadError != null)
        {
            MessageBox.Show(owner, "保存データを読み込めなかったため、変更を保存できません。", "Dayledge",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
        try { store.Save(updated); }
        catch (Exception error)
        {
            MessageBox.Show(owner, "変更を保存できませんでした。\n" + error.Message, "Dayledge",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        entries = updated;
        Draw();
        EntriesChanged();
        return true;
    }

    private void Edit(Entry existing, bool isEvent, DateTime? date, string start = null, string end = null)
    {
        var dialog = new Window
        {
            Owner = this, Title = isEvent ? "予定" : "To Do", Width = 444, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false, Background = theme.Canvas, Foreground = theme.Ink, FontFamily = FontFamily
        };
        dialog.SourceInitialized += (sender, args) => theme.ApplyCaption(dialog);
        dialog.Content = EditorContent(dialog, existing, isEvent, date, entry =>
        {
            if (CommitEdit(existing, entry, dialog)) dialog.DialogResult = true;
        }, start, end);
        dialog.ShowDialog();
        editorTasks = null; // Only for the editor that was open.
    }

    private StackPanel EditorContent(Window dialog, Entry existing, bool isEvent, DateTime? date, Action<Entry> accept,
        string start = null, string end = null)
    {
        var body = new StackPanel { Margin = new Thickness(23) };
        var heading = Label((isEvent ? "予定" : "To Do") + (existing == null ? "を追加" : "を編集"), 23, theme.Ink, FontWeights.SemiBold);
        heading.Margin = new Thickness(0, 0, 0, 15);
        body.Children.Add(heading);
        var title = Field(body, "タイトル", existing == null ? "" : existing.Title, 120);
        DateTime? chosenDate = isEvent ? date ?? DateTime.Today : date;
        string chosenTime = existing == null ? start ?? "" : existing.Time ?? "";
        string chosenEnd = existing == null ? end ?? "" : existing.EndTime ?? "";
        Priority chosenPriority = existing == null ? Priority.Normal : existing.Priority;
        bool calendarOnly = existing != null && existing.NotInSchedule;
        // 2.4.0: an icon (by the title unless chosen) and a colour of its own.
        string chosenColor = existing == null ? null : existing.Color;
        string chosenIcon = existing == null ? null : existing.Icon;
        Action showIcon = IconPickerField(body, () => title.Text, chosenIcon, value => chosenIcon = value, () => chosenColor);
        title.TextChanged += (sender, args) => showIcon();
        AddFieldLabel(body, "色");
        ColorChoices(body, "色", chosenColor, true, value => { chosenColor = value; showIcon(); }, new Thickness(-1, 0, 0, 5));
        // 2.4.0: an event can repeat; its hint follows the date.
        int chosenRepeat = existing == null ? RepeatKind.None : existing.Repeat;
        int chosenDays = existing == null ? 0 : existing.RepeatDays;
        Action showRepeat = null;
        // 2.4.1: a To Do can be part of an event of its day; the events follow the date.
        Guid? chosenEvent = existing == null || isEvent ? null : existing.EventId;
        Action showEvents = null;
        DatePickerField(body, chosenDate, !isEvent, value =>
        {
            chosenDate = value;
            if (showRepeat != null) showRepeat();
            if (showEvents != null) showEvents();
        });
        if (isEvent)
        {
            // The end can be set as a time or as a length; each follows the other (2.2.2).
            var endPanel = new StackPanel();
            int? chosenDuration = DurationOf(chosenTime, chosenEnd);
            Action<string> showEnd = null;
            Action<int?> showDuration = null;
            TimePickerField(body, "開始時刻", "終日", chosenTime, value =>
            {
                chosenTime = value;
                endPanel.Visibility = value.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                if (value.Length == 0) return;
                // A new start keeps the length, so the end moves with it.
                if (chosenDuration.HasValue)
                {
                    chosenEnd = EndAfter(value, chosenDuration.Value);
                    showEnd(chosenEnd);
                }
                chosenDuration = DurationOf(value, chosenEnd);
                showDuration(chosenDuration);
            }, () => DateTime.Today.AddHours(9));
            body.Children.Add(endPanel);
            showEnd = TimePickerField(endPanel, "終了時刻（省略可）", "なし", chosenEnd, value =>
            {
                chosenEnd = value;
                chosenDuration = DurationOf(chosenTime, value);
                showDuration(chosenDuration);
            }, () =>
            {
                int minutes;
                return DateTime.Today.AddMinutes(TryMinutes(chosenTime, out minutes) ? Math.Min(minutes + 60, 23 * 60 + 59) : 10 * 60);
            });
            showDuration = DurationPickerField(endPanel, chosenDuration, value =>
            {
                chosenEnd = value.HasValue ? EndAfter(chosenTime, value.Value) : "";
                showEnd(chosenEnd);
                chosenDuration = DurationOf(chosenTime, chosenEnd);
                showDuration(chosenDuration);
            });
            endPanel.Visibility = chosenTime.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            ChoiceField(body, "スケジュール", new[] { "スケジュールにも入れる", "カレンダーだけ" }, calendarOnly ? 1 : 0,
                value => calendarOnly = value == 1);
            showRepeat = RepeatField(body, chosenRepeat, chosenDays, () => chosenDate, (kind, days) => { chosenRepeat = kind; chosenDays = days; });
            TaskListField(body, existing);
        }
        else
        {
            editorTasks = null;
            PriorityField(body, chosenPriority, value => chosenPriority = value);
            showEvents = EventPickerField(body, () => chosenDate, chosenEvent, value => chosenEvent = value);
        }
        var notes = Field(body, "メモ（省略可）", existing == null ? "" : existing.Notes, 2000);
        notes.AcceptsReturn = true;
        notes.TextWrapping = TextWrapping.Wrap;
        notes.Height = 62;
        notes.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        notes.Resources.Add(typeof(ScrollBar), scrollbarStyle);
        var error = Label("", 12, theme.Warning);
        error.TextWrapping = TextWrapping.Wrap;
        error.Margin = new Thickness(0, 4, 0, 10);
        error.Visibility = Visibility.Collapsed;
        body.Children.Add(error);
        title.TextChanged += (sender, args) => error.Visibility = Visibility.Collapsed;
        var footer = new DockPanel { LastChildFill = false };
        body.Children.Add(footer);
        if (existing != null)
        {
            var remove = Button("削除", () =>
            {
                if (CommitDelete(existing, dialog)) dialog.DialogResult = true;
            });
            footer.Children.Add(remove);
        }
        var save = Button("保存", () =>
        {
            if (string.IsNullOrWhiteSpace(title.Text))
            {
                error.Text = "タイトルを入力してください。";
                error.Visibility = Visibility.Visible;
                title.Focus();
                return;
            }
            string endValue = isEvent && chosenTime.Length > 0 ? chosenEnd : "";
            int startMinutes, endMinutes;
            if (endValue.Length > 0 && TryMinutes(chosenTime, out startMinutes) && TryMinutes(endValue, out endMinutes)
                && endMinutes <= startMinutes)
            {
                error.Text = "終了時刻は、開始時刻より後にしてください。";
                error.Visibility = Visibility.Visible;
                return;
            }
            if (isEvent && chosenRepeat == RepeatKind.Days && (chosenDays & RepeatKind.AllDays) == 0)
            {
                error.Text = "繰り返す曜日を選んでください。";
                error.Visibility = Visibility.Visible;
                return;
            }
            accept(new Entry
            {
                Id = existing == null ? Guid.NewGuid() : existing.Id, Title = title.Text.Trim(),
                Date = chosenDate, Time = isEvent ? chosenTime : "", EndTime = endValue.Length > 0 ? endValue : null, NotInSchedule = isEvent && calendarOnly, Notes = notes.Text.Trim(),
                IsEvent = isEvent, Done = existing != null && existing.Done,
                Priority = isEvent ? Priority.Normal : chosenPriority, Color = chosenColor, Icon = chosenIcon,
                Repeat = isEvent ? chosenRepeat : RepeatKind.None,
                RepeatDays = isEvent && chosenRepeat == RepeatKind.Days ? chosenDays & RepeatKind.AllDays : 0,
                RepeatEnd = existing == null || !isEvent || chosenRepeat == RepeatKind.None ? null : existing.RepeatEnd,
                Skip = existing == null || !isEvent || chosenRepeat == RepeatKind.None || existing.Skip == null ? null : new List<string>(existing.Skip),
                Routine = existing == null ? null : existing.Routine,
                EventId = isEvent ? null : chosenEvent
            });
        }, primary: true);
        save.IsDefault = true;
        DockPanel.SetDock(save, Dock.Right);
        footer.Children.Add(save);
        var cancel = Button("キャンセル", () => dialog.DialogResult = false);
        cancel.IsCancel = true;
        cancel.Margin = new Thickness(0, 0, 6, 0);
        DockPanel.SetDock(cancel, Dock.Right);
        footer.Children.Add(cancel);
        dialog.Loaded += (sender, args) => { title.Focus(); title.SelectAll(); };
        return body;
    }

    private void ChoiceField(Panel panel, string caption, string[] options, int selected, Action<int> change)
    {
        AddFieldLabel(panel, caption);
        var row = new UniformGrid { Columns = options.Length, Margin = new Thickness(0, 0, -6, 9) };
        var buttons = new List<Button>();
        Action<int> choose = value =>
        {
            for (int index = 0; index < buttons.Count; index++)
            {
                bool active = index == value;
                buttons[index].Background = active ? theme.Tint : theme.Card;
                buttons[index].BorderBrush = active ? theme.Accent : theme.Line;
                System.Windows.Automation.AutomationProperties.SetName(buttons[index],
                    caption + " " + options[index] + (active ? "（選択中）" : ""));
            }
            change(value);
        };
        for (int index = 0; index < options.Length; index++)
        {
            int value = index;
            var button = Button(options[index], () => choose(value), card: true);
            button.Margin = new Thickness(0, 0, 6, 0);
            buttons.Add(button);
            row.Children.Add(button);
        }
        panel.Children.Add(row);
        choose(selected);
    }

    private void PriorityField(Panel panel, Priority selected, Action<Priority> change)
    {
        AddFieldLabel(panel, "重要度");
        var row = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, -6, 9) };
        var buttons = new Dictionary<Priority, Button>();
        Action<Priority> choose = value =>
        {
            foreach (var choice in buttons)
            {
                bool active = choice.Key == value;
                choice.Value.Background = active ? theme.Tint : theme.Card;
                choice.Value.BorderBrush = active ? theme.Accent : theme.Line;
                System.Windows.Automation.AutomationProperties.SetName(choice.Value,
                    "重要度 " + PriorityName(choice.Key) + (active ? "（選択中）" : ""));
            }
            change(value);
        };
        foreach (Priority value in Priorities)
        {
            var button = Button(PriorityName(value), () => choose(value), card: true);
            button.Margin = new Thickness(0, 0, 6, 0);
            buttons.Add(value, button);
            row.Children.Add(button);
        }
        panel.Children.Add(row);
        choose(selected);
    }

    private void DatePickerField(Panel panel, DateTime? date, bool optional, Action<DateTime?> change)
    {
        string caption = optional ? "期限" : "日付";
        AddFieldLabel(panel, caption);
        var options = new StackPanel { Width = 306, Margin = new Thickness(12) };
        Button initialFocus = null;
        var popup = new Popup();
        Action<DateTime, bool> redraw = null;
        Button anchor = Button(null, () =>
        {
            redraw(FirstOfMonth(date ?? DateTime.Today), false);
            popup.IsOpen = true;
        }, card: true);
        anchor.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        anchor.Margin = new Thickness(0, 0, 0, 9);
        Action showValue = () => SetPickerValue(anchor, caption, "\uE787",
            date.HasValue ? date.Value.ToString("yyyy年M月d日（ddd）", Ja) : "期限なし");
        showValue();
        Action<DateTime?> commit = value =>
        {
            date = value;
            change(value);
            showValue();
            ClosePicker(popup, anchor);
        };
        redraw = (visible, choosingMonth) =>
        {
            initialFocus = DrawDateOptions(options, visible, date, choosingMonth, optional, redraw, commit);
            if (popup.IsOpen) initialFocus.Focus();
        };
        panel.Children.Add(anchor);
        ConfigurePicker(panel, popup, anchor, options);
        popup.Opened += (sender, args) => initialFocus.Focus();
    }

    private Button DrawDateOptions(Panel options, DateTime visible, DateTime? selected, bool choosingMonth,
        bool optional, Action<DateTime, bool> browse, Action<DateTime?> select)
    {
        options.Children.Clear();
        var toolbar = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var arrows = new StackPanel { Orientation = Orientation.Horizontal };
        int step = choosingMonth ? 12 : 1;
        string unit = choosingMonth ? "年" : "月";
        var previous = CalendarButton("‹", "前の" + unit, () => browse(visible.AddMonths(-step), choosingMonth));
        previous.IsEnabled = choosingMonth ? visible.Year > 1 : visible > DateTime.MinValue;
        var next = CalendarButton("›", "次の" + unit, () => browse(visible.AddMonths(step), choosingMonth));
        next.IsEnabled = choosingMonth ? visible.Year < 9999 : visible < new DateTime(9999, 12, 1);
        arrows.Children.Add(previous);
        arrows.Children.Add(next);
        DockPanel.SetDock(arrows, Dock.Right);
        toolbar.Children.Add(arrows);
        var heading = Button(visible.ToString(choosingMonth ? "yyyy年" : "yyyy年 M月", Ja) + "  ▾",
            () => browse(visible, !choosingMonth));
        heading.ToolTip = choosingMonth ? "日付の選択に戻る" : "月を選択";
        heading.HorizontalContentAlignment = HorizontalAlignment.Left;
        toolbar.Children.Add(heading);
        options.Children.Add(toolbar);

        var grid = new UniformGrid { Columns = choosingMonth ? 3 : 7 };
        KeyboardNavigation.SetTabNavigation(grid, KeyboardNavigationMode.Once);
        KeyboardNavigation.SetDirectionalNavigation(grid, KeyboardNavigationMode.Contained);
        Button focus = null;
        if (choosingMonth)
        {
            for (int monthNumber = 1; monthNumber <= 12; monthNumber++)
            {
                var month = new DateTime(visible.Year, monthNumber, 1);
                var button = Button(month.ToString("M月", Ja), () => browse(month, false), selected: month == visible);
                button.Margin = new Thickness(1);
                grid.Children.Add(button);
                if (month == visible) focus = button;
            }
        }
        else
        {
            options.Children.Add(WeekdayHeaders());
            DateTime today = DateTime.Today;
            foreach (DateTime? day in CalendarDays(visible))
            {
                if (!day.HasValue)
                {
                    grid.Children.Add(new Border());
                    continue;
                }
                DateTime date = day.Value;
                bool currentMonth = date.Month == visible.Month;
                var label = Label(date.Day.ToString(Ja), 13,
                    WeekendInk(date.DayOfWeek, date == today ? theme.Accent : currentMonth ? theme.Ink : theme.Muted),
                    date == today ? FontWeights.Bold : FontWeights.Normal);
                var button = Button(label, () => select(date), selected: selected == date);
                button.Margin = new Thickness(1);
                button.Padding = new Thickness(1, 4, 1, 4);
                System.Windows.Automation.AutomationProperties.SetName(button, date.ToString("yyyy年M月d日（ddd）", Ja));
                grid.Children.Add(button);
                if ((selected ?? today) == date || (focus == null && currentMonth)) focus = button;
            }
        }
        options.Children.Add(grid);

        var shortcuts = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        shortcuts.Children.Add(Button("今日", () => select(DateTime.Today), card: true));
        var tomorrow = Button("明日", () => select(DateTime.Today.AddDays(1)), card: true);
        tomorrow.IsEnabled = DateTime.Today < DateTime.MaxValue.Date;
        tomorrow.Margin = new Thickness(5, 0, 0, 0);
        shortcuts.Children.Add(tomorrow);
        if (optional)
        {
            var clear = Button("期限なし", () => select(null));
            clear.Margin = new Thickness(5, 0, 0, 0);
            shortcuts.Children.Add(clear);
        }
        options.Children.Add(shortcuts);
        return focus ?? heading;
    }

    /// <summary>Adds a time field. The returned action shows another value without reporting it as a change.</summary>
    private Action<string> TimePickerField(Panel panel, string caption, string emptyCaption, string time, Action<string> change,
        Func<DateTime> suggested, Func<string> blank = null)
    {
        AddFieldLabel(panel, caption);
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };
        var options = new StackPanel { Width = 246, Margin = new Thickness(12) };
        var popup = new Popup();
        var columns = new UniformGrid { Columns = 2 };
        var itemStyle = TimeOptionStyle();
        var hours = TimeOptions(columns, "時", 24, itemStyle);
        var minutes = TimeOptions(columns, "分", 60, itemStyle);
        options.Children.Add(columns);
        DateTime lastTime;
        if (!DateTime.TryParseExact(time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out lastTime))
            lastTime = suggested();
        var anchor = Button(null, () =>
        {
            if (time.Length == 0) lastTime = suggested();
            hours.SelectedIndex = lastTime.Hour;
            minutes.SelectedIndex = lastTime.Minute;
            popup.IsOpen = true;
        }, card: true);
        anchor.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Button allDay = null;
        Action showValue = () =>
        {
            // 2.4.0: without a time, blank() can say why (such as days that differ), and then the empty choice is not marked.
            string reason = time.Length == 0 && blank != null ? blank() : null;
            bool isAllDay = time.Length == 0 && reason == null;
            SetPickerValue(anchor, caption, "\uE823", reason ?? (isAllDay ? "時刻を選択" : time));
            allDay.Background = isAllDay ? theme.Tint : theme.Card;
            allDay.BorderBrush = isAllDay ? theme.Accent : theme.Line;
            System.Windows.Automation.AutomationProperties.SetName(allDay, caption + " " + emptyCaption + (isAllDay ? "（選択中）" : ""));
        };
        allDay = Button(emptyCaption, () =>
        {
            time = "";
            change(time);
            showValue();
        }, card: true);
        allDay.Margin = new Thickness(7, 0, 0, 0);
        allDay.MinWidth = 64;
        DockPanel.SetDock(allDay, Dock.Right);
        row.Children.Add(allDay);
        row.Children.Add(anchor);
        panel.Children.Add(row);
        showValue();
        var minuteShortcuts = new UniformGrid { Columns = 4, Margin = new Thickness(0, 7, 0, 0) };
        foreach (int minute in new[] { 0, 15, 30, 45 })
        {
            var shortcut = Button(minute.ToString("00", CultureInfo.InvariantCulture) + "分", () =>
            {
                minutes.SelectedIndex = minute;
                minutes.ScrollIntoView(minutes.SelectedItem);
            });
            shortcut.Padding = new Thickness(2, 5, 2, 5);
            shortcut.Margin = new Thickness(2, 0, 2, 0);
            minuteShortcuts.Children.Add(shortcut);
        }
        options.Children.Add(minuteShortcuts);
        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(3, 8, 3, 0) };
        Action choose = () =>
        {
            if (hours.SelectedIndex < 0 || minutes.SelectedIndex < 0) return;
            lastTime = DateTime.Today.AddHours(hours.SelectedIndex).AddMinutes(minutes.SelectedIndex);
            time = lastTime.ToString("HH:mm", CultureInfo.InvariantCulture);
            change(time);
            showValue();
            ClosePicker(popup, anchor);
        };
        var apply = Button("決定", choose, primary: true);
        DockPanel.SetDock(apply, Dock.Right);
        footer.Children.Add(apply);
        var cancel = Button("キャンセル", () => ClosePicker(popup, anchor));
        cancel.Margin = new Thickness(0, 0, 5, 0);
        DockPanel.SetDock(cancel, Dock.Right);
        footer.Children.Add(cancel);
        options.Children.Add(footer);
        ConfigurePicker(panel, popup, anchor, options);
        popup.Opened += (sender, args) =>
        {
            options.UpdateLayout();
            hours.ScrollIntoView(hours.SelectedItem);
            minutes.ScrollIntoView(minutes.SelectedItem);
            options.UpdateLayout();
            var selectedHour = hours.ItemContainerGenerator.ContainerFromIndex(hours.SelectedIndex) as ListBoxItem;
            if (selectedHour != null) selectedHour.Focus();
            else hours.Focus();
        };
        options.PreviewKeyDown += (sender, args) =>
        {
            if (args.Key != Key.Enter || !(args.OriginalSource is ListBox || args.OriginalSource is ListBoxItem)) return;
            args.Handled = true;
            choose();
        };
        return value =>
        {
            time = value ?? "";
            DateTime parsed;
            if (DateTime.TryParseExact(time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed)) lastTime = parsed;
            showValue();
        };
    }

    internal const int MaxDuration = 23 * 60 + 55;

    /// <summary>Text for a length of time, such as 「1時間30分」.</summary>
    internal static string DurationText(int minutes)
    {
        if (minutes < 60) return minutes + "分";
        return minutes / 60 + "時間" + (minutes % 60 > 0 ? minutes % 60 + "分" : "");
    }

    /// <summary>
    /// Adds a field for how long an event lasts (2.2.2). Null means no end time.
    /// The returned action shows another value without reporting it as a change.
    /// </summary>
    private Action<int?> DurationPickerField(Panel panel, int? duration, Action<int?> change)
    {
        const string caption = "所要時間";
        AddFieldLabel(panel, caption);
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };
        var options = new StackPanel { Width = 246, Margin = new Thickness(12) };
        var popup = new Popup();
        var columns = new UniformGrid { Columns = 2 };
        var itemStyle = TimeOptionStyle();
        var hours = TimeOptions(columns, "時間", Enumerable.Range(0, 24).Select(value => value.ToString(CultureInfo.InvariantCulture)).ToArray(), itemStyle);
        var minutes = TimeOptions(columns, "分", Enumerable.Range(0, 12).Select(value => (value * 5).ToString("00", CultureInfo.InvariantCulture)).ToArray(), itemStyle);
        options.Children.Add(columns);
        Button none = null;
        var anchor = Button(null, () =>
        {
            int shown = duration ?? 60;
            hours.SelectedIndex = shown / 60;
            minutes.SelectedIndex = shown % 60 / 5;
            popup.IsOpen = true;
        }, card: true);
        anchor.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Action showValue = () =>
        {
            SetPickerValue(anchor, caption, "", duration.HasValue ? DurationText(duration.Value) : "時間を選択");
            none.Background = duration.HasValue ? theme.Card : theme.Tint;
            none.BorderBrush = duration.HasValue ? theme.Line : theme.Accent;
            System.Windows.Automation.AutomationProperties.SetName(none, caption + " なし" + (duration.HasValue ? "" : "（選択中）"));
        };
        none = Button("なし", () =>
        {
            duration = null;
            change(null);
            showValue();
        }, card: true);
        none.Margin = new Thickness(7, 0, 0, 0);
        none.MinWidth = 64;
        DockPanel.SetDock(none, Dock.Right);
        row.Children.Add(none);
        row.Children.Add(anchor);
        panel.Children.Add(row);
        showValue();
        Action<int> pick = value =>
        {
            duration = value;
            change(value);
            showValue();
            ClosePicker(popup, anchor);
        };
        var shortcuts = new UniformGrid { Columns = 4, Margin = new Thickness(0, 7, 0, 0) };
        foreach (int length in new[] { 15, 30, 60, 90 })
        {
            var shortcut = Button(DurationText(length), () => pick(length));
            shortcut.Padding = new Thickness(2, 5, 2, 5);
            shortcut.Margin = new Thickness(2, 0, 2, 0);
            System.Windows.Automation.AutomationProperties.SetName(shortcut, caption + " " + DurationText(length));
            shortcuts.Children.Add(shortcut);
        }
        options.Children.Add(shortcuts);
        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(3, 8, 3, 0) };
        Action choose = () =>
        {
            if (hours.SelectedIndex < 0 || minutes.SelectedIndex < 0) return;
            int value = hours.SelectedIndex * 60 + minutes.SelectedIndex * 5;
            if (value == 0) return; // An event needs some length.
            pick(value);
        };
        var apply = Button("決定", choose, primary: true);
        DockPanel.SetDock(apply, Dock.Right);
        footer.Children.Add(apply);
        var cancel = Button("キャンセル", () => ClosePicker(popup, anchor));
        cancel.Margin = new Thickness(0, 0, 5, 0);
        DockPanel.SetDock(cancel, Dock.Right);
        footer.Children.Add(cancel);
        options.Children.Add(footer);
        ConfigurePicker(panel, popup, anchor, options);
        popup.Opened += (sender, args) =>
        {
            options.UpdateLayout();
            hours.ScrollIntoView(hours.SelectedItem);
            minutes.ScrollIntoView(minutes.SelectedItem);
            options.UpdateLayout();
            var selectedHour = hours.ItemContainerGenerator.ContainerFromIndex(hours.SelectedIndex) as ListBoxItem;
            if (selectedHour != null) selectedHour.Focus();
            else hours.Focus();
        };
        options.PreviewKeyDown += (sender, args) =>
        {
            if (args.Key != Key.Enter || !(args.OriginalSource is ListBox || args.OriginalSource is ListBoxItem)) return;
            args.Handled = true;
            choose();
        };
        return value =>
        {
            duration = value;
            showValue();
        };
    }

    private ListBox TimeOptions(Panel columns, string caption, int count, Style itemStyle)
    {
        return TimeOptions(columns, caption, Enumerable.Range(0, count).Select(value => value.ToString("00", CultureInfo.InvariantCulture)).ToArray(), itemStyle);
    }

    private ListBox TimeOptions(Panel columns, string caption, string[] items, Style itemStyle)
    {
        var column = new StackPanel { Margin = new Thickness(3, 0, 3, 0) };
        var label = AddFieldLabel(column, caption);
        label.Margin = new Thickness(4, 0, 0, 4);
        var list = new ListBox
        {
            Height = 196, Background = theme.Canvas, Foreground = theme.Ink, BorderBrush = theme.Line,
            FontSize = 14, ItemContainerStyle = itemStyle,
            ItemsSource = items
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(list, false);
        list.Resources.Add(typeof(ScrollBar), scrollbarStyle);
        System.Windows.Automation.AutomationProperties.SetLabeledBy(list, label);
        column.Children.Add(list);
        columns.Children.Add(column);
        return list;
    }

    private Style TimeOptionStyle()
    {
        var style = (Style)System.Windows.Markup.XamlReader.Parse(@"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ListBoxItem'>
  <Setter Property='Template'>
    <Setter.Value>
      <ControlTemplate TargetType='ListBoxItem'>
        <Border Name='Item' Background='Transparent' BorderBrush='Transparent' BorderThickness='1' CornerRadius='4' Margin='3,1' Padding='6,3'>
          <ContentPresenter HorizontalAlignment='Center'/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'>
            <Setter TargetName='Item' Property='Background' Value='{DynamicResource TimeOptionHover}'/>
          </Trigger>
          <Trigger Property='IsSelected' Value='True'>
            <Setter TargetName='Item' Property='Background' Value='{DynamicResource TimeOptionSelected}'/>
            <Setter TargetName='Item' Property='BorderBrush' Value='{DynamicResource TimeOptionAccent}'/>
          </Trigger>
          <Trigger Property='IsKeyboardFocused' Value='True'>
            <Setter TargetName='Item' Property='BorderBrush' Value='{DynamicResource TimeOptionAccent}'/>
          </Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>");
        style.Resources.Add("TimeOptionHover", theme.Hover);
        style.Resources.Add("TimeOptionSelected", theme.Tint);
        style.Resources.Add("TimeOptionAccent", theme.Accent);
        return style;
    }

    private void SetPickerValue(Button anchor, string caption, string glyph, string value)
    {
        var row = new DockPanel();
        var icon = Glyph(glyph, theme.Accent, 15);
        icon.Margin = new Thickness(0, 0, 9, 0);
        row.Children.Add(icon);
        var arrow = Glyph("\uE70D", theme.Muted, 11);
        DockPanel.SetDock(arrow, Dock.Right);
        row.Children.Add(arrow);
        row.Children.Add(Label(value, 14, theme.Ink));
        anchor.Content = row;
        System.Windows.Automation.AutomationProperties.SetName(anchor, caption + " " + value);
    }

    private void ConfigurePicker(Panel panel, Popup popup, Button anchor, Panel options)
    {
        popup.PlacementTarget = anchor;
        popup.Placement = PlacementMode.Bottom;
        popup.VerticalOffset = 4;
        popup.StaysOpen = false;
        popup.AllowsTransparency = true;
        var frame = Card(options, new Thickness(0));
        frame.BorderBrush = theme.Muted;
        KeyboardNavigation.SetTabNavigation(frame, KeyboardNavigationMode.Cycle);
        frame.PreviewKeyDown += (sender, args) =>
        {
            if (args.Key != Key.Escape) return;
            args.Handled = true;
            ClosePicker(popup, anchor);
        };
        popup.Child = frame;
        panel.Children.Add(popup);
    }

    private static void ClosePicker(Popup popup, Button anchor)
    {
        popup.IsOpen = false;
        anchor.Focus();
    }

    private TextBlock AddFieldLabel(Panel panel, string caption)
    {
        var label = Label(caption, 13, theme.Ink, FontWeights.SemiBold);
        label.Margin = new Thickness(0, 0, 0, 4);
        panel.Children.Add(label);
        return label;
    }

    private TextBox Field(Panel panel, string caption, string value, int maxLength)
    {
        var label = AddFieldLabel(panel, caption);
        var box = new TextBox
        {
            Text = value, MaxLength = maxLength, Foreground = theme.Ink, Background = theme.Card,
            BorderBrush = theme.Line, CaretBrush = theme.Ink, SelectionBrush = theme.Accent,
            Padding = new Thickness(8, 6, 8, 5), FontSize = 14, Margin = new Thickness(0, 0, 0, 9)
        };
        System.Windows.Automation.AutomationProperties.SetLabeledBy(box, label);
        panel.Children.Add(box);
        return box;
    }

    private Border Card(UIElement child, Thickness margin)
    {
        return new Border { Background = theme.Card, BorderBrush = theme.Line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(theme.CardCorner), Margin = margin, Child = child };
    }

    private Style ScrollbarStyle()
    {
        var style = (Style)System.Windows.Markup.XamlReader.Parse(@"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ScrollBar'>
  <Style.Resources>
    <Style TargetType='RepeatButton'>
      <Setter Property='Focusable' Value='False'/>
      <Setter Property='Template'>
        <Setter.Value><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></Setter.Value>
      </Setter>
    </Style>
  </Style.Resources>
  <Setter Property='Width' Value='12'/>
  <Setter Property='Template'>
    <Setter.Value>
      <ControlTemplate TargetType='ScrollBar'>
        <Border Background='{TemplateBinding Background}'>
          <Track Name='PART_Track' Orientation='Vertical' IsDirectionReversed='True'>
            <Track.DecreaseRepeatButton><RepeatButton Command='ScrollBar.PageUpCommand'/></Track.DecreaseRepeatButton>
            <Track.Thumb>
              <Thumb MinHeight='18'>
                <Thumb.Template>
                  <ControlTemplate TargetType='Thumb'>
                    <Border Background='{DynamicResource DayledgeScrollbarThumb}' CornerRadius='3' Margin='3,1'/>
                  </ControlTemplate>
                </Thumb.Template>
              </Thumb>
            </Track.Thumb>
            <Track.IncreaseRepeatButton><RepeatButton Command='ScrollBar.PageDownCommand'/></Track.IncreaseRepeatButton>
          </Track>
        </Border>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>");
        style.Resources.Add("DayledgeScrollbarThumb", theme.Muted);
        style.Setters.Add(new Setter(Control.BackgroundProperty, theme.Canvas));
        return style;
    }

    private Button Button(object caption, Action action, bool primary = false, bool selected = false, bool card = false)
    {
        Brush background = primary ? theme.Accent : selected ? theme.Tint : card ? theme.Card : Brushes.Transparent;
        Brush border = primary || selected ? theme.Accent : card ? theme.Line : Brushes.Transparent;
        Brush foreground = primary ? theme.AccentInk : theme.Ink;
        var button = new Button
        {
            Content = caption, Background = background, BorderBrush = border, Foreground = foreground,
            Padding = new Thickness(11, 6, 11, 6), MinHeight = 34, FontSize = 13,
            FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal
        };
        var frame = new FrameworkElementFactory(typeof(Border), "Frame");
        frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(theme.ButtonCorner));
        frame.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        frame.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        frame.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.MarginProperty, new TemplateBindingExtension(Control.PaddingProperty));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, new TemplateBindingExtension(Control.VerticalContentAlignmentProperty));
        frame.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = frame };
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        if (!primary) hover.Setters.Add(new Setter(Border.BackgroundProperty, theme.Hover, "Frame"));
        hover.Setters.Add(new Setter(Border.BorderBrushProperty, primary ? theme.Ink : theme.Accent, "Frame"));
        template.Triggers.Add(hover);
        var focus = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
        focus.Setters.Add(new Setter(Border.BorderBrushProperty, primary ? theme.Ink : theme.Accent, "Frame"));
        focus.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(2), "Frame"));
        template.Triggers.Add(focus);
        var disabled = new Trigger { Property = IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(OpacityProperty, 0.45));
        template.Triggers.Add(disabled);
        button.Template = template;
        button.Click += (sender, args) => action();
        return button;
    }

    private static TextBlock Label(string text, double size, Brush color, FontWeight weight = default(FontWeight))
    {
        return new TextBlock { Text = text, FontSize = size, Foreground = color, FontWeight = weight,
            VerticalAlignment = VerticalAlignment.Center };
    }

    private static TextBlock Glyph(string glyph, Brush color, double size)
    {
        return new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = size,
            Foreground = color, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center };
    }
}
