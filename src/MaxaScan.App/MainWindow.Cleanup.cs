using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MaxaScan.Core;
using MaxaScan.Core.Cleanup;
using MaxaScan.Core.Model;

namespace MaxaScan.App;

/// <summary>What a tile is and what can be done with it: the panel on the right, the right-click menu, the questions before it.</summary>
public partial class MainWindow
{
    public sealed record TileAction(string Text, Func<Task> Do, bool Main = false);

    private NodeDto? _selected;

    private void SelectNode(NodeDto? n)
    {
        _selected = n;
        Tiles.SelectedPath = Sun.SelectedPath = n?.Path;
        ShowSelected();
    }

    /// <summary>The rules know drives of a computer; on a mapped network drive there is nothing of Windows to clean from here.</summary>
    public static Advice AdviceFor(IScanSource source, string path, bool network)
    {
        var a = Advisor.Of(path);
        if (network) return a with { CanClean = false };
        // The service empties the recycle bins of everybody on the server.
        return a.Kind == "recycle" && source.IsRemote ? a with { Risk = Risk.Danger } : a;
    }

    private Advice AdviceOf(string path) => AdviceFor(_source, path, _source is ScanEngine && NetworkVolumeOf(path) is not null);

    public static string KindName(string kind) => Loc.T("Hid_" + kind);
    public static string KindTip(string kind) => Loc.T("Tip_" + (kind == "swapfile" ? "pagefile" : kind));
    public static string RiskName(Risk r) => Loc.T("Risk_" + (int)r);
    public static Brush RiskBrush(Risk r) => DarkWindow.R(r switch { Risk.Safe => "Ok", Risk.Care => "Warn", Risk.Danger or Risk.Blocked => "Bad", _ => "Muted" });

