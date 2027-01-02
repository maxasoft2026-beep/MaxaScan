using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MaxaScan.Core;
using MaxaScan.Core.Analysis;
using MaxaScan.Core.Infrastructure;
using MaxaScan.Core.Model;
using MaxaScan.Core.Remote;

namespace MaxaScan.App;

/// <summary>A dark window built in code, with small helpers for the dialogs.</summary>
public class DarkWindow : Window
{
    protected readonly StackPanel Body = new() { Margin = new Thickness(22, 18, 22, 18) };

    public DarkWindow(Window? owner, string title, double width, double height, bool resizable = true)
    {
        Owner = owner;
        Title = title;
        Width = width;
        Height = height;
        Background = (Brush)Application.Current.FindResource("Bg");
        Foreground = (Brush)Application.Current.FindResource("Fg");
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        ResizeMode = resizable ? ResizeMode.CanResize : ResizeMode.NoResize;
        ShowInTaskbar = owner is null;
        try { Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/maxascan.ico")); } catch { }
    }

    public static Brush R(string key) => (Brush)Application.Current.FindResource(key);

    public static TextBlock Label(string text, double size = 13, bool muted = false, bool bold = false) => new()
    {
        Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap,
        Foreground = muted ? R("Muted") : R("Fg"), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
    };

    public static TextBlock Section(string text) => new()
    {
        Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = R("Muted"), Margin = new Thickness(0, 14, 0, 6),
    };

    public static Button Btn(string text, RoutedEventHandler click, bool primary = false)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 0), MinWidth = 90 };
        if (primary) b.Style = (Style)Application.Current.FindResource("Primary");
        b.Click += click;
        return b;
    }

    public static StackPanel Row(params UIElement[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        foreach (var i in items) p.Children.Add(i);
        return p;
    }

    public static ListView Grid(params (string Header, string Binding, double Width)[] cols)
    {
        var gv = new GridView();
        foreach (var (h, b, w) in cols) gv.Columns.Add(new GridViewColumn { Header = h, DisplayMemberBinding = new System.Windows.Data.Binding(b), Width = w });
        return new ListView { View = gv };
    }

    /// <summary>The logo of MaxaSoft (installer/maxasoft-logo-128.png – copied from the common folder, never redrawn).</summary>
    protected static Image Logo(double size)
    {
        var i = new Image
        {
            Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/maxasoft-logo-128.png")), Width = size, Height = size,
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 8), ToolTip = "MaxaSoft",
        };
        RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.HighQuality);
        return i;
    }

    protected void UseScroll()
    {
        Content = new ScrollViewer { Content = Body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }
}

public static class Dialogs
{
    public static bool Confirm(Window owner, string title, string text, bool danger = false)
    {
        var w = new DarkWindow(owner, title, 560, 300, resizable: false) { SizeToContent = SizeToContent.Height };
        var body = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = DarkWindow.R(danger ? "Warn" : "Fg") });
        var ok = false;
        var yes = DarkWindow.Btn(Loc.T("Yes"), (_, _) => { ok = true; w.Close(); }, primary: true);
        var no = DarkWindow.Btn(Loc.T("No"), (_, _) => w.Close());
        no.IsCancel = true;
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0), Children = { yes, no } });
        w.Content = body;
        w.ShowDialog();
        return ok;
    }

    /// <summary>
    /// The question before something is removed: how risky, what it is and what may go wrong. For what is dangerous
    /// the button works only after „I understand the risk“ is ticked; Enter always means no.
    /// </summary>
    public static bool AskRisk(Window owner, string title, Core.Cleanup.Risk risk, string text, IEnumerable<string> tips)
    {
        var w = new DarkWindow(owner, title, 600, 300, resizable: false) { SizeToContent = SizeToContent.Height, MaxHeight = 760 };
        var body = new StackPanel { Margin = new Thickness(22, 14, 22, 18) };
        body.Children.Add(MainWindow.RiskLine(risk));
        body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) });
        var why = new StackPanel();
        foreach (var t in tips)
            why.Children.Add(new TextBlock { Text = t, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(0, why.Children.Count == 0 ? 0 : 8, 0, 0) });
        body.Children.Add(new Border
        {
            Margin = new Thickness(0, 14, 0, 0), Padding = new Thickness(12, 10, 12, 10), CornerRadius = new CornerRadius(8), Background = DarkWindow.R("Card"),
            BorderBrush = MainWindow.RiskBrush(risk), BorderThickness = new Thickness(1), Child = new ScrollViewer { Content = why, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        });
        var ok = false;
        var yes = DarkWindow.Btn(Loc.T("Yes"), (_, _) => { ok = true; w.Close(); }, primary: risk < Core.Cleanup.Risk.Danger);
        var no = DarkWindow.Btn(Loc.T("No"), (_, _) => w.Close(), primary: risk >= Core.Cleanup.Risk.Danger);
        no.IsCancel = no.IsDefault = true;
        if (risk >= Core.Cleanup.Risk.Danger)
        {
            yes.IsEnabled = false;
            var understand = new CheckBox { Content = new TextBlock { Text = Loc.T("Understand"), TextWrapping = TextWrapping.Wrap }, Foreground = DarkWindow.R("Fg"), Margin = new Thickness(0, 14, 0, 0) };
            understand.Checked += (_, _) => yes.IsEnabled = true;
            understand.Unchecked += (_, _) => yes.IsEnabled = false;
            body.Children.Add(understand);
        }
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0), Children = { yes, no } });
        w.Content = body;
        w.ShowDialog();
        return ok;
    }

    public static void Info(Window? owner, string title, string text)
    {
        var w = new DarkWindow(owner, title, 520, 260, resizable: false) { SizeToContent = SizeToContent.Height };
        var body = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        body.Children.Add(new TextBox { Text = text, TextWrapping = TextWrapping.Wrap, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent });
        var ok = DarkWindow.Btn(Loc.T("Ok"), (_, _) => w.Close(), primary: true);
        ok.IsCancel = true;
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0), Children = { ok } });
        w.Content = body;
        w.ShowDialog();
    }
}

