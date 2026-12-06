using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

/// <summary>
/// The update tour (2.3.1): the first time Dayledge opens after an update, a few pages, inside the main window,
/// show only what changed since the version this PC ran before. It is not shown after a new install, where the setup guide opens.
/// To add the changes of a new version, add its pages at the end of <see cref="Changes"/>.
/// </summary>
internal sealed partial class Dayledge
{
    /// <summary>One page of the tour.</summary>
    private sealed class Change
    {
        public string Version, Glyph, Title, Text;
        public Func<Dayledge, FrameworkElement> Picture;
    }

    /// <summary>What changed in each version, oldest first, in the order the pages are shown. Only changes a user can see belong here.</summary>
    private static readonly Change[] Changes =
    {
        new Change
        {
            Version = "2.3.1", Glyph = "\uE740", Title = "画面の左に、空いている幅で開きます",
            Text = "起動すると、Dayledge は画面の左端に、タスクバーを除いた高さいっぱいで開きます。"
                + "幅は右側にあるほかのアプリのウィンドウの手前まで広がるので、並べたまま使えます。",
            Picture = window => window.PlacementPicture()
        },
        new Change
        {
            Version = "2.3.1", Glyph = "\uE946", Title = "アップデートの内容をお知らせします",
            Text = "アップデートのあと最初に開いたときに、そのバージョンで変わったところだけをこのように紹介します。"
                + "\nあとから左の「設定」の「Dayledge について」で、もう一度見られます。"
        },
        // 2.4.0 (a large update).
        new Change
        {
            Version = "2.4.0", Glyph = "\uE787", Title = "カレンダーが大きくなり、右クリックでその日の予定が見られます",
            Text = "カレンダーの 1 日の欄を縦に広げ、1 日に 3 件まで、色とアイコンつきで表示します。"
                + "\n日付を右クリックすると、その日の予定と To Do がその場で開きます。そこから予定の編集や追加、スケジュールへの移動もできます。"
                + "\n日付をダブルクリックすると、その日のスケジュールが開きます。",
            Picture = window => window.SampleRows("右クリックで表示する例", window.SampleEntries())
        },
        new Change
        {
            Version = "2.4.0", Glyph = "\uE8EE", Title = "予定をくり返せます",
            Text = "予定の編集画面の「繰り返し」で、毎日・毎週・毎月・曜日を選ぶ（平日だけ、月・水・金など）から選べます。"
                + "\nくり返す予定を変えたり削除したりするときは、「この予定だけ」「これ以降の予定」「すべての予定」から選べます。",
            Picture = window => window.RepeatPicture()
        },
        new Change
        {
            Version = "2.4.0", Glyph = "\uED39", Title = "起きる時刻と寝る時刻を、曜日ごとに決められます",
            Text = "「設定」の「起きる・寝る時刻」で、曜日ごとに何時に起きて何時に寝るかを設定できます。"
                + "スケジュールに「起きる」「寝る」の印と、寝ている時間の色で表示します。印を押すと、その日だけ変えることもできます。"
        },
        new Change
        {
            Version = "2.4.0", Glyph = "\uE790", Title = "予定や To Do に色をつけられます",
            Text = "予定や To Do を編集するときに、赤・オレンジ・黄・黄緑・緑・水色・青・紫・ピンク・茶の 10 色から選べます。"
                + "色はスケジュール、カレンダー、今日の画面、タスクバーの一覧に出ます。色を選ばない予定は、テーマカラーになります。",
            Picture = window => window.ColorPicture()
        },
        new Change
        {
            Version = "2.4.0", Glyph = "\uE76E", Title = "予定の名前に合わせて、アイコンが自動でつきます",
            Text = "「宿題」「パソコン」「ゲーム」「ランチ」「歯医者」など、たくさんの言葉から、勉強・パソコン・ゲーム・食事・病院・ペット・天気など約 80 種類のアイコンを自動で選びます。アイコンは名前つきの一覧から選べます。"
                + "\n合わないときは、編集画面の「アイコン」から手で選んだり、なしにしたりできます。",
            Picture = window => window.SampleRows("自動でついたアイコンの例", window.SampleEntries().Skip(1).ToArray())
        },
        new Change
        {
            Version = "2.4.0", Glyph = "\uE713", Title = "テーマカラーを選べます",
            Text = "アプリ全体の色を 10 色から選べます。下の色を押すと、すぐにその色になります。あとから左の「設定」の「見た目」でも変えられます。",
            Picture = window => window.ThemePicture()
        },
        new Change
        {
            Version = "2.4.0", Glyph = "\uE823", Title = "タスクバーの表示を、もっと細かく選べます",
            Text = "「設定」の「タスクバーの表示」に、次のものを加えました。"
                + "\n・今の予定だけ（そのあとの予定は出さない）、今の予定と次の予定だけ"
                + "\n・同時に 2 つ以上の予定があるとき：すべて、あとから始まった予定だけ、先に始まった予定だけ、1 行にまとめる"
                + "\n・表示できるもの：時計、色の印、終日の予定、メモ"
                + "\n・予定のアイコンを表示するかどうか"
                + "\n・文字の大きさ、太字、切り替える間隔（3〜20 秒）"
        },
        // 2.4.1.
        new Change
        {
            Version = "2.4.1", Glyph = "\uE73A", Title = "予定の中に、やること（To Do）を作れます",
            Text = "予定の編集画面の「やること（To Do）」に書くと、その予定の日の To Do になります。今日の画面では予定の下に並び、その場でチェックできます。"
                + "予定の一覧やスケジュールには「To Do 1/3」のように、終わった数が出ます。"
                + "\n反対に、To Do の編集画面の「予定」で、その日の予定に割り振ることもできます。"
        },
        new Change
        {
            Version = "2.4.1", Glyph = "\uED39", Title = "起きる・寝る時刻は、スケジュールの専用の印になりました",
            Text = "起きる時刻と寝る時刻は、ふつうの予定ではなく、スケジュールの右側の印と、寝ている時間の色で表示します。予定の一覧やカレンダーには出ません。"
                + "\n印を押すと、その日だけ、または毎週の時刻を変えられます。時刻はこのパソコンの設定に保存します（Google 連携では同期しません）。"
        },
        // 2.4.2.
        new Change
        {
            Version = "2.4.2", Glyph = "", Title = "タスクバーの表示は、はじめは左側に出ます",
            Text = "タスクバーの今日の予定は、左側の空いている所に出るようになりました。"
                + "\n左側・右側を選んだことがあるときは、そのままです。「設定」の「タスクバーの表示」の「表示する位置」で、いつでも変えられます。"
        },
        new Change
        {
            Version = "2.4.2", Glyph = "", Title = "見た目を細かく変えられます",
            Text = "「設定」の「見た目」で、テーマカラーのほかに次のものを選べるようになりました。"
                + "\n・明るさ（Windows に合わせる・ライト・ダーク）"
                + "\n・背景の色（グレー・テーマカラーで色づける）"
                + "\n・画面の大きさ（小さめ・標準・大きめ・とても大きく）"
                + "\n・文字の書体（標準・メイリオ・UD ゴシック・明朝）"
                + "\n・角の形（標準・丸く・四角）"
                + "\n・土曜日・日曜日の色（色をつける・つけない）"
        }
    };

