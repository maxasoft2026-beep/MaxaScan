using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MaxaScan.Core;
using MaxaScan.Core.Analysis;
using MaxaScan.Core.Infrastructure;
using MaxaScan.Core.Model;
using MaxaScan.Core.Remote;
using MaxaScan.Core.Scanning;

namespace MaxaScan.App;

public sealed class ListRow
{
    public NodeDto Node { get; init; } = new();
    public string Name { get; init; } = "";
    public string SizeText { get; init; } = "";
    public double BarWidth { get; init; }
    public string FilesText { get; init; } = "";
    public string ModifiedText { get; init; } = "";
    public Brush Swatch { get; init; } = Brushes.Gray;
}

public partial class MainWindow : Window
{
    private readonly UserSettings _settings;
    private readonly ScanEngine _local;
    private readonly List<RemoteSource> _remotes = new();
    private readonly Dictionary<IScanSource, SourceInfo?> _infos = new();
    private readonly Dictionary<IScanSource, string?> _errors = new();
    private IScanSource _source;
    private string? _volume;
    private string _path = "";
    private readonly Stack<string> _back = new();
    private NodeDto? _view;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private DateTime _nextInfo = DateTime.MinValue;
    private DateTime _nextAlerts = DateTime.UtcNow.AddSeconds(5);
    private DateTime _nextPurge = DateTime.UtcNow.AddMinutes(1);
    private string? _lastState;
    private string _cloudSig = "";
    private bool _loadingView;
    private readonly string? _scanOnStart;

    public ScanEngine LocalEngine => _local;
    public UserSettings Settings => _settings;

    public MainWindow(UserSettings settings, ScanEngine local, string? scanOnStart)
    {
        _settings = settings;
        _local = local;
        _source = local;
        _scanOnStart = scanOnStart;
        InitializeComponent();
        LangBox.ItemsSource = Loc.Languages;
        LangBox.SelectedValue = Loc.Language;
        LoadRemotes();
        Tiles.Opened += Open;
        Sun.Opened += Open;
        Tiles.ContextRequested += (n, p) => ShowMenu(n, Tiles);
        Sun.ContextRequested += (n, p) => ShowMenu(n, Sun);
        List.ContextMenuOpening += (_, e) =>
        {
            if (List.SelectedItem is ListRow r && !r.Node.IsOther) ShowMenu(r.Node, List);
            e.Handled = true;
        };
        SearchBox.TextChanged += (_, _) => SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _timer.Tick += async (_, _) => await TickAsync();
        Loaded += async (_, _) => await StartAsync();
        RestorePlacement();
        Closing += (_, _) => SavePlacement();
    }

    // ---------- start, texts ----------

    private bool _started;

    public async Task StartAsync()
    {
        if (_started) return;
        _started = true;
        ApplyTexts();
        if (_settings.LastSource is { } ls && _remotes.FirstOrDefault(r => r.Server.Id.ToString() == ls) is { } rs) _source = rs;
        _volume = _settings.LastVolume;
        await RefreshInfosAsync(all: true);
        if (_scanOnStart is { Length: > 0 } scan)
        {
            _source = _local;
            _volume = scan;
            _path = "";
            await _local.ScanAsync(scan).ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(true);
        }
        await SelectAsync(_source, _volume);
        _timer.Start();
    }

    public void ApplyTexts()
    {
        ScanButton.Content = Loc.T("Scan");
        GrewButton.Content = Loc.T("Grew");
        OwnersButton.Content = Loc.T("Owners");
        CleanButton.Content = Loc.T("Clean");
        QuarantineButton.Content = Loc.T("Quarantine");
        ViewTiles.Content = Loc.T("Tiles");
        ViewSun.Content = Loc.T("Sun");
        ViewList.Content = Loc.T("List");
        SearchHint.Text = Loc.T("SearchHint");
        SettingsButton.ToolTip = Loc.T("Settings");
        AddServerButton.Content = Loc.T("AddServer");
        PairCodeButton.Content = Loc.T("PairCodeSide");
        // On a server (installed as "Server" or "Both"): the pairing code is one click away, not deep in Settings.
        var mode = JsonStore.LoadOrNew<SettingsWindow.ModeInfo>(System.IO.Path.Combine(AppContext.BaseDirectory, "install.json")).Mode;
        PairCodeButton.Visibility = mode != "normal" && System.IO.File.Exists(ServiceExe) ? Visibility.Visible : Visibility.Collapsed;
        GrewTitle.Text = Loc.T("GrewSince");
        TypesTitle.Text = Loc.T("FileTypes");
        AdminText.Text = Loc.T("NoAdmin");
        AdminButton.Content = Loc.T("RunAsAdmin");
        BackButton.ToolTip = Loc.T("Back");
        ColName.Header = Loc.T("ColName");
        ColSize.Header = Loc.T("ColSize");
        ColShare.Header = Loc.T("ColShare");
        ColFiles.Header = Loc.T("ColFiles");
        ColModified.Header = Loc.T("ColModified");
        LangBox.SelectedValue = Loc.Language;
        App.Current.TrayTexts();
        StatusVersion.Text = "MaxaScan " + AppPaths.Version;
        SetViewButtons();
        ShowFree();
        if (Toolbar.ActualWidth > 0) FitToolbar();
        BuildSources();
        UpdateTitle();
    }

    private void Toolbar_SizeChanged(object sender, SizeChangedEventArgs e) => FitToolbar();

    private void FitToolbar()
    {
        var any = new Size(double.PositiveInfinity, double.PositiveInfinity);
        ToolsLeft.Measure(any);
        ToolsRight.Measure(any);
        System.Windows.Controls.Grid.SetRow(ToolsRight, ToolsLeft.DesiredSize.Width + ToolsRight.DesiredSize.Width > Toolbar.ActualWidth ? 1 : 0);
    }