// ---------------- Search (filters + AI) ----------------

public sealed class SearchWindow : DarkWindow
{
    private readonly MainWindow _main;
    private readonly IScanSource _source;
    private readonly string? _volume;
    private readonly TextBox _name = new(), _ext = new(), _min = new(), _older = new(), _newer = new(), _path = new(), _owner = new(), _ai = new();
    private readonly ComboBox _type = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _kind = new() { Width = 170 };
    private readonly ListView _results;
    private readonly TextBlock _status = Label("", 12, muted: true);

    /// <summary>The AI's answer in words (selectable, so it can be copied).</summary>
    private readonly TextBox _answer = new()
    {
        IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 260, FontSize = 13.5,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 8),
    };

    public sealed class Row2
    {
        public SearchHit Hit { get; init; } = new();
        public string Path => Hit.Path + (Hit.IsDir ? "\\" : "");
        public string Size { get; init; } = "";
        public string Modified { get; init; } = "";
        public string Owner => Hit.Owner ?? "";
        public string Type { get; init; } = "";
    }

    /// <summary>The folder chosen with the right mouse button ("Ask AI here"): the AI searches only inside it.</summary>
    private readonly string? _scope;

    /// <summary>Opened from the right-click menu: AI search limited to one folder, the cursor in the question box.</summary>
    public static SearchWindow ForFolder(MainWindow main, IScanSource source, string? volume, string folder)
    {
        var w = new SearchWindow(main, source, volume, "", folder);
        w._path.Text = folder;
        w.Title = Loc.T("SearchTitle") + " — " + folder;
        w.Loaded += (_, _) => { w._ai.Focus(); w._ai.SelectAll(); };
        return w;
    }

    /// <summary>The biggest files in a folder, or only those not changed for some days.</summary>
    public static SearchWindow InFolder(MainWindow main, IScanSource source, string? volume, string folder, int? olderDays)
    {
        var w = new SearchWindow(main, source, volume, "");
        w.Title = Loc.T("SearchTitle") + " — " + folder;
        var f = new SearchFilter
        {
            PathContains = folder.TrimEnd('\\') + "\\", Folders = false, Volume = volume, ModifiedBefore = olderDays is { } d ? DateTime.Now.AddDays(-d) : null,
        };
        w.Preset(f);
        w.Loaded += async (_, _) => await w.RunAsync(f);
        return w;
    }

    public SearchWindow(MainWindow main, IScanSource source, string? volume, string text, string? scope = null)
        : base(main, Loc.T("SearchTitle") + " — " + source.DisplayName + (volume is null ? "" : " " + volume), 1100, 760)
    {
        _scope = scope;
        _main = main;
        _source = source;
        _volume = volume;
        _name.Text = text;
        var grid = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 6) };
        for (var i = 0; i < 4; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        void Cell(int r, int c, string label, FrameworkElement box)
        {
            while (grid.RowDefinitions.Count <= r) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var p = new StackPanel { Margin = new Thickness(0, 0, 12, 10) };
            p.Children.Add(Label(label, 12, muted: true));
            box.Margin = new Thickness(0, 4, 0, 0);
            p.Children.Add(box);
            System.Windows.Controls.Grid.SetRow(p, r);
            System.Windows.Controls.Grid.SetColumn(p, c);
            grid.Children.Add(p);
        }
        _type.Items.Add(Loc.T("SearchAll"));
        for (var c = 1; c <= Categories.Count - 1; c++) _type.Items.Add(Loc.Cat(c));
        _type.SelectedIndex = 0;
        _kind.Items.Add(Loc.T("Folders"));
        _kind.Items.Add(Loc.T("OnlyFiles"));
        _kind.Items.Add(Loc.T("OnlyFolders"));
        _kind.SelectedIndex = 1;
        Cell(0, 0, Loc.T("SearchName"), _name);
        Cell(0, 1, Loc.T("SearchExt"), _ext);
        Cell(0, 2, Loc.T("SearchMin"), _min);
        Cell(0, 3, Loc.T("SearchType"), _type);
        Cell(1, 0, Loc.T("SearchOlder"), _older);
        Cell(1, 1, Loc.T("SearchNewer"), _newer);
        Cell(1, 2, Loc.T("SearchFolder"), _path);
        Cell(1, 3, Loc.T("SearchOwner"), _owner);

        var dock = new DockPanel { Margin = new Thickness(22, 16, 22, 16) };
        var top = new StackPanel();
        top.Children.Add(grid);
        _kind.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(Row(Btn(Loc.T("SearchGo"), async (_, _) => await RunAsync(Filter()), primary: true), _kind));
        top.Children.Add(Section(Loc.T("SearchAi").ToUpper(Loc.Culture)));
        var aiRow = new DockPanel();
        var aiBtn = Btn(Loc.T("SearchGo"), async (_, _) => await AskAiAsync());
        DockPanel.SetDock(aiBtn, Dock.Right);
        aiBtn.Margin = new Thickness(8, 0, 0, 0);
        aiRow.Children.Add(aiBtn);
        _ai.ToolTip = Loc.T("SearchAiHint");
        aiRow.Children.Add(_ai);
        top.Children.Add(aiRow);
        top.Children.Add(Label(Loc.T("SearchAiHint") + " · " + Loc.T("SearchAiSent"), 11.5, muted: true));
        top.Children.Add(new Border { Height = 10 });
        _answer.Visibility = Visibility.Collapsed;
        top.Children.Add(_answer);
        top.Children.Add(_status);
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);
        _results = Grid((Loc.T("ColPath"), "Path", 480), (Loc.T("ColSize"), "Size", 90), (Loc.T("ColModified"), "Modified", 140), (Loc.T("ColType"), "Type", 150), (Loc.T("ColOwner"), "Owner", 150));
        _results.Margin = new Thickness(0, 8, 0, 0);
        _results.SelectionMode = SelectionMode.Extended;
        _results.MouseDoubleClick += (_, _) => { if (_results.SelectedItem is Row2 r && _source is ScanEngine) Process.Start("explorer.exe", $"/select,\"{r.Hit.Path}\""); };
        _results.ContextMenu = new ContextMenu();
        var open = new MenuItem { Header = Loc.T("OpenFolder"), IsEnabled = _source is ScanEngine };
        open.Click += (_, _) => { if (_results.SelectedItem is Row2 r) Process.Start("explorer.exe", $"/select,\"{r.Hit.Path}\""); };
        var copy = new MenuItem { Header = Loc.T("CopyPath") };
        copy.Click += (_, _) => { try { Clipboard.SetText(string.Join("\r\n", _results.SelectedItems.Cast<Row2>().Select(r => r.Hit.Path))); } catch { } };
        var del = new MenuItem { Header = Loc.T("Delete") };
        del.Click += async (_, _) =>
        {
            var sel = _results.SelectedItems.Cast<Row2>().Select(r => new NodeDto { Path = r.Hit.Path, Size = r.Hit.Size, IsDir = r.Hit.IsDir }).ToList();
            if (sel.Count == 0) return;
            await _main.DeleteAsync(sel);
            await RunAsync(Filter());
        };
        _results.ContextMenu.Items.Add(open);
        _results.ContextMenu.Items.Add(copy);
        _results.ContextMenu.Items.Add(new Separator());
        _results.ContextMenu.Items.Add(del);
        dock.Children.Add(_results);
        Content = dock;
        foreach (var tb in new[] { _name, _ext, _min, _older, _newer, _path, _owner })
            tb.KeyDown += async (_, e) => { if (e.Key == Key.Enter) await RunAsync(Filter()); };
        _ai.KeyDown += async (_, e) => { if (e.Key == Key.Enter) await AskAiAsync(); };
        Loaded += async (_, _) => { if (text.Length > 0) await RunAsync(Filter()); };
    }

    private static double? Num(TextBox t) => double.TryParse(t.Text.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;

    private SearchFilter Filter() => new()
    {
        Text = _name.Text.Trim() is { Length: > 0 } n && !n.Contains('\\') ? n : null,
        Extensions = _ext.Text.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(e => e.TrimStart('*', '.')).ToList() is { Count: > 0 } l ? l : null,
        MinSize = Num(_min) is { } mb ? (long)(mb * 1024 * 1024) : null,
        ModifiedBefore = Num(_older) is { } od ? DateTime.Now.AddDays(-od) : null,
        ModifiedAfter = Num(_newer) is { } nd ? DateTime.Now.AddDays(-nd) : null,
        // A path typed in the name field (e.g. C:\Windows\Panther) means "inside this folder".
        PathContains = _path.Text.Trim() is { Length: > 0 } p ? p : _name.Text.Trim() is { Length: > 0 } np && np.Contains('\\') ? np.TrimEnd('\\') : null,
        Owner = _owner.Text.Trim() is { Length: > 0 } o ? o : null,
        Category = _type.SelectedIndex > 0 ? _type.SelectedIndex : null,
        Folders = _kind.SelectedIndex switch { 1 => false, 2 => true, _ => null },
        Volume = _volume,
    };

    private void Show(SearchFilter f)
    {
        _name.Text = f.Text ?? "";
        _ext.Text = f.Extensions is null ? "" : string.Join(", ", f.Extensions);
        _min.Text = f.MinSize is { } m ? (m / 1024.0 / 1024).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) : "";
        _older.Text = f.ModifiedBefore is { } b ? ((int)(DateTime.Now - b).TotalDays).ToString() : "";
        _newer.Text = f.ModifiedAfter is { } a ? ((int)(DateTime.Now - a).TotalDays).ToString() : "";
        _path.Text = f.PathContains ?? "";
        _owner.Text = f.Owner ?? "";
        _type.SelectedIndex = f.Category ?? 0;
        _kind.SelectedIndex = f.Folders switch { false => 1, true => 2, _ => 0 };
    }

    public async Task RunAsync(SearchFilter f)
    {
        _status.Text = "…";
        var sw = Stopwatch.StartNew();
        try
        {
            var hits = await _source.SearchAsync(f);
            _results.ItemsSource = hits.Select(h => new Row2
            {
                Hit = h, Size = Loc.Size(h.Size), Modified = Loc.Date(h.Modified), Type = h.IsDir ? "" : Loc.Cat(h.Category),
            }).ToList();
            _status.Text = Loc.F("SearchCount", hits.Count, Loc.Size(hits.Sum(h => h.IsDir ? 0 : h.Size))) + $" · {sw.ElapsedMilliseconds} ms";
        }
        catch (Exception ex) { _status.Text = MainWindow.ErrorText(ex); }
    }

    public void Preset(SearchFilter f) => Show(f);

    /// <summary>The folder the question is about: the one chosen with the right mouse button, a path in the question, or the "Path contains" box.</summary>
    private string? FolderOf(string question)
    {
        if (_scope is not null) return _scope;
        var m = System.Text.RegularExpressions.Regex.Match(question, @"[A-Za-z]:\\[^""<>|?*\r\n]*");
        if (m.Success) return m.Value.Trim().TrimEnd('\\', '.', ',', '?', ' ');
        var p = _path.Text.Trim();
        return p.Length > 2 && p[1] == ':' ? p.TrimEnd('\\') : null;
    }

    /// <summary>What the scan knows about a folder, for the AI: sizes, dates and names of what is in it – never file contents.</summary>
    private async Task<string?> DescribeAsync(string folder)
    {
        var vol = _volume ?? (folder.Length >= 2 ? folder[..2].ToUpperInvariant() : null);
        if (vol is null) return null;
        NodeDto? n = null;
        try { n = await _source.ViewAsync(vol, folder.Length == 2 ? folder + "\\" : folder, 1, 0); } catch { }
        if (n is null) return null;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Folder: {n.Path} (computer: {_source.DisplayName})");
        sb.AppendLine($"Total: {Loc.Size(n.Size)}, {n.Files:N0} files, last change {n.Modified:yyyy-MM-dd}");
        var items = (n.Children ?? new()).OrderByDescending(c => c.Size).ToList();
        foreach (var c in items.Take(40))
            sb.AppendLine(c.IsOther
                ? $"  … {c.Name}: {Loc.Size(c.Size)}"
                : c.IsDir
                    ? $"  [folder] {c.Name}: {Loc.Size(c.Size)}, {c.Files:N0} files, changed {c.Modified:yyyy-MM-dd}"
                    : $"  {c.Name}: {Loc.Size(c.Size)}, changed {c.Modified:yyyy-MM-dd}");
        if (items.Count > 40) sb.AppendLine($"  … and {items.Count - 40} more");
        return sb.ToString();
    }

    private async Task AskAiAsync()
    {
        var s = _main.Settings;
        var provider = s.AiProvider;
        var key = s.KeyFor(provider);
        if (key is null && AiSearch.Get(provider).NeedsKey) { _status.Text = Loc.F("SearchAiNoKey", AiSearch.NameOf(provider)); return; }
        if (_ai.Text.Trim().Length == 0) return;
        _status.Text = AiSearch.NameOf(provider) + "…";
        try
        {
            var question = _ai.Text.Trim();
            var folder = FolderOf(question);
            var context = folder is null ? null : await DescribeAsync(folder);
            _answer.Visibility = Visibility.Collapsed;
            var reply = await AiSearch.ToFilterAsync(question, context, provider, key, s.ModelFor(provider));
            if (reply.Answer is { } words)
            {
                _answer.Text = words;
                _answer.Visibility = Visibility.Visible;
            }
            _status.Text = "";
            if (!reply.Search) return;
            var f = reply.Filter;
            f.Volume = _volume;
            if (folder is not null && f.PathContains is null) f.PathContains = folder;
            // Opened on a folder: the answer stays inside it (unless the AI named a path that is already inside).
            if (_scope is not null && (f.PathContains is null || !f.PathContains.StartsWith(_scope, StringComparison.OrdinalIgnoreCase)))
                f.PathContains = _scope;
            Show(f);
            await RunAsync(f);
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }
}

