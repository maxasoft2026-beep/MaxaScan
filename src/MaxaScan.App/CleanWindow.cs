using System.Windows;
using System.Windows.Controls;
using MaxaScan.Core;
using MaxaScan.Core.Cleanup;
using MaxaScan.Core.Model;

namespace MaxaScan.App;

/// <summary>
/// „Help me free some space“: what was found, the safest first, each with its explanation and its right way;
/// at the top how much is free now and how much has been freed here.
/// </summary>
public sealed class CleanWindow : DarkWindow
{
    private readonly MainWindow _main;
    private readonly IScanSource _source;
    private readonly VolumeInfo _volume;
    private readonly TextBlock _free = Label("", 15, bold: true);
    private readonly TextBlock _state = Label("", 12.5, muted: true);
    private readonly StackPanel _list = new();
    private long _freed;
    private bool _busy;

    private sealed record Found(HiddenItem Item, Advice Advice, List<CleanTarget> Targets)
    {
        public long Size => Item.Cleanable ?? Item.Size;
    }

    public CleanWindow(MainWindow main, IScanSource source, VolumeInfo v)
        : base(main, $"{Loc.T("CleanTitle")} — {source.DisplayName} {v.Id}", 860, 720)
    {
        _main = main;
        _source = source;
        _volume = v;
        UseScroll();
        Body.Children.Add(_free);
        _state.Margin = new Thickness(0, 4, 0, 0);
        Body.Children.Add(_state);
        Body.Children.Add(_list);
        ShowFree(v.Free, v.Total);
        Loaded += async (_, _) => await FillAsync();
    }

    private void ShowFree(long free, long total) =>
        _free.Text = Loc.F("FreeNow", Loc.Size(free), Loc.Size(total)) + (_freed > 0 ? "  ·  " + Loc.F("FreedTotal", Loc.Size(_freed)) : "");

    private async Task FillAsync()
    {
        _list.Children.Clear();
        _list.Children.Add(Label("…", muted: true));
        List<Found> found;
        try
        {
            found = (await _source.HiddenAsync(_volume.Id)).Select(h =>
            {
                // A browser's folder is told by its caches; the quarantine's targets are its items.
                var a = MainWindow.AdviceFor(_source, h.Kind == "browsercache" && h.Targets is { Count: > 0 } t ? t[0] : h.Path, _volume.Network is not null);
                if (h.Kind == "quarantine") a = a with { CanClean = true, Risk = Risk.Danger };
                return new Found(h, a, (h.Targets ?? [h.Path]).Select(p => new CleanTarget { Kind = a.Kind, Path = p }).ToList());
            }).ToList();
        }
        catch (Exception ex)
        {
            _list.Children.Clear();
            _list.Children.Add(Label(MainWindow.ErrorText(ex), muted: true));
            return;
        }
        _list.Children.Clear();
        _list.Children.Add(Label(Loc.T(_volume.Network is null ? "CleanNote" : "NetNoHidden"), 12.5, muted: true));

        var safe = found.Where(f => f.Advice is { Risk: Risk.Safe, CanClean: true } && f.Size > 0).ToList();
        if (safe.Count > 1)
        {
            Button? all = null;
            all = Btn(Loc.T("SafeAll") + "  ≈ " + Loc.Size(safe.Sum(f => f.Size)), async (_, _) =>
            {
                var tips = safe.Select(f => f.Advice.Kind).Distinct().Select(k => $"{MainWindow.KindName(k)}: {MainWindow.KindTip(k)}").ToList();
                if (_source.IsRemote) tips.Add(Loc.F("ConfirmRemote", _source.DisplayName));
                if (_busy || !Dialogs.AskRisk(this, Loc.T("SafeAll"), Risk.Safe, "≈ " + Loc.Size(safe.Sum(f => f.Size)) + "\n\n" + Loc.T("ForGood"), tips)) return;
                all!.IsEnabled = false;
                await WorkAsync(() => _main.CleanNowAsync(this, _source, safe.SelectMany(f => f.Targets).ToList(), t => _state.Text = t));
                await FillAsync();
            }, primary: true);
            all.HorizontalAlignment = HorizontalAlignment.Left;
            all.Margin = new Thickness(0, 14, 0, 0);
            all.Padding = new Thickness(18, 0, 18, 0);
            _list.Children.Add(all);
        }
        foreach (var group in found.Where(f => f.Item.Size > 0).GroupBy(f => Order(f.Advice)).OrderBy(g => g.Key))
        {
            var first = true;
            foreach (var f in group.OrderByDescending(f => f.Size))
            {
                if (first) _list.Children.Add(Section(MainWindow.RiskName(f.Advice.Risk).ToUpper(Loc.Culture)));
                first = false;
                _list.Children.Add(Card(f));
            }
        }
    }