    public static StackPanel RiskLine(Risk r) => new()
    {
        Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0),
        Children =
        {
            new System.Windows.Shapes.Ellipse { Width = 9, Height = 9, Fill = RiskBrush(r), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 7, 0) },
            new TextBlock { Text = RiskName(r), Foreground = RiskBrush(r), FontWeight = FontWeights.SemiBold, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, MaxWidth = 225 },
        },
    };

    private void ShowSelected()
    {
        SelectPanel.Children.Clear();
        SelectPanel.Children.Add(new TextBlock { Text = Loc.T("SelTitle"), Foreground = (Brush)FindResource("Muted"), FontSize = 11, FontWeight = FontWeights.SemiBold });
        if (_selected is not { } n)
        {
            SelectPanel.Children.Add(new TextBlock { Text = Loc.T("SelHint"), Foreground = (Brush)FindResource("Muted"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
            return;
        }
        var a = AdviceOf(n.Path);
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = n.Name.TrimEnd('\\') is { Length: > 0 } name ? name : n.Path, FontWeight = FontWeights.SemiBold, FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = n.Path });
        var known = a.Kind != "other";
        p.Children.Add(new TextBlock { Text = Loc.Size(n.Size) + (known ? " · " + KindName(a.Kind) : ""), Foreground = (Brush)FindResource("Muted"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        p.Children.Add(RiskLine(a.Risk));
        p.Children.Add(new TextBlock { Text = KindTip(a.Kind), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 2) });
        if (RemoteNote(_source, a) is { } note) p.Children.Add(new TextBlock { Text = note, Foreground = (Brush)FindResource("Muted"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        foreach (var act in ActionsFor(_source, CurrentVolume, n, a)) p.Children.Add(PanelButton(act.Text, act.Do, act.Main));
        if (_source is ScanEngine) p.Children.Add(PanelButton(Loc.T("OpenFolder"), () => { OpenPath(n.Path, select: true); return Task.CompletedTask; }, false));
        if (a.CanDelete) p.Children.Add(PanelButton(Loc.T("Delete"), () => DeleteAsync([n]), false));
        SelectPanel.Children.Add(new Border
        {
            Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(14, 12, 14, 14), CornerRadius = new CornerRadius(10), Background = (Brush)FindResource("Card"),
            BorderBrush = known ? RiskBrush(a.Risk) : (Brush)FindResource("Edge"), BorderThickness = new Thickness(1), Child = p,
        });
    }

    /// <summary>Pictures of the window for the developer (--demo): nothing is deleted, every question is closed unanswered.</summary>
    internal async Task DemoAsync(string dir, string[] steps)
    {
        Directory.CreateDirectory(dir);
        for (var i = 0; i < 1200 && CurrentVolume?.State != "ready"; i++) await Task.Delay(100);
        await Task.Delay(2500);
        var n = 0;
        foreach (var step in steps)
        {
            var arg = step[(step.IndexOf(':') + 1)..];
            var file = Path.Combine(dir, $"{++n:00}.png");
            if (step.StartsWith("view:")) { var old = _settings.View; _settings.View = arg; SetViewButtons(); _settings.View = old; await Task.Delay(500); App.SaveShot(this, file); }
            else if (step.StartsWith("lang:")) { Loc.Set(arg); ApplyTexts(); SelectNode(_selected); }
            else if (step.StartsWith("server:") && _remotes.FirstOrDefault() is { } first)
            {
                await SelectAsync(first, arg + ":");
                await Task.Delay(4000);
                App.SaveShot(this, file);
            }
            else if (step == "quarantine")
            {
                var w = new QuarantineWindow(this, _source);
                w.Show();
                await Task.Delay(2500);
                App.SaveShot(w, file);
                w.Close();
            }
            else if (step == "settings")
            {
                var w = new SettingsWindow(this, _source);
                w.Show();
                await Task.Delay(1500);
                App.SaveShot(w, file);
                w.Close();
            }
            else if (step == "clean")
            {
                var w = new CleanWindow(this, _source, CurrentVolume!) { Height = 1500 };
                w.Show();
                await Task.Delay(9000);
                App.SaveShot(w, file);
                w.Close();
            }
            else if (CurrentVolume is { } v && await _source.ViewAsync(v.Id, arg, 0, 1) is { } node)
            {
                SelectNode(node);
                await Task.Delay(500);
                if (step.StartsWith("ask:"))
                {
                    _ = Dispatcher.BeginInvoke(() => _ = DeleteAsync([node]));
                    await Task.Delay(1500);
                    foreach (var w in OwnedWindows.Cast<Window>().ToList()) { App.SaveShot(w, file); w.Close(); }
                }
                else App.SaveShot(this, file);
            }
        }
    }

    private Button PanelButton(string text, Func<Task> run, bool main)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center }, HorizontalAlignment = HorizontalAlignment.Stretch,
            Height = double.NaN, MinHeight = 32, Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 8, 0, 0),
        };
        if (main) b.Style = (Style)FindResource("Primary");
        b.Click += async (_, _) => await GuardAsync(run);
        return b;
    }

    private async Task GuardAsync(Func<Task> run)
    {
        try { await run(); } catch (Exception ex) { ShowError(ex); }
    }

    /// <summary>What can only be set on the server itself.</summary>
    public static string? RemoteNote(IScanSource source, Advice a) =>
        source.IsRemote && a.Kind is ("pagefile" or "swapfile" or "shadow" or "profile" or "program") ? Loc.F("RemoteOnly", source.DisplayName) : null;

    /// <summary>The right way for each kind; without the general ones (open the folder, copy the path, delete).</summary>
    public List<TileAction> ActionsFor(IScanSource source, VolumeInfo? volume, NodeDto n, Advice a)
    {
        var list = new List<TileAction>();
        var local = source is ScanEngine && NetworkVolumeOf(n.Path) is null;
        void Start(string text, string exe, string arguments = "", bool admin = false, bool main = true) => list.Add(new TileAction(Loc.T(text), () =>
        {
            try { Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = true, Verb = admin ? "runas" : "" }); }
            catch (System.ComponentModel.Win32Exception) { /* the user said no */ }
            return Task.CompletedTask;
        }, main));
        switch (a.Kind)
        {
            case "recycle" when local: Start("Do_openbin", "explorer.exe", "shell:RecycleBinFolder", main: false); break;
            case "windowsold" or "winsetup" when local:
                if (File.Exists(Path.Combine(Environment.SystemDirectory, "cleanmgr.exe"))) Start("Do_wizard", "cleanmgr.exe", "/d " + Path.GetPathRoot(n.Path)!.TrimEnd('\\'), admin: true);
                else Start("Do_wizard", "ms-settings:storagesense");
                break;
            case "pagefile" or "swapfile" when local: Start("Do_settings", "SystemPropertiesPerformance.exe"); break;
            case "shadow" when local: Start("Do_settings", "SystemPropertiesProtection.exe"); break;
            case "profile" when local: Start("Do_settings", "rundll32.exe", "sysdm.cpl,EditUserProfiles"); break;
            case "program" when local: Start("Do_apps", "ms-settings:appsfeatures"); break;
            case "quarantine": list.Add(new TileAction(Loc.T("Quarantine"), () => { new QuarantineWindow(this, source).Show(); return Task.CompletedTask; }, true)); break;
        }
        if (a.CanClean)
            list.Add(new TileAction(CleanVerb(a.Kind), async () =>
            {
                var size = string.Equals(a.Anchor, n.Path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ? n.Size : (long?)null;
                await CleanWithQuestionAsync(this, source, a, [new CleanTarget { Kind = a.Kind, Path = a.Anchor }], size, _ => { });
            }, a.Kind is not ("windowsold" or "winsetup") || !local));
        if (n.IsDir && a.Kind is ("downloads" or "personal" or "profile" or "other"))
        {
            list.Add(new TileAction(Loc.T("Do_largest"), () => { SearchWindow.InFolder(this, source, volume?.Id, n.Path, null).Show(); return Task.CompletedTask; }, a.Kind == "downloads"));
            list.Add(new TileAction(Loc.T("Do_oldest"), () => { SearchWindow.InFolder(this, source, volume?.Id, n.Path, 365).Show(); return Task.CompletedTask; }));
        }
        return list;
    }

    public static string CleanVerb(string kind) => Loc.T(kind switch { "recycle" => "Do_empty", "hiberfil" => "Do_hiberoff", _ => "Do_clean" });

    private void ShowMenu(NodeDto n, FrameworkElement owner)
    {
        SelectNode(n);
        var a = AdviceOf(n.Path);
        var menu = new ContextMenu();
        void Add(string text, Func<Task> run, bool bold = false)
        {
            var mi = new MenuItem { Header = text, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
            mi.Click += async (_, _) => await GuardAsync(run);
            menu.Items.Add(mi);
        }
        void Do(string text, Action run) => Add(text, () => { run(); return Task.CompletedTask; });
        // What it is and how risky, then what to do with it.
        menu.Items.Add(new MenuItem { Header = (a.Kind == "other" ? n.Name : KindName(a.Kind)) + "  –  " + RiskName(a.Risk), IsEnabled = false, Foreground = RiskBrush(a.Risk) });
        foreach (var act in ActionsFor(_source, CurrentVolume, n, a)) Add(act.Text, act.Do, act.Main);
        menu.Items.Add(new Separator());
        if (n.IsDir) Do(Loc.T("ZoomIn"), () => Open(n));
        if (_source is ScanEngine)
        {
            Do(Loc.T("OpenFolder"), () => OpenPath(n.Path, select: true));
            if (!n.IsDir && a.Risk != Risk.Blocked) Do(Loc.T("OpenFile"), () => OpenPath(n.Path, select: false));
        }
        Do(Loc.T("CopyPath"), () => { try { Clipboard.SetText(n.Path); } catch { } });
        // Ask the AI about this folder (for a file: the folder it is in).
        var folder = n.IsDir ? n.Path : Path.GetDirectoryName(n.Path) ?? n.Path;
        Do(Loc.T("AskAiHere"), () => SearchWindow.ForFolder(this, _source, CurrentVolume?.Id, folder.TrimEnd('\\')).Show());
        if (a.CanDelete)
        {
            menu.Items.Add(new Separator());
            Add(Loc.T("Delete"), () => DeleteAsync([n]));
        }
        menu.PlacementTarget = owner;
        menu.IsOpen = true;
    }

    // ---------- the quarantine, after a question that fits the risk ----------

    public async Task DeleteAsync(List<NodeDto> nodes)
    {
        var advice = nodes.Select(n => (Node: n, Advice: AdviceOf(n.Path))).ToList();
        var blocked = advice.Where(x => !x.Advice.CanDelete).ToList();
        if (blocked.Count > 0)
        {
            var reasons = blocked.Select(x => x.Advice.Kind).Distinct().Take(4).Select(k => $"{KindName(k)}: {KindTip(k)}");
            Dialogs.Info(this, Loc.T("DeleteTitle"), Loc.F("BlockedInfo", string.Join("\n", blocked.Take(8).Select(x => x.Node.Path))) + "\n\n" + string.Join("\n\n", reasons));
            nodes = advice.Where(x => x.Advice.CanDelete).Select(x => x.Node).ToList();
            if (nodes.Count == 0) return;
        }
        var risk = Risk.Safe;
        var tips = new List<string>();
        foreach (var (_, a) in advice.Where(x => x.Advice.CanDelete))
        {
            // Something unknown is somebody's file: more careful than Safe.
            risk = (Risk)Math.Max((int)risk, (int)(a.Risk == Risk.Unknown ? Risk.Care : a.Risk));
            var tip = a.Kind == "other" ? KindTip("other") : $"{KindName(a.Kind)}: {KindTip(a.Kind)}";
            if (!tips.Contains(tip) && tips.Count < 4) tips.Add(tip);
        }
        // A folder that looks harmless may hold the database of a program, a virtual machine, a mailbox or the backups.
        if (risk < Risk.Danger && CurrentVolume is { } v)
            foreach (var n in nodes.Where(n => n.IsDir && AdviceOf(n.Path).Risk == Risk.Unknown).Take(20))
                try
                {
                    var inside = await _source.SearchAsync(new SearchFilter { PathContains = n.Path.TrimEnd('\\') + "\\", Extensions = [.. Advisor.PreciousTypes], Folders = false, Volume = v.Id, MinSize = 1 << 20, Limit = 200 });
                    var kinds = inside.Where(h => h.Path.StartsWith(n.Path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)).Select(h => Advisor.Of(h.Path)).Where(a => a.Risk == Risk.Danger).Select(a => a.Kind).Distinct().ToList();
                    if (kinds.Count == 0) continue;
                    risk = Risk.Danger;
                    foreach (var k in kinds) tips.Add(k == "db" ? Loc.T("HasDb") : $"{KindName(k)}: {KindTip(k)}");
                    break;
                }
                catch (Exception) { /* the question is asked anyway */ }
        var days = (await _source.GetSettingsAsync()).QuarantineDays;
        var names = string.Join("\n", nodes.Take(8).Select(n => n.Path)) + (nodes.Count > 8 ? $"\n… +{nodes.Count - 8}" : "");
        var clouds = nodes.Select(n => CloudFolders.CloudOf(n.Path)).OfType<string>().Distinct().ToList();
        if (clouds.Count > 0) tips.Add(Loc.F("DeleteCloud", string.Join(", ", clouds)));
        if (_source is ScanEngine && nodes.Any(n => NetworkVolumeOf(n.Path) is not null)) tips.Add(Loc.T("DeleteNetwork"));
        if ((clouds.Count > 0 || tips.Contains(Loc.T("DeleteNetwork"))) && risk < Risk.Care) risk = Risk.Care;
        var text = Loc.F("DeleteAsk", names, Loc.Size(nodes.Sum(n => n.Size)), days) + "\n" + Loc.T("QuarNote");
        if (!Dialogs.AskRisk(this, Loc.T("DeleteTitle"), risk, text, tips)) return;
        try
        {
            var r = await _source.DeleteAsync(nodes.Select(n => n.Path).ToList(), Who);
            StatusText.Text = Loc.F("DeleteDone", r.Done.Count, r.Failed.Count);
            if (r.Failed.Count > 0)
                Dialogs.Info(this, Loc.T("DeleteTitle"), Loc.F("DeleteFailed", string.Join("\n", r.Failed.Take(10).Select(f => f.Replace(Quarantine.ProtectedMark, " – " + Loc.T("Err_protected"))))));
            SelectNode(null);
            await RefreshInfosAsync(all: false);
            await LoadViewAsync();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    public static string Who => $"{Environment.UserName} @ {Environment.MachineName}";

    // ---------- cleaning for good ----------

    /// <summary>Asks, cleans, shows the progress. Null when the user said no.</summary>
    public async Task<CleanJob?> CleanWithQuestionAsync(Window owner, IScanSource source, Advice a, List<CleanTarget> targets, long? size, Action<string> progress)
    {
        var text = (size is { } s ? Loc.Size(s) + "\n" : "") + string.Join("\n", targets.Where(t => t.Kind != "quarantine").Take(6).Select(t => t.Path)) + "\n\n" + Loc.T("ForGood");
        var tips = new List<string> { $"{KindName(a.Kind)}: {KindTip(a.Kind)}" };
        if (source.IsRemote) tips.Add(Loc.F("ConfirmRemote", source.DisplayName));
        // The component store itself is never deleted; its cleaning is done by Windows and is safe.
        var risk = a.Kind == "winsxs" ? Risk.Care : a.Risk;
        if (!Dialogs.AskRisk(owner, KindName(a.Kind), risk, text.Trim(), tips)) return null;
        return await CleanNowAsync(owner, source, targets, progress);
    }

    public async Task<CleanJob?> CleanNowAsync(Window owner, IScanSource source, List<CleanTarget> targets, Action<string> progress)
    {
        try
        {
            var job = await source.CleanAsync(targets, Who);
            var lost = 0;
            while (job.Running)
            {
                var now = Loc.T("CleanRunning") + " " + KindName(job.Kind) + (job.Freed > 0 ? " · " + Loc.F("CleanDone", Loc.Size(job.Freed)) : "");
                progress(now);
                StatusText.Text = now;
                await Task.Delay(700);
                try
                {
                    job = await source.CleanStatusAsync(job.Id) ?? throw new InvalidOperationException("clean-failed");
                    lost = 0;
                }
                // The network may be away for a moment; the server goes on with the work.
                catch (Exception ex) when (ex is IOException or TimeoutException or System.Net.Sockets.SocketException && ++lost < 20) { }
            }
            var done = Result(job);
            progress(done);
            StatusText.Text = done;
            if (job.Error is not null && job.Error != "cancelled") Dialogs.Info(owner, Loc.T("CleanTitle"), done);
            if (ReferenceEquals(source, _source))
            {
                SelectNode(null);
                await RefreshInfosAsync(all: false);
                if (CurrentVolume?.State == "ready") await LoadViewAsync();
            }
            return job;
        }
        catch (Exception ex)
        {
            progress(ErrorText(ex));
            Dialogs.Info(owner, Loc.T("Error"), ErrorText(ex));
            return null;
        }
    }

    private static string Result(CleanJob job)
    {
        var text = job.Skipped > 0 ? Loc.F("CleanPart", Loc.Size(job.Freed), job.Skipped) : Loc.F("CleanDone", Loc.Size(job.Freed));
        if (job.Error is null) return text;
        var error = ErrorText(new InvalidOperationException(job.Error));
        return job.Freed > 0 ? text + "\n" + error : error;
    }
}