// ---------------- Who uses how much ----------------

public sealed class OwnersWindow : DarkWindow
{
    public OwnersWindow(MainWindow main, IScanSource source, VolumeInfo v)
        : base(main, $"{Loc.T("OwnersTitle")} — {source.DisplayName} {v.Id}", 760, 620)
    {
        UseScroll();
        Loaded += async (_, _) =>
        {
            Body.Children.Add(Label("…", muted: true));
            try
            {
                var owners = await source.OwnersAsync(v.Id);
                Body.Children.Clear();
                if (owners.Count == 0) { Body.Children.Add(Label(Loc.T(v.Network is null ? "OwnersNeedMft" : "NetOwners"), muted: true)); return; }
                var max = Math.Max(1, owners.Max(o => o.Size));
                var total = Math.Max(1, owners.Sum(o => o.Size));
                foreach (var o in owners)
                {
                    var card = new Border { Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(8), Background = R("Card"), BorderBrush = R("Line"), BorderThickness = new Thickness(1) };
                    var p = new StackPanel();
                    var head = new DockPanel();
                    var size = Label($"{Loc.Size(o.Size)} · {100.0 * o.Size / total:0}% · {Loc.F("Files", o.Files)}", 12.5, muted: true);
                    DockPanel.SetDock(size, Dock.Right);
                    head.Children.Add(size);
                    head.Children.Add(Label(o.Owner, bold: true));
                    p.Children.Add(head);
                    // Bar split by file type.
                    var bar = new StackPanel { Orientation = Orientation.Horizontal, Height = 8, Margin = new Thickness(0, 8, 0, 6) };
                    var width = 680.0 * o.Size / max;
                    foreach (var kv in o.ByCategory.OrderByDescending(k => k.Value))
                        bar.Children.Add(new Border { Width = Math.Max(1, width * kv.Value / Math.Max(1, o.Size)), Background = Palette.Brush(Palette.Of(kv.Key)), ToolTip = $"{Loc.Cat(kv.Key)} {Loc.Size(kv.Value)}" });
                    p.Children.Add(bar);
                    var top = string.Join(" · ", o.ByCategory.OrderByDescending(k => k.Value).Take(4).Select(k => $"{Loc.Cat(k.Key)} {Loc.Size(k.Value)}"));
                    p.Children.Add(Label(top, 12, muted: true));
                    var name = o.Owner;
                    var show = Btn(Loc.T("ShowFiles"), (_, _) =>
                    {
                        var w = new SearchWindow(main, source, v.Id, "");
                        w.Preset(new SearchFilter { Owner = name, Folders = false, Volume = v.Id });
                        w.Show();
                        _ = w.RunAsync(new SearchFilter { Owner = name, Folders = false, Volume = v.Id });
                    });
                    show.Height = 30;
                    show.HorizontalAlignment = HorizontalAlignment.Left;
                    show.Margin = new Thickness(0, 8, 0, 0);
                    p.Children.Add(show);
                    card.Child = p;
                    Body.Children.Add(card);
                }
            }
            catch (Exception ex) { Body.Children.Clear(); Body.Children.Add(Label(MainWindow.ErrorText(ex), muted: true)); }
        };
    }
}