    private static int Order(Advice a) => a.Risk switch { Risk.Safe => 0, Risk.Unknown => 1, Risk.Care => 1, Risk.Danger => 2, _ => 3 };

    private async Task<CleanJob?> WorkAsync(Func<Task<CleanJob?>> work)
    {
        if (_busy) return null;
        _busy = true;
        try
        {
            var job = await work();
            if (job is not null) _freed += job.Freed;
            var v = (await _source.InfoAsync()).Volumes.FirstOrDefault(x => x.Id == _volume.Id) ?? _volume;
            ShowFree(v.Free, v.Total);
            return job;
        }
        catch (Exception ex) { _state.Text = MainWindow.ErrorText(ex); return null; }
        finally { _busy = false; }
    }

    private Border Card(Found f)
    {
        var card = new Border { Padding = new Thickness(14, 11, 14, 12), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(8), Background = R("Card"), BorderBrush = R("Line"), BorderThickness = new Thickness(1) };
        var p = new StackPanel();
        var head = new DockPanel();
        var size = Label(f.Item.Cleanable is { } c && c < f.Item.Size ? $"{Loc.Size(c)} / {Loc.Size(f.Item.Size)}" : Loc.Size(f.Item.Size), 14, bold: true);
        DockPanel.SetDock(size, Dock.Right);
        head.Children.Add(size);
        head.Children.Add(Label(MainWindow.KindName(f.Advice.Kind), 14, bold: true));
        p.Children.Add(head);
        p.Children.Add(Label(f.Item.Path, 11.5, muted: true));
        var tip = Label(MainWindow.KindTip(f.Advice.Kind), 12.5);
        tip.Margin = new Thickness(0, 6, 0, 0);
        p.Children.Add(tip);
        var buttons = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        var node = new NodeDto { Name = System.IO.Path.GetFileName(f.Item.Path), Path = f.Item.Path, Size = f.Item.Size, IsDir = f.Item.Kind is not ("hiberfil" or "pagefile" or "swapfile") };
        void Add(string text, Func<Task> run, bool main)
        {
            var b = Btn(text, async (_, _) => { try { await run(); } catch (Exception ex) { _state.Text = MainWindow.ErrorText(ex); } }, main);
            b.Height = 32;
            b.Margin = new Thickness(0, 6, 8, 0);
            buttons.Children.Add(b);
        }
        // Windows' own tools and settings first (opened on this computer only), then the cleaning of MaxaScan.
        foreach (var act in _main.ActionsFor(_source, _volume, node, f.Advice with { CanClean = false })) Add(act.Text, act.Do, act.Main);
        if (f.Advice.CanClean)
            Add(f.Advice.Kind == "quarantine" ? Loc.T("PurgeAll") : MainWindow.CleanVerb(f.Advice.Kind), async () =>
            {
                if (_busy) return;
                var job = await WorkAsync(() => _main.CleanWithQuestionAsync(this, _source, f.Advice, f.Targets, f.Size, t => _state.Text = t));
                if (job is null || job.Error is not null && job.Freed == 0) return;
                // The sizes come from the last scan, so the card tells what was done instead of measuring again.
                p.Children.Remove(buttons);
                var done = Label("✓ " + Loc.F("CleanDone", Loc.Size(job.Freed)), 13, bold: true);
                done.Foreground = R("Ok");
                done.Margin = new Thickness(0, 8, 0, 0);
                p.Children.Add(done);
            }, buttons.Children.Count == 0);
        if (buttons.Children.Count > 0) p.Children.Add(buttons);
        if (MainWindow.RemoteNote(_source, f.Advice) is { } note)
        {
            var l = Label(note, 12, muted: true);
            l.Margin = new Thickness(0, 6, 0, 0);
            p.Children.Add(l);
        }
        card.Child = p;
        return card;
    }
}