    /// <summary>A few made-up events and To Dos for the pictures of the tour; they are never saved.</summary>
    private Entry[] SampleEntries()
    {
        var today = DateTime.Today;
        return new[]
        {
            new Entry { Title = "数学の宿題", IsEvent = true, Date = today, Time = "17:00", EndTime = "18:00", Color = "green" },
            new Entry { Title = "パソコンのバックアップ", IsEvent = true, Date = today, Time = "19:00", EndTime = "19:30", Color = "teal" },
            new Entry { Title = "ゲームのイベント周回", IsEvent = true, Date = today, Time = "21:00", EndTime = "22:00", Color = "purple" },
            new Entry { Title = "友達とランチ", IsEvent = true, Date = today, Time = "12:00", EndTime = "13:00", Color = "orange" },
            new Entry { Title = "歯医者の予約", IsEvent = false, Date = today, Color = "red" }
        };
    }

    private FrameworkElement SampleRows(string caption, Entry[] items)
    {
        var rows = new StackPanel { Margin = new Thickness(14, 10, 14, 10) };
        foreach (var item in items)
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var badge = IconBadge(item, 30, 15);
            badge.Margin = new Thickness(0, 0, 10, 0);
            row.Children.Add(badge);
            var words = new StackPanel();
            words.Children.Add(Label(item.Title, 13, theme.Ink, FontWeights.SemiBold));
            var icon = EntryIcons.For(item);
            words.Children.Add(Label((item.IsEvent ? TimeRange(item) + RepeatNote(item) : "To Do") + (icon == null ? "" : "・アイコン：" + icon.Name), 11, theme.Muted));
            row.Children.Add(words);
            rows.Children.Add(row);
        }
        var picture = new StackPanel();
        picture.Children.Add(Card(rows, new Thickness(0)));
        var note = Label(caption, 12, theme.Muted);
        note.Margin = new Thickness(2, 6, 0, 0);
        picture.Children.Add(note);
        return picture;
    }

    private FrameworkElement ColorPicture()
    {
        var picture = new StackPanel();
        var dots = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        foreach (var hue in Palette.Hues)
        {
            var chip = new StackPanel { Margin = new Thickness(0, 0, 10, 6), Width = 44 };
            var swatch = Swatch(hue.Key, 26);
            swatch.HorizontalAlignment = HorizontalAlignment.Center;
            chip.Children.Add(swatch);
            var name = Label(hue.Name, 11, theme.Muted);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            chip.Children.Add(name);
            dots.Children.Add(chip);
        }
        picture.Children.Add(dots);
        picture.Children.Add(SampleRows("色をつけた予定の例", SampleEntries().Take(3).ToArray()));
        return picture;
    }

    /// <summary>The ten theme colours as buttons: pressing one uses it at once (2.4.0).</summary>
    private FrameworkElement ThemePicture()
    {
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 5 };
        foreach (var hue in Palette.Hues)
        {
            var sample = new Theme(theme.Dark, hue.Key);
            bool current = hue.Key == theme.Hue.Key;
            var inside = new StackPanel();
            inside.Children.Add(new Border { Height = 16, CornerRadius = new CornerRadius(4), Background = sample.Accent,
                Child = current ? Glyph("\uE73E", sample.AccentInk, 11) : null });
            inside.Children.Add(new Border { Height = 10, CornerRadius = new CornerRadius(3), Background = sample.Tint, Margin = new Thickness(0, 5, 0, 5) });
            var name = Label(hue.Name, 11, current ? theme.Ink : theme.Muted, current ? FontWeights.SemiBold : FontWeights.Normal);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            inside.Children.Add(name);
            string key = hue.Key;
            var tile = Button(inside, () =>
            {
                if (key == theme.Hue.Key) return;
                ChangeSettings(s => s.ThemeColor = key == Palette.DefaultKey ? null : key); // Draws the tour again in the new colour.
            });
            tile.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            tile.Background = sample.Card;
            tile.BorderBrush = current ? theme.Ink : theme.Line;
            tile.BorderThickness = new Thickness(current ? 2 : 1);
            tile.Margin = new Thickness(0, 0, 8, 8);
            tile.Padding = new Thickness(8);
            tile.ToolTip = hue.Name + "にする";
            System.Windows.Automation.AutomationProperties.SetName(tile, "テーマカラー " + hue.Name + (current ? "（選択中）" : ""));
            grid.Children.Add(tile);
        }
        var picture = new StackPanel();
        picture.Children.Add(grid);
        var note = Label("いまの色：" + theme.Hue.Name + "　色を押すと切り替わります。", 12, theme.Muted);
        note.Margin = new Thickness(2, 2, 0, 0);
        picture.Children.Add(note);
        return picture;
    }

    /// <summary>A repeating event and the question asked when one of its days changes.</summary>
    private FrameworkElement RepeatPicture()
    {
        var today = DateTime.Today;
        var picture = new StackPanel();
        picture.Children.Add(SampleRows("くり返す予定の例", new[]
        {
            new Entry { Title = "英会話レッスン", IsEvent = true, Date = today, Time = "19:00", EndTime = "20:00", Color = "pink", Repeat = RepeatKind.Weekly },
            new Entry { Title = "朝のランニング", IsEvent = true, Date = today, Time = "06:30", EndTime = "07:00", Color = "green", Repeat = RepeatKind.Days, RepeatDays = 0x2A }
        }));
        var choices = new StackPanel { Margin = new Thickness(14, 10, 14, 10) };
        choices.Children.Add(Label("繰り返しの予定を変更する", 13, theme.Ink, FontWeights.SemiBold));
        foreach (var choice in new[] { "この予定だけ", "これ以降の予定", "すべての予定" })
        {
            var line = Label("・" + choice, 12, theme.Muted);
            line.Margin = new Thickness(0, 3, 0, 0);
            choices.Children.Add(line);
        }
        picture.Children.Add(Card(choices, new Thickness(0, 10, 0, 0)));
        return picture;
    }

    /// <summary>The pages being shown. Null while the tour is not shown.</summary>
    private List<Change> tour;
    private int tourStep;

    // In the data folder, not in settings.json, so older versions that save the settings do not drop it.
    private string SeenVersionPath { get { return Path.Combine(store.FolderPath, "seen-version.txt"); } }

    private static Version AppVersion
    {
        get
        {
            var version = typeof(Dayledge).Assembly.GetName().Version;
            return new Version(version.Major, version.Minor, Math.Max(0, version.Build));
        }
    }

    /// <summary>The version this PC last opened, or null before 2.3.1 and on a new install.</summary>
    private Version SeenVersion()
    {
        try
        {
            if (!File.Exists(SeenVersionPath)) return null;
            Version seen;
            return Version.TryParse(File.ReadAllText(SeenVersionPath).Trim(), out seen) ? seen : null;
        }
        catch (Exception) { return null; }
    }

    private void RememberVersion()
    {
        var seen = SeenVersion();
        if (seen != null && seen >= AppVersion) return; // An older version opened again keeps the newer mark.
        try
        {
            Directory.CreateDirectory(store.FolderPath);
            File.WriteAllText(SeenVersionPath, AppVersion.ToString(3));
        }
        catch (Exception) { } // Then the tour comes again next time, which does no harm.
    }

    /// <summary>
    /// Opens the tour when this version is newer than the one this PC opened last. Call it after <see cref="OfferSetupGuide"/>:
    /// a new install gets the setup guide only. Without a mark but with saved settings, the PC was updated from a version
    /// before 2.3.1, so it sees every change up to this version.
    /// </summary>
    private void OfferWhatsNew()
    {
        if (guide != null) { RememberVersion(); return; }
        var seen = SeenVersion();
        var current = AppVersion;
        if (seen != null && seen >= current) return;
        var pages = Changes.Where(change => (seen == null || new Version(change.Version) > seen)
            && new Version(change.Version) <= current).ToList();
        if (pages.Count == 0) { RememberVersion(); return; }
        tour = pages;
        tourStep = 0;
        Draw();
    }

    /// <summary>Shows the changes of this version again (from the settings). A version without its own pages shows the latest ones.</summary>
    private void ShowWhatsNew()
    {
        var current = AppVersion;
        var latest = Changes.Select(change => new Version(change.Version)).Where(version => version <= current)
            .DefaultIfEmpty(null).Max();
        if (latest == null) return;
        tour = Changes.Where(change => new Version(change.Version) == latest).ToList();
        tourStep = 0;
        Draw();
    }

    private void EndWhatsNew()
    {
        RememberVersion();
        tour = null;
        scroll = null;
        Draw();
    }

    /// <summary>The tour fills the window; the pages and their sidebar come back when it ends.</summary>
    private void DrawWhatsNew()
    {
        var pages = tour;
        int step = Math.Min(tourStep, pages.Count - 1);
        var change = pages[step];
        // At the top, not centered, so the buttons stay in the same place from page to page.
        var body = new StackPanel { Width = 560, Margin = new Thickness(28, 48, 28, 28), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top };
        var outer = new ScrollViewer
        {
            Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Background = theme.Canvas
        };
        outer.Resources.Add(typeof(System.Windows.Controls.Primitives.ScrollBar), scrollbarStyle);
        Content = outer;

        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 18) };
        var mark = BrandMark(28, 14);
        mark.Margin = new Thickness(0, 0, 10, 0);
        top.Children.Add(mark);
        var versions = pages.Select(page => page.Version).Distinct().ToList();
        var caption = Label("Dayledge " + change.Version + " の新しいところ"
            + (versions.Count > 1 ? "（" + versions.First() + " から " + versions.Last() + " まで）" : ""), 13, theme.Muted, FontWeights.SemiBold);
        caption.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(caption);
        body.Children.Add(top);

        if (pages.Count > 1)
        {
            var dots = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 18) };
            for (int index = 0; index < pages.Count; index++)
                dots.Children.Add(new Border { Width = index == step ? 22 : 8, Height = 8, CornerRadius = new CornerRadius(4),
                    Margin = new Thickness(0, 0, 6, 0), Background = index <= step ? theme.Accent : theme.Line });
            var count = Label((step + 1) + " / " + pages.Count, 12, theme.Muted);
            count.Margin = new Thickness(6, 0, 0, 0);
            dots.Children.Add(count);
            body.Children.Add(dots);
        }

        // Every page is at least as tall as one with a picture, so the buttons stay in the same place.
        var sheet = new StackPanel { MinHeight = 340 };
        body.Children.Add(sheet);
        var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var icon = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 12, 0),
            Background = theme.Tint, Child = Glyph(change.Glyph, theme.Accent, 18), VerticalAlignment = VerticalAlignment.Top };
        heading.Children.Add(icon);
        var title = Label(change.Title, 24, theme.Ink, FontWeights.SemiBold);
        title.TextWrapping = TextWrapping.Wrap;
        title.VerticalAlignment = VerticalAlignment.Center;
        heading.Children.Add(title);
        sheet.Children.Add(heading);
        var text = Label(change.Text, 14, theme.Muted);
        text.TextWrapping = TextWrapping.Wrap;
        text.Margin = new Thickness(0, 6, 0, 16);
        sheet.Children.Add(text);
        if (change.Picture != null) sheet.Children.Add(change.Picture(this));

        bool last = step == pages.Count - 1;
        var actions = new DockPanel { Margin = new Thickness(0, 22, 0, 0), LastChildFill = false };
        if (!last)
        {
            var skip = Button("閉じる", EndWhatsNew);
            skip.ToolTip = "残りを飛ばして Dayledge を使い始めます";
            actions.Children.Add(skip);
        }
        var next = Button(last ? "OK" : "次へ", () =>
        {
            if (last) EndWhatsNew();
            else { tourStep = step + 1; Draw(); }
        }, primary: true);
        next.MinWidth = 96;
        DockPanel.SetDock(next, Dock.Right);
        actions.Children.Add(next);
        if (step > 0)
        {
            var back = Button("戻る", () => { tourStep = step - 1; Draw(); }, card: true);
            back.Margin = new Thickness(0, 0, 8, 0);
            back.MinWidth = 76;
            DockPanel.SetDock(back, Dock.Right);
            actions.Children.Add(back);
        }
        body.Children.Add(actions);
        Dispatcher.BeginInvoke(new Action(() => { if (IsActive) next.Focus(); }), System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>A small picture of the screen: Dayledge at the left, full height, beside another app's window.</summary>
    private FrameworkElement PlacementPicture()
    {
        var screen = new Grid { Height = 200 };
        screen.RowDefinitions.Add(new RowDefinition());
        screen.RowDefinitions.Add(new RowDefinition { Height = new GridLength(18) });
        screen.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        screen.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        var frame = new Border { CornerRadius = new CornerRadius(8), BorderBrush = theme.Line, BorderThickness = new Thickness(1),
            Background = theme.Sidebar, Child = screen, ClipToBounds = true };

        // Dayledge: sidebar and a few lines, from the top of the screen to the taskbar.
        var own = new Grid();
        own.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
        own.ColumnDefinitions.Add(new ColumnDefinition());
        var ownFrame = new Border { CornerRadius = new CornerRadius(5), BorderBrush = theme.Accent, BorderThickness = new Thickness(2),
            Background = theme.Card, Child = own, Margin = new Thickness(6, 6, 3, 4) };
        var side = new StackPanel { Background = theme.Tint };
        var brand = BrandMark(16, 9);
        brand.Margin = new Thickness(6, 6, 0, 8);
        brand.HorizontalAlignment = HorizontalAlignment.Left;
        side.Children.Add(brand);
        for (int index = 0; index < 4; index++)
            side.Children.Add(new Border { Height = 5, CornerRadius = new CornerRadius(2), Margin = new Thickness(6, 3, 8, 3),
                Background = index == 0 ? theme.Accent : theme.Line });
        own.Children.Add(side);
        var lines = new StackPanel { Margin = new Thickness(8, 8, 8, 0) };
        lines.Children.Add(new Border { Height = 8, Width = 60, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(2),
            Background = theme.Ink, Opacity = 0.7, Margin = new Thickness(0, 0, 0, 8) });
        for (int index = 0; index < 5; index++)
            lines.Children.Add(new Border { Height = 14, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 0, 0, 5),
                Background = index == 1 ? theme.Tint : theme.Canvas, BorderBrush = theme.Line, BorderThickness = new Thickness(1) });
        Grid.SetColumn(lines, 1);
        own.Children.Add(lines);
        var name = Label("Dayledge", 10, theme.Accent, FontWeights.SemiBold);
        name.HorizontalAlignment = HorizontalAlignment.Right;
        name.VerticalAlignment = VerticalAlignment.Bottom;
        name.Margin = new Thickness(0, 0, 6, 4);
        Grid.SetColumn(name, 1);
        own.Children.Add(name);
        screen.Children.Add(ownFrame);

        // Another app's window, at the right, which Dayledge stops short of.
        var other = new Border { CornerRadius = new CornerRadius(5), BorderBrush = theme.Line, BorderThickness = new Thickness(1),
            Background = theme.Canvas, Margin = new Thickness(3, 22, 6, 18) };
        var otherBody = new StackPanel();
        otherBody.Children.Add(new Border { Height = 12, Background = theme.Line, CornerRadius = new CornerRadius(4, 4, 0, 0) });
        var otherName = Label("ほかのアプリ", 10, theme.Muted);
        otherName.Margin = new Thickness(8, 8, 0, 0);
        otherBody.Children.Add(otherName);
        other.Child = otherBody;
        Grid.SetColumn(other, 1);
        screen.Children.Add(other);

        var taskbar = new Border { Background = theme.Line };
        Grid.SetRow(taskbar, 1);
        Grid.SetColumnSpan(taskbar, 2);
        screen.Children.Add(taskbar);

        var caption = Label("タスクバーを除いた高さいっぱいに、右のウィンドウの手前まで広がります。", 12, theme.Muted);
        caption.TextWrapping = TextWrapping.Wrap;
        caption.Margin = new Thickness(2, 6, 0, 0);
        var picture = new StackPanel();
        picture.Children.Add(frame);
        picture.Children.Add(caption);
        return picture;
    }
}