// ---------------- What grew ----------------

public sealed class GrowthWindow : DarkWindow
{
    public GrowthWindow(MainWindow main, IScanSource source, VolumeInfo v)
        : base(main, $"{Loc.T("Grew")} — {source.DisplayName} {v.Id}", 720, 560)
    {
        UseScroll();
        Loaded += async (_, _) =>
        {
            try
            {
                var g = await source.GrowthAsync(v.Id);
                var f = await source.ForecastAsync(v.Id);
                if (g.SinceUtc is null) Body.Children.Add(Label(Loc.T("GrewNone"), muted: true));
                else
                {
                    Body.Children.Add(Label(Loc.F("GrewTotal", Loc.Date(g.SinceUtc.Value)) + ": " + (g.TotalDelta >= 0 ? "+" : "") + Loc.Size(g.TotalDelta), 15, bold: true));
                    var list = Grid((Loc.T("ColPath"), "Path", 470), (Loc.T("ColSize"), "Size", 90), ("+", "Delta", 90));
                    list.Margin = new Thickness(0, 12, 0, 0);
                    list.ItemsSource = g.Items.Select(i => new { i.Path, Size = Loc.Size(i.Size), Delta = "+" + Loc.Size(i.Delta) }).ToList();
                    Body.Children.Add(list);
                }
                Body.Children.Add(Section(Loc.T("ForecastTitle")));
                Body.Children.Add(Label(f.DaysLeft is { } d
                    ? Loc.F("Forecast", Math.Max(0, (int)Math.Round(d))) + " " + Loc.F("Growing", Loc.Size((long)f.GrowthPerDay))
                    : Loc.T("ForecastNone"), muted: f.DaysLeft is null));
            }
            catch (Exception ex) { Body.Children.Add(Label(MainWindow.ErrorText(ex), muted: true)); }
        };
    }
}