    private void SetViewButtons()
    {
        ViewTiles.IsChecked = _settings.View == "tiles";
        ViewSun.IsChecked = _settings.View == "sun";
        ViewList.IsChecked = _settings.View == "list";
        Tiles.Visibility = _settings.View == "tiles" ? Visibility.Visible : Visibility.Collapsed;
        Sun.Visibility = _settings.View == "sun" ? Visibility.Visible : Visibility.Collapsed;
        List.Visibility = _settings.View == "list" ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- the computers on the left ----------

    private IEnumerable<IScanSource> Sources => new IScanSource[] { _local }.Concat(_remotes);

    private static string ServiceExe => System.IO.Path.Combine(AppContext.BaseDirectory, "MaxaScan.Service.exe");

    private void PairCode_Click(object sender, RoutedEventArgs e) => SettingsWindow.NewCode(this, ServiceExe);

    private string _remotesLog = "";

    /// <summary>
    /// The paired servers from servers.json. Read again on every refresh, so a start that missed one (or all) of them
    /// puts itself right; logged when something is different from the last time.
    /// </summary>
    private void LoadRemotes()
    {
        string line;
        try
        {
            var list = ClientStore.Load().Servers;
            foreach (var s in list)
                if (_remotes.All(r => r.Server.Id != s.Id)) _remotes.Add(new RemoteSource(s, () => ClientStore.Certificate));
            line = $"servers: {list.Count} in {ClientStore.ServersFile}, shown {_remotes.Count}";
        }
        catch (Exception ex) { line = "servers: " + ex; }
        if (line != _remotesLog) App.Log(line);
        _remotesLog = line;
    }

    private async Task RefreshInfosAsync(bool all)
    {
        if (all) LoadRemotes();
        var tasks = (all ? Sources : new[] { _source }).Select(async s =>
        {
            try
            {
                _infos[s] = await s.InfoAsync();
                _errors[s] = null;
            }
            catch (Exception ex)
            {
                _errors[s] = ErrorText(ex);
                if (!_infos.ContainsKey(s)) _infos[s] = null;
            }
        });
        await Task.WhenAll(tasks);
        BuildSources();
        UpdateStatus();
    }

    private void BuildSources()
    {
        SourcesPanel.Children.Clear();
        AddHeader(Loc.T("ThisComputer"), 0);
        AddVolumes(_local, network: false);
        if (_infos.GetValueOrDefault(_local)?.Volumes.Any(v => v.Network is not null) == true)
        {
            AddHeader(Loc.T("NetworkDrives"), 22);
            AddVolumes(_local, network: true);
        }
        if (_remotes.Count > 0) AddHeader(Loc.T("Servers"), 22);
        foreach (var r in _remotes)
        {
            var name = new TextBlock { Text = r.DisplayName, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 6, 0, 6) };
            var row = new DockPanel();
            var dot = new Ellipse8(_errors.GetValueOrDefault(r) is null && _infos.GetValueOrDefault(r) is not null ? (Brush)FindResource("Ok") : (Brush)FindResource("Bad"));
            row.Children.Add(dot);
            row.Children.Add(name);
            row.ContextMenu = new ContextMenu();
            var remove = new MenuItem { Header = Loc.T("RemoveServer") };
            remove.Click += (_, _) => RemoveServer(r);
            row.ContextMenu.Items.Add(remove);
            SourcesPanel.Children.Add(row);
            if (_errors.GetValueOrDefault(r) is { } err)
                SourcesPanel.Children.Add(new TextBlock { Text = err, Foreground = (Brush)FindResource("Muted"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 6) });
            AddVolumes(r, network: false);
        }
        AdminBox.Visibility = !new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator) && (_infos.GetValueOrDefault(_local)?.Volumes.Any(v => v.FileSystem == "NTFS" && v.Network is null) ?? true)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddHeader(string text, double top) =>
        SourcesPanel.Children.Add(new TextBlock
        {
            Text = text, Foreground = (Brush)FindResource("Muted"), FontSize = 11, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(2, top, 0, 8),
        });