// ---------------- Quarantine and delete log ----------------

public sealed class QuarantineWindow : DarkWindow
{
    private readonly IScanSource _source;

    public QuarantineWindow(MainWindow main, IScanSource source)
        : base(main, $"{Loc.T("QuarantineTitle")} — {source.DisplayName}", 980, 680)
    {
        _source = source;
        _main = main;
        UseScroll();
        Loaded += async (_, _) => await FillAsync();
    }

    private readonly MainWindow _main;

    private async Task PurgeAsync(string id, long size, IEnumerable<string> paths)
    {
        var list = paths.ToList();
        var text = Loc.Size(size) + "\n" + string.Join("\n", list.Take(8)) + (list.Count > 8 ? $"\n… +{list.Count - 8}" : "") + "\n\n" + Loc.T("ForGood");
        if (!Dialogs.AskRisk(this, Loc.T("PurgeAll"), Core.Cleanup.Risk.Danger, text, [MainWindow.KindTip("quarantine")])) return;
        await _main.CleanNowAsync(this, _source, [new CleanTarget { Kind = "quarantine", Path = id }], _ => { });
        await FillAsync();
    }

    private async Task FillAsync()
    {
        Body.Children.Clear();
        try
        {
            var items = await _source.QuarantineAsync();
            if (items.Count == 0) Body.Children.Add(Label(Loc.T("QEmpty"), muted: true));
            else
            {
                Body.Children.Add(Label(Loc.T("QuarNote"), 12, muted: true));
                var all = Row(Btn(Loc.T("PurgeAll") + "  " + Loc.Size(items.Sum(q => q.Size)), async (_, _) => await PurgeAsync("", items.Sum(q => q.Size), items.Select(q => q.OriginalPath)), primary: true));
                all.Margin = new Thickness(0, 10, 0, 12);
                Body.Children.Add(all);
            }
            foreach (var q in items.OrderByDescending(q => q.DeletedUtc))
            {
                var card = new Border { Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 6), CornerRadius = new CornerRadius(8), Background = R("Card"), BorderBrush = R("Line"), BorderThickness = new Thickness(1) };
                var dp = new DockPanel();
                var id = q.Id;
                var restore = Btn(Loc.T("Restore"), async (_, _) =>
                {
                    try
                    {
                        var target = await _source.RestoreAsync(id, $"{Environment.UserName} @ {Environment.MachineName}");
                        Dialogs.Info(this, Loc.T("Restore"), Loc.F("Restored", target));
                    }
                    catch (Exception ex) { Dialogs.Info(this, Loc.T("Error"), MainWindow.ErrorText(ex)); }
                    await FillAsync();
                });
                restore.Height = 30;
                var purge = Btn(Loc.T("PurgeOne"), async (_, _) => await PurgeAsync(id, q.Size, [q.OriginalPath]));
                purge.Height = 30;
                DockPanel.SetDock(purge, Dock.Right);
                dp.Children.Add(purge);
                DockPanel.SetDock(restore, Dock.Right);
                dp.Children.Add(restore);
                var p = new StackPanel();
                p.Children.Add(Label(q.OriginalPath + (q.IsDir ? "\\" : ""), bold: true));
                p.Children.Add(Label($"{Loc.Size(q.Size)} · {Loc.T("DeletedOn")} {Loc.Date(q.DeletedUtc)} · {Loc.T("DeletedBy")} {q.By} · {Loc.T("Expires")} {Loc.Date(q.ExpiresUtc)}", 11.5, muted: true));
                dp.Children.Add(p);
                card.Child = dp;
                Body.Children.Add(card);
            }
            Body.Children.Add(Section(Loc.T("Log")));
            var log = await _source.DeleteLogAsync();
            var grid = Grid((Loc.T("DeletedOn"), "Time", 140), ("", "Action", 150), (Loc.T("ColPath"), "Path", 400), (Loc.T("ColSize"), "Size", 100), (Loc.T("DeletedBy"), "By", 160));
            grid.ItemsSource = log.OrderByDescending(l => l.TimeUtc).Take(500).Select(l => new
            {
                Time = Loc.Date(l.TimeUtc), Action = Loc.T("Act_" + l.Action), l.Path, Size = Loc.Size(l.Size), l.By,
            }).ToList();
            grid.MaxHeight = 360;
            Body.Children.Add(grid);
        }
        catch (Exception ex) { Body.Children.Add(Label(MainWindow.ErrorText(ex), muted: true)); }
    }
}