    private void AddVolumes(IScanSource source, bool network)
    {
        if (_infos.GetValueOrDefault(source) is not { } info) return;
        foreach (var v in info.Volumes.Where(v => v.Network is not null == network))
        {
            var selected = ReferenceEquals(source, _source) && string.Equals(v.Id, _volume, StringComparison.OrdinalIgnoreCase);
            var used = v.Total > 0 ? (double)(v.Total - v.Free) / v.Total : 0;
            var pct = (int)Math.Round(used * 100);
            var low = v.Total > 0 && v.Free * 100.0 / v.Total < _settings.ThresholdPercent;
            var card = new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10, 12, 12), Margin = new Thickness(0, 0, 0, 8),
                Background = (Brush)FindResource(selected ? "CardHi" : "Card"),
                BorderBrush = selected ? (Brush)FindResource("Accent") : (Brush)FindResource("Line"),
                BorderThickness = new Thickness(1), Cursor = Cursors.Hand,
            };
            var stack = new StackPanel();
            var head = new DockPanel();
            var label = v.Label.Length > 0 ? $"{v.Label} ({v.Id})" : v.Id;
            head.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            stack.Children.Add(head);
            var bar = new Grid { Height = 6, Margin = new Thickness(0, 8, 0, 6) };
            bar.Children.Add(new Border { Background = (Brush)FindResource("Line"), CornerRadius = new CornerRadius(3) });
            var fill = new Border
            {
                Background = low ? (Brush)FindResource("Bad") : pct > 80 ? (Brush)FindResource("Warn") : (Brush)FindResource("Ok"),
                CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left,
            };
            bar.Children.Add(fill);
            bar.SizeChanged += (_, e) => fill.Width = Math.Max(0, e.NewSize.Width * used);
            stack.Children.Add(bar);
            var line = v.State == "scanning" ? Loc.F("Scanning", (int)(v.Progress * 100))
                : v.Checking ? Loc.T("NetChecking")
                : v.Offline ? Loc.T("NetOffline")
                : v.Cloud is not null ? CloudCardLine(v)
                : v.Total > 0 ? Loc.F("FreeOf", pct, Loc.Size(v.Free)) : v.FileSystem;
            stack.Children.Add(new TextBlock
            {
                Text = line, Foreground = (Brush)FindResource(low ? "Bad" : "Muted"), FontSize = 12,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = v.CloudPlaces is { Count: > 0 } pl ? string.Join("\n", pl.Select(x => x.Path)) : null,
            });
            if (v.Network is { Length: > 0 } share)
                stack.Children.Add(new TextBlock
                {
                    Text = share, ToolTip = share, Foreground = (Brush)FindResource("Muted"), FontSize = 11,
                    TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0),
                });
            if (v.Offline || v.Checking) stack.Opacity = 0.6;
            card.Child = stack;
            var src = source;
            var vol = v.Id;
            card.MouseLeftButtonUp += async (_, _) => await SelectAsync(src, vol);
            SourcesPanel.Children.Add(card);
        }
    }

    private sealed class Ellipse8 : System.Windows.Shapes.Shape
    {
        public Ellipse8(Brush fill)
        {
            Fill = fill;
            Width = 8;
            Height = 8;
            Margin = new Thickness(2, 0, 8, 0);
            VerticalAlignment = VerticalAlignment.Center;
        }
        protected override Geometry DefiningGeometry => new EllipseGeometry(new Point(4, 4), 4, 4);
    }

    // ---------- choosing a drive and showing it ----------

    private VolumeInfo? CurrentVolume =>
        _infos.GetValueOrDefault(_source)?.Volumes.FirstOrDefault(v => string.Equals(v.Id, _volume, StringComparison.OrdinalIgnoreCase));

    private async Task SelectAsync(IScanSource source, string? volume)
    {
        _source = source;
        var info = _infos.GetValueOrDefault(source);
        if (volume is null || info?.Volumes.All(v => !string.Equals(v.Id, volume, StringComparison.OrdinalIgnoreCase)) == true)
            volume = info?.Volumes.FirstOrDefault(v => v.State == "ready")?.Id ?? info?.Volumes.FirstOrDefault()?.Id;
        if (!string.Equals(volume, _volume, StringComparison.OrdinalIgnoreCase) || _path.Length == 0)
        {
            _path = CurrentRoot(volume);
            _back.Clear();
        }
        _volume = volume;
        _settings.LastSource = source is RemoteSource r ? r.Server.Id.ToString() : null;
        _settings.LastVolume = volume;
        BuildSources();
        await LoadViewAsync();
    }

    private string CurrentRoot(string? volume)
    {
        var v = _infos.GetValueOrDefault(_source)?.Volumes.FirstOrDefault(x => string.Equals(x.Id, volume, StringComparison.OrdinalIgnoreCase));
        return v?.Root ?? (volume is { Length: 2 } ? volume + "\\" : volume ?? "");
    }

    private async Task LoadViewAsync()
    {
        if (_loadingView) return;
        _loadingView = true;
        try
        {
            UpdateTitle();
            var v = CurrentVolume;
            _lastState = v?.State;
            if (v?.Cloud is not null && v.State != "scanning")
            {
                ShowCloud(v);
                return;
            }
            if (v is null || v.State != "ready" && v.ScannedUtc is null)
            {
                ShowEmpty(v);
                return;
            }
            var src = _source;
            var vol = v.Id;
            var path = _path;
            var view = await src.ViewAsync(vol, path, 3, 0.004);
            if (view is null && path != v.Root)
            {
                _path = v.Root;
                view = await src.ViewAsync(vol, _path, 3, 0.004);
            }
            if (!ReferenceEquals(src, _source)) return;
            _view = view;
            EmptyPanel.Visibility = Visibility.Collapsed;
            Tiles.Root = view;
            Sun.Root = view;
            FillList(view);
            BuildCrumbs(v);
            PathTotal.Text = view is null ? "" : Loc.F("UsedOf", Loc.Size(view.Size), Loc.Size(v.Total)) + " · " + Loc.F("Files", view.Files);
            _ = LoadSideAsync(src, v);
        }
        catch (Exception ex)
        {
            ShowError(ex);
        }
        finally { _loadingView = false; }
    }

    /// <summary>Short line for the card of a cloud drive: on which drives its files are ("Google Drive · on E:, C:").</summary>
    private static string CloudCardLine(VolumeInfo v)
    {
        var letters = (v.CloudPlaces ?? []).Select(p => p.Path.Length >= 2 ? p.Path[..2].ToUpperInvariant() : p.Path).Distinct().ToList();
        return letters.Count > 0 ? Loc.F("CloudCardMirror", v.Cloud!, string.Join(", ", letters)) : Loc.F("CloudCard", v.Cloud!);
    }

    /// <summary>The local drive that holds a folder (not a cloud drive).</summary>
    private VolumeInfo? LocalVolumeOf(string path) =>
        _infos.GetValueOrDefault(_local)?.Volumes
            .Where(x => x.Cloud is null && x.Network is null && path.StartsWith(x.Root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.Root.Length).FirstOrDefault();

    private VolumeInfo? NetworkVolumeOf(string path) =>
        _infos.GetValueOrDefault(_local)?.Volumes.FirstOrDefault(x => x.Network is not null && path.StartsWith(x.Root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));

    private string CloudSignature(VolumeInfo v) =>
        string.Join("|", (v.CloudPlaces ?? []).Select(p => LocalVolumeOf(p.Path) is { } lv ? $"{lv.Id}:{lv.State}:{lv.ScannedUtc?.Ticks}:{(int)(lv.Progress * 20)}" : "-"));

    /// <summary>
    /// A cloud drive: every place on this computer the cloud keeps in sync, found by the program itself
    /// (the mirrored My Drive and folders from elsewhere), with their sizes once scanned and a button to open each.
    /// "Scan" scans the drives that hold them.
    /// </summary>
    private async void ShowCloud(VolumeInfo v)
    {
        ShowEmpty(null);
        _cloudSig = CloudSignature(v);
        var places = v.CloudPlaces ?? [];
        if (places.Count == 0 || _source is not ScanEngine)
        {
            EmptyText.Text = Loc.F("CloudStream", v.Root, v.Cloud!);
            EmptyButton.Content = Loc.T("Scan");
            EmptyButton.Tag = null;
            EmptyButton.Visibility = Visibility.Visible;
            return;
        }
        EmptyText.Text = Loc.F("CloudPlaces", v.Root, v.Cloud!);
        var list = new StackPanel { Margin = new Thickness(0, 14, 0, 0), MinWidth = 460 };
        var scanning = false;
        var notScanned = false;
        foreach (var p in places)
        {
            var lv = LocalVolumeOf(p.Path);
            string sizeText;
            if (lv is null) sizeText = "";
            else if (lv.State == "scanning") { sizeText = Loc.F("Scanning", (int)(lv.Progress * 100)); scanning = true; }
            else if (lv.State == "ready" || lv.ScannedUtc is not null)
            {
                NodeDto? node = null;
                try { node = await _source.ViewAsync(lv.Id, p.Path, 0, 1); } catch { }
                sizeText = node is null ? "" : $"{Loc.Size(node.Size)} · {Loc.F("Files", node.Files)}";
            }
            else { sizeText = Loc.T("NotScanned"); notScanned = true; }

            var row = new Border
            {
                Background = (Brush)FindResource("Card"), BorderBrush = (Brush)FindResource("Line"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 8, 8), Margin = new Thickness(0, 0, 0, 6),
            };
            var dock = new DockPanel();
            var open = new Button { Content = Loc.T("CloudOpenShort"), Style = (Style)FindResource("Flat"), Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Tag = p.Path };
            open.Click += async (_, _) => await OpenPlaceAsync(p.Path);
            DockPanel.SetDock(open, Dock.Right);
            dock.Children.Add(open);
            var size = new TextBlock { Text = sizeText, Foreground = (Brush)FindResource("Muted"), FontSize = 12, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(size, Dock.Right);
            dock.Children.Add(size);
            var texts = new StackPanel();
            texts.Children.Add(new TextBlock { Text = p.Kind == "drive" ? Loc.F("CloudMyDrive", p.Title) : p.Title, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Fg") });
            texts.Children.Add(new TextBlock { Text = p.Path, Foreground = (Brush)FindResource("Muted"), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis });
            dock.Children.Add(texts);
            row.Child = dock;
            list.Children.Add(row);
        }
        // Built again on every refresh: take the old list away first.
        foreach (var old in EmptyPanel.Children.OfType<StackPanel>().Where(x => x.Tag as string == "cloud").ToList()) EmptyPanel.Children.Remove(old);
        list.Tag = "cloud";
        EmptyPanel.Children.Insert(EmptyPanel.Children.IndexOf(EmptyText) + 1, list);
        EmptyButton.Content = Loc.T(scanning ? "CloudScanning" : notScanned ? "CloudScanAll" : "CloudRescanAll");
        EmptyButton.Tag = null;
        EmptyButton.IsEnabled = !scanning;
        EmptyButton.Visibility = Visibility.Visible;
    }

    /// <summary>Opens a synced folder on its drive (scanned first if needed).</summary>
    private async Task OpenPlaceAsync(string path)
    {
        var vol = LocalVolumeOf(path);
        if (vol is null) return;
        await SelectAsync(_local, vol.Id);
        _back.Clear();
        _path = path;
        if (CurrentVolume?.State == "ready") await LoadViewAsync();
        else Scan_Click(this, new RoutedEventArgs());
    }

    /// <summary>Scans every drive that holds a place of the cloud drive.</summary>
    private async Task ScanCloudPlacesAsync(VolumeInfo v)
    {
        foreach (var id in (v.CloudPlaces ?? []).Select(p => LocalVolumeOf(p.Path)?.Id).OfType<string>().Distinct())
            _ = _source.ScanAsync(id);
        await Task.Delay(300);
        await RefreshInfosAsync(all: false);
        if (CurrentVolume is { Cloud: not null } cv) ShowCloud(cv);
    }

    private async void EmptyButton_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentVolume is { Cloud: not null, CloudPlaces.Count: > 0 } cv && _source is ScanEngine)
        {
            await ScanCloudPlacesAsync(cv);
            return;
        }
        Scan_Click(sender, e);
    }

    private void ShowEmpty(VolumeInfo? v)
    {
        EmptyButton.Visibility = Visibility.Collapsed;
        EmptyButton.IsEnabled = true;
        foreach (var old in EmptyPanel.Children.OfType<StackPanel>().Where(x => x.Tag as string == "cloud").ToList()) EmptyPanel.Children.Remove(old);
        Tiles.Root = null;
        Sun.Root = null;
        List.ItemsSource = null;
        Crumbs.Children.Clear();
        PathTotal.Text = "";
        EmptyPanel.Visibility = Visibility.Visible;
        if (v?.State == "scanning")
        {
            EmptyText.Text = Loc.F("Scanning", (int)(v.Progress * 100));
            ScanProgress.Visibility = Visibility.Visible;
            ScanProgress.Value = v.Progress;
        }
        else
        {
            EmptyText.Text = v?.Error == "network-offline" || v is { Offline: true } ? Loc.F("NetOfflineText", v.Id, v.Network ?? "")
                : v?.Error is { } e ? Loc.T("Error") + ": " + e
                : v?.Network is not null ? Loc.T("NetNotScanned") : Loc.T("NotScanned");
            ScanProgress.Visibility = Visibility.Collapsed;
        }
        GrewPanel.Children.Clear();
        TypesPanel.Children.Clear();
        _canFree = null;
        _freeNetwork = false;
        ShowFree();
        ForecastBox.Visibility = Visibility.Collapsed;
    }

    private void BuildCrumbs(VolumeInfo v)
    {
        Crumbs.Children.Clear();
        var root = v.Root.TrimEnd('\\');
        var rel = _path.Length > v.Root.Length ? _path[v.Root.Length..].Trim('\\') : "";
        var parts = new List<(string Text, string Path)> { (_source is RemoteSource ? $"{_source.DisplayName} · {root}" : root, v.Root) };
        var acc = v.Root.TrimEnd('\\');
        foreach (var p in rel.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            acc += "\\" + p;
            parts.Add((p, acc));
        }
        for (var i = 0; i < parts.Count; i++)
        {
            var last = i == parts.Count - 1;
            var t = new TextBlock
            {
                Text = parts[i].Text, FontSize = 14, Foreground = (Brush)FindResource(last ? "Fg" : "Muted"),
                FontWeight = last ? FontWeights.SemiBold : FontWeights.Normal, Cursor = last ? null : Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,
            };
            var target = parts[i].Path;
            if (!last) t.MouseLeftButtonUp += async (_, _) => await GoAsync(target);
            Crumbs.Children.Add(t);
            if (!last) Crumbs.Children.Add(new TextBlock { Text = "  ›  ", Foreground = (Brush)FindResource("Muted"), FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        }
        BackButton.IsEnabled = _back.Count > 0;
    }

    private void FillList(NodeDto? view)
    {
        if (view?.Children is null) { List.ItemsSource = null; return; }
        var max = Math.Max(1, view.Children.Max(c => c.Size));
        List.ItemsSource = view.Children.OrderByDescending(c => c.Size).Select(c => new ListRow
        {
            Node = c,
            Name = c.IsOther ? Loc.F("Other", c.Name.Trim('(', ')')) : c.Name + (c.IsDir ? "\\" : ""),
            SizeText = Loc.Size(c.Size),
            BarWidth = 150.0 * c.Size / max,
            FilesText = c.IsDir ? c.Files.ToString("N0", Loc.Culture) : "",
            ModifiedText = Loc.Date(c.Modified),
            Swatch = Palette.Brush(Palette.Of(c.IsOther ? 0 : c.Category)),
        }).ToList();
    }

    private long? _canFree;
    private bool _freeNetwork;

    private void ShowFree()
    {
        FreeTitle.Text = _canFree is { } can ? $"{Loc.T("CanFree")} ≈ {Loc.Size(can)}" : Loc.T("CanFree");
        FreeText.Text = Loc.T(_freeNetwork ? "NetNoHidden" : "CanFreeText");
    }

    private async Task LoadSideAsync(IScanSource src, VolumeInfo v)
    {
        try
        {
            var types = src.TypesAsync(v.Id, _path);
            var growth = src.GrowthAsync(v.Id);
            var forecast = src.ForecastAsync(v.Id);
            var t = await types;
            if (!ReferenceEquals(src, _source)) return;
            FillTypes(t);
            var g = await growth;
            Tiles.SetGrowth(g);
            FillGrowth(g);
            var f = await forecast;
            if (f.DaysLeft is { } days && days < 3650)
            {
                ForecastBox.Visibility = Visibility.Visible;
                ForecastText.Text = Loc.F("ForecastLine", Math.Max(0, (int)Math.Round(days)), Loc.Size((long)f.GrowthPerDay));
            }
            else ForecastBox.Visibility = Visibility.Collapsed;
            var hidden = await src.HiddenAsync(v.Id);
            if (!ReferenceEquals(src, _source)) return;
            var can = hidden.Where(h => h.Kind is "recycle" or "temp" or "wucache" or "shadow").Sum(h => h.Size);
            _canFree = v.Network is null ? can : null;
            _freeNetwork = v.Network is not null;
            ShowFree();
        }
        catch (Exception ex)
        {
            StatusText.Text = ErrorText(ex);
        }
    }

    private void FillTypes(List<TypeUsage> types)
    {
        TypesPanel.Children.Clear();
        var total = Math.Max(1, types.Sum(t => t.Size));
        foreach (var t in types.Where(t => t.Size > 0).OrderByDescending(t => t.Size).Take(8))
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
            var sw = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(2), Background = Palette.Brush(Palette.Of(t.Category)), Margin = new Thickness(0, 0, 10, 0) };
            row.Children.Add(sw);
            var size = new TextBlock { Text = $"{Loc.Size(t.Size)}  {100.0 * t.Size / total:0}%", Foreground = (Brush)FindResource("Muted"), FontSize = 12 };
            DockPanel.SetDock(size, Dock.Right);
            row.Children.Add(size);
            row.Children.Add(new TextBlock { Text = Loc.Cat(t.Category), FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = Loc.Cat(t.Category), Margin = new Thickness(0, 0, 8, 0) });
            TypesPanel.Children.Add(row);
        }
    }

    private void FillGrowth(GrowthReport g)
    {
        GrewPanel.Children.Clear();
        if (g.SinceUtc is null)
        {
            GrewPanel.Children.Add(new TextBlock { Text = Loc.T("GrewNone"), Foreground = (Brush)FindResource("Muted"), FontSize = 12, TextWrapping = TextWrapping.Wrap });
            return;
        }
        foreach (var i in g.Items.Take(6))
        {
            var card = new Border
            {
                Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 0, 0, 6), CornerRadius = new CornerRadius(8),
                Background = (Brush)FindResource("Card"), BorderBrush = new SolidColorBrush(Color.FromRgb(0x5A, 0x3E, 0x22)), BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
            };
            var dp = new DockPanel();
            var d = new TextBlock { Text = "+" + Loc.Size(i.Delta), Foreground = (Brush)FindResource("Warn"), FontWeight = FontWeights.SemiBold, FontSize = 12.5 };
            DockPanel.SetDock(d, Dock.Right);
            dp.Children.Add(d);
            dp.Children.Add(new TextBlock { Text = i.Path, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = i.Path });
            card.Child = dp;
            var target = i.Path;
            card.MouseLeftButtonUp += async (_, _) => await GoAsync(target);
            GrewPanel.Children.Add(card);
        }
        GrewPanel.Children.Add(new TextBlock
        {
            Text = Loc.F("GrewTotal", Loc.Date(g.SinceUtc.Value)) + ": " + (g.TotalDelta >= 0 ? "+" : "") + Loc.Size(g.TotalDelta),
            Foreground = (Brush)FindResource("Muted"), FontSize = 12, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap,
        });
    }

    private void UpdateTitle()
    {
        var v = CurrentVolume;
        var where = _source is RemoteSource ? $"{_source.DisplayName} ({Loc.T("ServerWord")})" : Environment.MachineName;
        TitleWhere.Text = v is null ? "— " + where : $"— {where} · {v.Root}";
        TitleScan.Text = v?.ScannedUtc is { } t
            ? Loc.F("LastScan", Loc.Ago(t), v.Method == "MFT" ? "MFT" : Loc.T("OrdinaryWord"))
            : "";
    }

    private void UpdateStatus()
    {
        var v = CurrentVolume;
        var remote = _source as RemoteSource;
        if (remote is not null)
        {
            var ok = _errors.GetValueOrDefault(remote) is null;
            StatusDot.Fill = (Brush)FindResource(ok ? "Ok" : "Bad");
            StatusAgent.Text = Loc.F(ok ? "AgentOk" : "AgentDown", remote.DisplayName);
        }
        else
        {
            StatusDot.Fill = (Brush)FindResource("Ok");
            StatusAgent.Text = Environment.MachineName;
        }
        var parts = new List<string>();
        if (v is not null && v.Method.Length > 0)
        {
            parts.Add(v.Method == "MFT" ? Loc.T("MethodMft") : Loc.T("MethodWalk"));
            if (v.ScanSeconds > 0) parts.Add(Loc.F("ScanTook", v.Files, v.ScanSeconds));
        }
        parts.Add(Loc.F("Threshold", _settings.ThresholdPercent));
        if (remote?.LastVersion is { Length: > 0 } rv && rv != AppPaths.Version) parts.Add(Loc.F("VersionDiff", rv, AppPaths.Version));
        StatusText.Text = string.Join(" · ", parts);
    }

    // ---------- timer: progress, info, alerts ----------

    private async Task TickAsync()
    {
        _timer.Stop();
        try
        {
            var scanning = Sources.Any(s => _infos.GetValueOrDefault(s)?.Volumes.Any(v => v.State == "scanning" || v.Checking) == true);
            if (scanning || DateTime.UtcNow >= _nextInfo)
            {
                await RefreshInfosAsync(all: !scanning || DateTime.UtcNow >= _nextInfo);
                if (DateTime.UtcNow >= _nextInfo) _nextInfo = DateTime.UtcNow.AddSeconds(30);
                var v = CurrentVolume;
                if (v?.State == "scanning") ShowEmpty(v);
                else if (v is not null && v.State != _lastState) await LoadViewAsync();
                else if (v?.Cloud is not null && CloudSignature(v) != _cloudSig) ShowCloud(v);
                _lastState = v?.State;
                UpdateTitle();
            }
            // What is deleted in this window has its own quarantine; the service looks only after the server's one.
            if (DateTime.UtcNow >= _nextPurge)
            {
                _nextPurge = DateTime.UtcNow.AddHours(6);
                _ = Task.Run(() =>
                {
                    try { if (_local.Quarantine.Purge() is > 0 and var n) App.Log($"quarantine: {n} expired, deleted for good"); }
                    catch (Exception ex) { App.Log("quarantine: " + ex.Message); }
                });
            }
            if (DateTime.UtcNow >= _nextAlerts)
            {
                _nextAlerts = DateTime.UtcNow.AddSeconds(60);
                await CheckAlertsAsync();
            }
        }
        catch (Exception ex) { StatusText.Text = ErrorText(ex); }
        finally { _timer.Start(); }
    }

    /// <summary>
    /// Warnings: from every paired server (its queue keeps them while the laptop is off) and from this computer.
    /// A warning is shown once; the last one seen is remembered per server.
    /// </summary>
    public async Task CheckAlertsAsync()
    {
        var list = ClientStore.Load();
        var changed = false;
        foreach (var r in _remotes)
        {
            try
            {
                var alerts = await r.AlertsAsync(r.Server.LastAlertId);
                foreach (var a in alerts.OrderBy(a => a.Id)) App.Current.ShowAlert(a, r);
                if (alerts.Count > 0)
                {
                    r.Server.LastAlertId = alerts.Max(a => a.Id);
                    if (list.Servers.FirstOrDefault(s => s.Id == r.Server.Id) is { } saved) { saved.LastAlertId = r.Server.LastAlertId; changed = true; }
                }
            }
            catch { }
        }
        if (changed) ClientStore.Save(list);
        foreach (var a in _local.Monitor.Check(_settings.ThresholdPercent)) App.Current.ShowAlert(a, null);
    }

    // ---------- navigation ----------

    private async void Open(NodeDto n)
    {
        if (!n.IsDir || n.IsOther) return;
        await GoAsync(n.Path);
    }

    private async Task GoAsync(string path)
    {
        if (string.Equals(path, _path, StringComparison.OrdinalIgnoreCase)) return;
        _back.Push(_path);
        _path = path;
        await LoadViewAsync();
    }

    private async void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_back.Count == 0) return;
        _path = _back.Pop();
        await LoadViewAsync();
    }

    protected override async void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton == MouseButton.XButton1 && _back.Count > 0)
        {
            _path = _back.Pop();
            await LoadViewAsync();
        }
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Back && !SearchBox.IsKeyboardFocusWithin && _back.Count > 0)
        {
            _path = _back.Pop();
            await LoadViewAsync();
        }
        else if (e.Key == Key.F5) await LoadViewAsync();
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) SearchBox.Focus();
    }

    private async void List_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (List.SelectedItem is ListRow r)
        {
            if (r.Node.IsDir && !r.Node.IsOther) await GoAsync(r.Node.Path);
            else if (!r.Node.IsDir && _source is ScanEngine) OpenPath(r.Node.Path, select: false);
        }
    }

    private async void View_Click(object sender, RoutedEventArgs e)
    {
        _settings.View = (string)((FrameworkElement)sender).Tag;
        SetViewButtons();
        await Task.CompletedTask;
    }

    // ---------- actions ----------

    private void ShowMenu(NodeDto n, FrameworkElement owner)
    {
        var menu = new ContextMenu();
        void Add(string text, Action a)
        {
            var mi = new MenuItem { Header = text };
            mi.Click += (_, _) => a();
            menu.Items.Add(mi);
        }
        if (n.IsDir) Add(Loc.T("ZoomIn"), () => Open(n));
        if (_source is ScanEngine)
        {
            Add(Loc.T("OpenFolder"), () => OpenPath(n.Path, select: true));
            if (!n.IsDir) Add(Loc.T("OpenFile"), () => OpenPath(n.Path, select: false));
        }
        Add(Loc.T("CopyPath"), () => { try { Clipboard.SetText(n.Path); } catch { } });
        menu.Items.Add(new Separator());
        // Ask the AI about this folder (for a file: the folder it is in).
        var folder = n.IsDir ? n.Path : System.IO.Path.GetDirectoryName(n.Path) ?? n.Path;
        Add(Loc.T("AskAiHere"), () => SearchWindow.ForFolder(this, _source, CurrentVolume?.Id, folder.TrimEnd('\\')).Show());
        menu.Items.Add(new Separator());
        Add(Loc.T("Delete"), async () => await DeleteAsync(new List<NodeDto> { n }));
        menu.PlacementTarget = owner;
        menu.IsOpen = true;
    }

    private static void OpenPath(string path, bool select)
    {
        try
        {
            if (select) Process.Start("explorer.exe", $"/select,\"{path}\"");
            else Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch { }
    }

    public async Task DeleteAsync(List<NodeDto> nodes)
    {
        var days = (await _source.GetSettingsAsync()).QuarantineDays;
        var names = string.Join("\n", nodes.Take(8).Select(n => n.Path)) + (nodes.Count > 8 ? $"\n… +{nodes.Count - 8}" : "");
        var size = Loc.Size(nodes.Sum(n => n.Size));
        var text = Loc.F("DeleteAsk", names, size, days);
        var clouds = nodes.Select(n => Core.Cleanup.CloudFolders.CloudOf(n.Path)).Where(c => c is not null).Distinct().ToList();
        if (clouds.Count > 0) text += "\n\n⚠ " + Loc.F("DeleteCloud", string.Join(", ", clouds));
        var shared = _source is ScanEngine && nodes.Any(n => NetworkVolumeOf(n.Path) is not null);
        if (shared) text += "\n\n⚠ " + Loc.T("DeleteNetwork");
        if (!Dialogs.Confirm(this, Loc.T("DeleteTitle"), text, danger: clouds.Count > 0 || shared)) return;
        try
        {
            var r = await _source.DeleteAsync(nodes.Select(n => n.Path).ToList(), $"{Environment.UserName} @ {Environment.MachineName}");
            StatusText.Text = Loc.F("DeleteDone", r.Done.Count, r.Failed.Count);
            if (r.Failed.Count > 0) Dialogs.Info(this, Loc.T("DeleteTitle"), Loc.F("DeleteFailed", string.Join("\n", r.Failed.Take(10))));
            await RefreshInfosAsync(all: false);
            await LoadViewAsync();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (_volume is null) return;
        // A cloud drive: scan the folders where its files really are, not the virtual drive.
        if (CurrentVolume is { Cloud: not null, CloudPlaces.Count: > 0 } cv && _source is ScanEngine)
        {
            try { await ScanCloudPlacesAsync(cv); } catch (Exception ex) { ShowError(ex); }
            return;
        }
        try
        {
            _ = _source.ScanAsync(_volume);
            await Task.Delay(300);
            await RefreshInfosAsync(all: false);
            ShowEmpty(CurrentVolume);
            _lastState = "scanning";
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void Admin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SavePlacement();
            _settings.Save();
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--scan {(CurrentVolume?.Network is null && _source is ScanEngine && _volume is { Length: 2 } ? _volume : "C:")} --elevated")
            {
                UseShellExecute = true, Verb = "runas",
            });
            App.Current.ExitApp();
        }
        catch (System.ComponentModel.Win32Exception) { /* the user said no */ }
    }

    private void Grew_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentVolume is not { } v) return;
        new GrowthWindow(this, _source, v).Show();
    }

    private void Owners_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentVolume is not { } v) return;
        new OwnersWindow(this, _source, v).Show();
    }

    private void Clean_Click(object sender, RoutedEventArgs e)
    {
        if (CurrentVolume is not { } v) return;
        new CleanWindow(this, _source, v).Show();
    }

    private void FreeBox_Click(object sender, MouseButtonEventArgs e) => Clean_Click(sender, e);

    private void Quarantine_Click(object sender, RoutedEventArgs e) => new QuarantineWindow(this, _source).Show();

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var text = SearchBox.Text.Trim().Trim('"');
        // A folder path (e.g. C:\Windows\Panther): open it in the view instead of searching names for it.
        if (System.Text.RegularExpressions.Regex.IsMatch(text, @"^([A-Za-z]:\\|\\\\)"))
        {
            _ = OpenPathInViewAsync(text);
            return;
        }
        new SearchWindow(this, _source, CurrentVolume?.Id, text).Show();
    }

    /// <summary>Opens a folder by its path on the shown computer (this one or a server).</summary>
    private async Task OpenPathInViewAsync(string path)
    {
        var p = path.TrimEnd('\\');
        if (p.Length == 2) p += "\\";
        var vol = _infos.GetValueOrDefault(_source)?.Volumes
            .Where(v => p.StartsWith(v.Root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(v => v.Root.Length).FirstOrDefault();
        if (vol is null) { StatusText.Text = Loc.F("PathNotFound", path); return; }
        if (vol.State != "ready" && vol.ScannedUtc is null) { StatusText.Text = Loc.F("PathNotScanned", vol.Id); return; }
        NodeDto? node = null;
        try { node = await _source.ViewAsync(vol.Id, p, 0, 1); } catch { }
        if (node is null) { StatusText.Text = Loc.F("PathNotFound", path); return; }
        await SelectAsync(_source, vol.Id);
        _back.Clear();
        _path = node.IsDir ? node.Path : System.IO.Path.GetDirectoryName(node.Path) ?? vol.Root;
        await LoadViewAsync();
        SearchBox.Text = "";
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var w = new SettingsWindow(this, _source);
        if (w.ShowDialog() == true)
        {
            ApplyTexts();
            UpdateStatus();
            _ = LoadViewAsync();
        }
    }

    private void Lang_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (LangBox.SelectedValue is not string chosen || chosen == Loc.Language) return;
        Loc.Set(chosen);
        _settings.Language = Loc.Language;
        _settings.Save();
        ApplyTexts();
        UpdateStatus();
        _ = LoadViewAsync();
    }

    private async void AddServer_Click(object sender, RoutedEventArgs e)
    {
        var w = new AddServerWindow(this);
        if (w.ShowDialog() != true || w.Result is null) return;
        var list = ClientStore.Load();
        list.Servers.RemoveAll(s => string.Equals(s.ServerThumbprint, w.Result.ServerThumbprint, StringComparison.OrdinalIgnoreCase));
        list.Servers.Add(w.Result);
        ClientStore.Save(list);
        _remotes.RemoveAll(r => string.Equals(r.Server.ServerThumbprint, w.Result.ServerThumbprint, StringComparison.OrdinalIgnoreCase));
        var rs = new RemoteSource(w.Result, () => ClientStore.Certificate);
        _remotes.Add(rs);
        await RefreshInfosAsync(all: true);
        await SelectAsync(rs, null);
    }

    private async void RemoveServer(RemoteSource r)
    {
        if (!Dialogs.Confirm(this, Loc.T("RemoveServer"), Loc.F("RemoveServerAsk", r.DisplayName))) return;
        var list = ClientStore.Load();
        list.Servers.RemoveAll(s => s.Id == r.Server.Id);
        ClientStore.Save(list);
        _remotes.Remove(r);
        _infos.Remove(r);
        if (ReferenceEquals(_source, r)) await SelectAsync(_local, null);
        else BuildSources();
    }

    /// <summary>Shows a server (from a warning's „Show“ button).</summary>
    public async Task ShowSourceAsync(RemoteSource? r, string volume)
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        Activate();
        await SelectAsync(r is null ? _local : _remotes.FirstOrDefault(x => x.Server.Id == r.Server.Id) ?? (IScanSource)_local, volume);
    }

    // ---------- helpers ----------

    public static string ErrorText(Exception ex)
    {
        var m = ex.Message;
        if (ex is TimeoutException || m.StartsWith("timeout", StringComparison.Ordinal)) return Loc.T("Err_timeout");
        if (ex is System.Net.Sockets.SocketException) return Loc.T("Err_timeout");
        var key = "Err_" + m;
        var t = Loc.T(key);
        return t == key ? m : t;
    }

    private void ShowError(Exception ex) => StatusText.Text = Loc.T("Error") + ": " + ErrorText(ex);

    private void RestorePlacement()
    {
        if (_settings.Width is { } w && _settings.Height is { } h && _settings.Left is { } l && _settings.Top is { } t)
        {
            var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (vs.IntersectsWith(new Rect(l, t, w, h)))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = l; Top = t; Width = w; Height = h;
            }
        }
        else
        {
            Width = Math.Min(1440, SystemParameters.WorkArea.Width - 40);
            Height = Math.Min(900, SystemParameters.WorkArea.Height - 40);
        }
        if (_settings.Maximized) WindowState = WindowState.Maximized;
    }

    private void SavePlacement()
    {
        _settings.Maximized = WindowState == WindowState.Maximized;
        var r = RestoreBounds;
        if (r.Width > 0)
        {
            _settings.Left = r.Left; _settings.Top = r.Top; _settings.Width = r.Width; _settings.Height = r.Height;
        }
        _settings.Save();
    }
}