// ---------------- Add server (pairing) ----------------

public sealed class AddServerWindow : DarkWindow
{
    public KnownServer? Result { get; private set; }

    public AddServerWindow(Window owner) : base(owner, Loc.T("AddServerTitle"), 580, 360, resizable: false)
    {
        SizeToContent = SizeToContent.Height;
        var host = new TextBox();
        var code = new TextBox { CharacterCasing = CharacterCasing.Upper, FontFamily = new FontFamily("Consolas"), FontSize = 15 };
        var port = new TextBox { Text = AppPaths.DefaultPort.ToString(), Width = 90, HorizontalAlignment = HorizontalAlignment.Left };
        var status = Label("", 12, muted: true);
        // What a server is and where the code comes from, step by step.
        var steps = new StackPanel();
        steps.Children.Add(Label(Loc.T("AddServerWhat")));
        foreach (var k in new[] { "AddServerStep1", "AddServerStep2", "AddServerStep3" })
        {
            var line = Label(Loc.T(k), 12.5);
            line.Margin = new Thickness(0, 8, 0, 0);
            steps.Children.Add(line);
        }
        Body.Children.Add(new Border
        {
            Background = R("Card"), BorderBrush = R("Line"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 0, 0, 14), Child = steps,
        });
        Body.Children.Add(Label(Loc.T("ServerAddress"), 12, muted: true));
        Body.Children.Add(host);
        Body.Children.Add(new Border { Height = 10 });
        Body.Children.Add(Label(Loc.T("ServerCode"), 12, muted: true));
        Body.Children.Add(code);
        Body.Children.Add(new Border { Height = 10 });
        Body.Children.Add(Label(Loc.T("Port"), 12, muted: true));
        Body.Children.Add(port);
        Body.Children.Add(new Border { Height = 8 });
        Body.Children.Add(status);
        Button? pair = null;
        pair = Btn(Loc.T("Pair"), async (_, _) =>
        {
            if (host.Text.Trim().Length == 0) return;
            pair!.IsEnabled = false;
            status.Text = Loc.T("Pairing");
            try
            {
                var p = int.TryParse(port.Text, out var pp) ? pp : AppPaths.DefaultPort;
                Result = await RemoteSource.PairAsync(host.Text.Trim(), p, code.Text.Trim(), ClientStore.Certificate);
                status.Text = Loc.F("Paired", Result.Name);
                DialogResult = true;
            }
            catch (Exception ex)
            {
                status.Text = Loc.F("PairFailed", MainWindow.ErrorText(ex));
                pair.IsEnabled = true;
            }
        }, primary: true);
        var cancel = Btn(Loc.T("Cancel"), (_, _) => Close());
        cancel.IsCancel = true;
        Body.Children.Add(Row(pair, cancel));
        Content = Body;
        Loaded += (_, _) => host.Focus();
    }
}

// ---------------- Settings ----------------

public sealed class SettingsWindow : DarkWindow
{
    /// <summary>A link that opens in the browser.</summary>
    private System.Windows.Documents.Hyperlink Link(string text, string address)
    {
        var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(text))
        {
            NavigateUri = new Uri(address), ToolTip = address,
            Foreground = (System.Windows.Media.Brush)FindResource("Accent"),
        };
        link.RequestNavigate += (_, e) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); } catch { }
            e.Handled = true;
        };
        return link;
    }

    public SettingsWindow(MainWindow main, IScanSource source) : base(main, Loc.T("SettingsTitle"), 620, 720)
    {
        var s = main.Settings;
        var lang = new ComboBox { Width = 200, HorizontalAlignment = HorizontalAlignment.Left, ItemsSource = Loc.Languages, DisplayMemberPath = "Value", SelectedValuePath = "Key", SelectedValue = Loc.Language };
        var threshold = new TextBox { Text = s.ThresholdPercent.ToString(), Width = 90, HorizontalAlignment = HorizontalAlignment.Left };
        var serverThreshold = new TextBox { Width = 90, HorizontalAlignment = HorizontalAlignment.Left };
        // AI: which one, and its key and model (each AI keeps its own key; switching shows that AI's).
        var ai = new ComboBox { Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var pr in AiSearch.Providers) ai.Items.Add(pr.Name + Loc.T(!pr.NeedsKey ? "AiLocal" : pr.Free ? "AiFree" : "AiPaid"));
        var aiIndex = Math.Max(0, Array.FindIndex(AiSearch.Providers, x => x.Id == s.AiProvider));
        ai.SelectedIndex = aiIndex;
        var keys = AiSearch.Providers.ToDictionary(x => x.Id, x => s.KeyFor(x.Id) ?? "");
        var models = AiSearch.Providers.ToDictionary(x => x.Id, x => s.ModelFor(x.Id));
        var key = new PasswordBox { Password = keys[AiSearch.Providers[aiIndex].Id] };
        var model = new TextBox { Text = models[AiSearch.Providers[aiIndex].Id], Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
        var keyLabel = Label(Loc.F("AiKey", AiSearch.Providers[aiIndex].KeyFrom), 12, muted: true);
        // Step by step: how to get the key of the chosen AI.
        var steps = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = (System.Windows.Media.Brush)FindResource("Fg"), LineHeight = 18 };
        var stepsBox = new Border
        {
            Background = (System.Windows.Media.Brush)FindResource("Card"), BorderBrush = (System.Windows.Media.Brush)FindResource("Line"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 6, 0, 6),
            Child = steps,
        };
        void ShowSteps(AiSearch.Provider pr)
        {
            // The address in the first step opens the page with the keys.
            var text = Loc.T("AiHowTo") + "\n" + Loc.T("Ai_" + pr.Id);
            var at = text.IndexOf(pr.Address, StringComparison.Ordinal);
            steps.Inlines.Clear();
            if (at < 0) steps.Inlines.Add(text);
            else
            {
                steps.Inlines.Add(text[..at]);
                steps.Inlines.Add(Link(pr.Address, pr.KeyPage));
                steps.Inlines.Add(text[(at + pr.Address.Length)..]);
            }
            key.IsEnabled = pr.NeedsKey;
        }
        var current = AiSearch.Providers[aiIndex].Id;
        ai.SelectionChanged += (_, _) =>
        {
            keys[current] = key.Password;
            models[current] = model.Text;
            current = AiSearch.Providers[Math.Max(0, ai.SelectedIndex)].Id;
            key.Password = keys[current];
            model.Text = models[current];
            keyLabel.Text = Loc.F("AiKey", AiSearch.Providers[Math.Max(0, ai.SelectedIndex)].KeyFrom);
            ShowSteps(AiSearch.Providers[Math.Max(0, ai.SelectedIndex)]);
        };
        ShowSteps(AiSearch.Providers[aiIndex]);
        var tray = new CheckBox { Content = Loc.T("RunInTray"), IsChecked = s.RunInTray };

        // How the program works – the whole help in one place, at the top of the settings.
        Body.Children.Add(Section(Loc.T("HelpTitle").ToUpper(Loc.Culture)));
        var help = new TextBlock { Text = string.Join("\n\n", new[] { 1, 2, 11, 3, 4, 5, 6, 7, 8, 9, 10 }.Select(i => Loc.T("Help_" + i))), TextWrapping = TextWrapping.Wrap, FontSize = 12, LineHeight = 18, Foreground = (System.Windows.Media.Brush)FindResource("Fg") };
        var helpBox = new System.Windows.Controls.Expander
        {
            Header = new TextBlock { Text = Loc.T("HelpOpen"), Foreground = (System.Windows.Media.Brush)FindResource("Accent"), FontSize = 12.5 },
            Content = new StackPanel { Margin = new Thickness(4, 8, 0, 4), Children = { help, Logo(56) } },
            Foreground = (System.Windows.Media.Brush)FindResource("Fg"),
        };
        Body.Children.Add(helpBox);
        Body.Children.Add(Section(Loc.T("Language").ToUpper(Loc.Culture)));
        Body.Children.Add(lang);
        Body.Children.Add(Section(Loc.T("ThresholdLabel").ToUpper(Loc.Culture)));
        Body.Children.Add(threshold);
        if (source is RemoteSource rs)
        {
            Body.Children.Add(Section(Loc.F("ThresholdServer", rs.DisplayName).ToUpper(Loc.Culture)));
            Body.Children.Add(serverThreshold);
            Loaded += async (_, _) =>
            {
                try { serverThreshold.Text = (await source.GetSettingsAsync()).ThresholdPercent.ToString(); }
                catch (Exception ex) { serverThreshold.IsEnabled = false; serverThreshold.ToolTip = MainWindow.ErrorText(ex); }
            };
        }
        Body.Children.Add(Section(Loc.T("AiSection").ToUpper(Loc.Culture)));
        Body.Children.Add(Label(Loc.T("AiWhich"), 12, muted: true));
        Body.Children.Add(ai);
        Body.Children.Add(stepsBox);
        Body.Children.Add(keyLabel);
        Body.Children.Add(key);
        Body.Children.Add(Label(Loc.T("SearchAiSent"), 11.5, muted: true));
        Body.Children.Add(new Border { Height = 6 });
        Body.Children.Add(Label(Loc.T("AiModel"), 12, muted: true));
        Body.Children.Add(model);
        Body.Children.Add(new Border { Height = 12 });
        Body.Children.Add(tray);

        // Server mode on this computer (service installed by the installer in mode Server or Both).
        var serviceExe = Path.Combine(AppContext.BaseDirectory, "MaxaScan.Service.exe");
        var mode = JsonStore.LoadOrNew<ModeInfo>(Path.Combine(AppContext.BaseDirectory, "install.json")).Mode;
        Body.Children.Add(Section(Loc.T("Mode").ToUpper(Loc.Culture)));
        Body.Children.Add(Label(mode switch { "server" => Loc.T("ModeServer"), "both" => Loc.T("ModeBoth"), _ => Loc.T("ModeNormal") }));
        if (File.Exists(serviceExe) && mode != "normal")
        {
            var codeBtn = Btn(Loc.T("ServerCodeShow"), (_, _) => NewCode(this, serviceExe));
            codeBtn.HorizontalAlignment = HorizontalAlignment.Left;
            codeBtn.Margin = new Thickness(0, 8, 0, 0);
            Body.Children.Add(codeBtn);
        }
        else Body.Children.Add(Label(Loc.T("ModeHowServer"), 12, muted: true));

        Body.Children.Add(Section(Loc.T("About").ToUpper(Loc.Culture)));
        var exe = Environment.ProcessPath is { } p && File.Exists(p) ? File.GetLastWriteTime(p) : DateTime.Now;
        Body.Children.Add(Logo(44));
        Body.Children.Add(Label(Loc.F("AboutText", AppPaths.Version, Loc.Day(exe)), 12, muted: true));
        // The site as a link (opens in the browser).
        var site = Link("maxasoft.app", "https://maxasoft.app");
        var siteLine = new TextBlock { FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
        siteLine.Inlines.Add(site);
        Body.Children.Add(siteLine);

        // By hand only; the automatic update (in the service) stays quiet.
        var updateResult = Label("", 12, muted: true);
        Button? checkUpdates = null;
        checkUpdates = Btn(Loc.T("CheckUpdates"), async (_, _) =>
        {
            checkUpdates!.IsEnabled = false;
            updateResult.Text = Loc.T("UpdateChecking");
            var (ok, entry) = await new MaxaScan.Core.Update.Updater(AppPaths.UserDir, "MaxaScan").LookAsync();
            updateResult.Text = !ok ? Loc.T("UpdateFailed") : entry is null ? Loc.F("UpToDate", AppPaths.Version) : Loc.F("UpdateFound", entry.Version);
            if (entry is not null)
                try { using var go = EventWaitHandle.OpenExisting(MaxaScan.Core.Update.Updater.CheckNowEvent); go.Set(); }
                catch (Exception ex) when (ex is WaitHandleCannotBeOpenedException or UnauthorizedAccessException or IOException) { updateResult.Text = Loc.T("UpdateNoService"); }
            checkUpdates.IsEnabled = true;
        });
        checkUpdates.HorizontalAlignment = HorizontalAlignment.Left;
        checkUpdates.Margin = new Thickness(0, 8, 0, 4);
        Body.Children.Add(checkUpdates);
        Body.Children.Add(updateResult);

        var save = Btn(Loc.T("Save"), async (_, _) =>
        {
            Loc.Set(lang.SelectedValue as string);
            s.Language = Loc.Language;
            if (int.TryParse(threshold.Text, out var t)) s.ThresholdPercent = Math.Clamp(t, 1, 90);
            keys[current] = key.Password;
            models[current] = model.Text;
            foreach (var pr in AiSearch.Providers)
            {
                s.SetKey(pr.Id, keys[pr.Id]);
                s.SetModel(pr.Id, models[pr.Id]);
            }
            s.AiProvider = current;
            s.RunInTray = tray.IsChecked == true;
            s.Save();
            if (source is ScanEngine local)
            {
                var ss = local.Settings;
                ss.ThresholdPercent = s.ThresholdPercent;
                local.Settings = ss;
            }
            else if (serverThreshold.IsEnabled && int.TryParse(serverThreshold.Text, out var st))
            {
                try
                {
                    var ss = await source.GetSettingsAsync();
                    ss.ThresholdPercent = Math.Clamp(st, 1, 90);
                    await source.SetSettingsAsync(ss);
                }
                catch (Exception ex) { Dialogs.Info(this, Loc.T("Error"), MainWindow.ErrorText(ex)); }
            }
            DialogResult = true;
        }, primary: true);
        var cancel = Btn(Loc.T("Cancel"), (_, _) => Close());
        cancel.IsCancel = true;
        Body.Children.Add(Row(save, cancel));
        UseScroll();
    }

    public sealed class ModeInfo
    {
        public string Mode { get; set; } = "normal";
    }

    /// <summary>A pairing code needs administrator rights (it is kept by the service).</summary>
    public static void NewCode(Window owner, string serviceExe)
    {
        var file = Path.Combine(Path.GetTempPath(), $"maxascan-code-{Guid.NewGuid():N}.txt");
        try
        {
            using var p = Process.Start(new ProcessStartInfo(serviceExe, $"--new-code \"{file}\"") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            p?.WaitForExit(20000);
            if (!File.Exists(file)) return;
            var lines = File.ReadAllLines(file);
            File.Delete(file);
            Dialogs.Info(owner, Loc.T("ServerCodeShow"), Loc.F("ServerCodeText", lines.ElementAtOrDefault(0) ?? "", lines.ElementAtOrDefault(1) ?? "", lines.ElementAtOrDefault(2) ?? ""));
        }
        catch (System.ComponentModel.Win32Exception) { }
    }
}

// ---------------- Warning (toast) ----------------

/// <summary>The warning in the corner of the screen, as in the vision: title, free space, growth, when it was received.</summary>
public sealed class ToastWindow : Window
{
    public ToastWindow(AlertDto a, string machine, bool whileOff, Action show, Action later)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        var border = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x1A, 0x1E, 0x27)), BorderBrush = DarkWindow.R("Edge"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 14, 16, 14),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, Opacity = 0.5, ShadowDepth = 4 },
            Margin = new Thickness(12),
        };
        var p = new StackPanel();
        var head = new DockPanel();
        var icon = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(7), Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x1E, 0x1A)), Margin = new Thickness(0, 0, 10, 0) };
        icon.Child = new TextBlock { Text = "!", Foreground = DarkWindow.R("Bad"), FontWeight = FontWeights.Bold, FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        head.Children.Add(icon);
        head.Children.Add(new TextBlock { Text = Loc.F("LowSpaceTitle", machine), FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = DarkWindow.R("Fg"), VerticalAlignment = VerticalAlignment.Center });
        p.Children.Add(head);
        var pct = a.Total > 0 ? (int)Math.Round(a.Free * 100.0 / a.Total) : 0;
        var text = Loc.F("LowSpaceText", a.Volume, Loc.Size(a.Free), pct, a.ThresholdPercent);
        if (a.GrowthPerDay > 0) text += " " + Loc.F("Growing", Loc.Size((long)a.GrowthPerDay));
        if (a.DaysLeft is { } d) text += " " + Loc.F("Forecast", Math.Max(0, (int)Math.Round(d)));
        p.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = DarkWindow.R("Fg"), Margin = new Thickness(38, 6, 0, 0), FontSize = 12.5 });
        p.Children.Add(new TextBlock
        {
            Text = whileOff ? Loc.F("WhileOff", Loc.Date(a.TimeUtc)) : Loc.Date(a.TimeUtc),
            Foreground = DarkWindow.R("Muted"), FontSize = 11.5, Margin = new Thickness(38, 6, 0, 0), TextWrapping = TextWrapping.Wrap,
        });
        var showBtn = DarkWindow.Btn(Loc.T("Show"), (_, _) => { Close(); show(); }, primary: true);
        var laterBtn = DarkWindow.Btn(Loc.T("Later"), (_, _) => { Close(); later(); });
        showBtn.Height = laterBtn.Height = 30;
        var row = DarkWindow.Row(showBtn, laterBtn);
        row.Margin = new Thickness(38, 12, 0, 0);
        p.Children.Add(row);
        border.Child = p;
        Content = border;
        Loaded += (_, _) =>
        {
            var wa = SystemParameters.WorkArea;
            Left = wa.Right - ActualWidth - 8;
            Top = wa.Bottom - ActualHeight - 8 - App.Current.ToastOffset(this);
        };
    }
}
