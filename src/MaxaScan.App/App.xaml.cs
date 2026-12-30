using System.IO;
using System.Windows;
using System.Windows.Threading;
using MaxaScan.Core;
using MaxaScan.Core.Infrastructure;
using MaxaScan.Core.Model;
using MaxaScan.Core.Remote;
using MaxaScan.Core.Update;

namespace MaxaScan.App;

public partial class App : Application
{
    public static new App Current => (App)Application.Current;

    private Mutex? _single;
    private Mutex? _windowOpen;
    private System.Windows.Forms.NotifyIcon? _tray;
    private MainWindow? _main;
    private ScanEngine? _engine;
    private readonly List<ToastWindow> _toasts = new();
    private readonly DateTime _started = DateTime.UtcNow;
    private bool _exiting;
    private const string EndEvent = @"Local\MaxaScan.End";
    private EventWaitHandle? _end;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var args = e.Args;
        // --end (the uninstaller): the running copies of this user close by themselves, as with „Exit“ in the tray.
        if (args.Contains("--end"))
        {
            try { using var end = EventWaitHandle.OpenExisting(EndEvent); end.Set(); } catch { }
            Shutdown();
            return;
        }
        // One window per user; a second start brings the first one forward.
        _single = new Mutex(true, @"Local\MaxaScan.App", out var first);
        if (!first && !args.Contains("--elevated"))
        {
            try { using var ev = EventWaitHandle.OpenExisting(@"Local\MaxaScan.Show"); ev.Set(); } catch { }
            Shutdown();
            return;
        }
        // Tells the updater that MaxaScan is in use now (it waits until the window is closed).
        // Not when it starts hidden with Windows: until 0.2.1 it did, and the quiet update waited for ever.
        if (!args.Contains("--tray")) TakeWindowOpen();

        DispatcherUnhandledException += (_, ex) =>
        {
            Log("error: " + ex.Exception);
            Dialogs.Info(null, "MaxaScan", ex.Exception.Message);
            ex.Handled = true;
        };

        var settings = UserSettings.Load();
        // The language chosen in the installer becomes the program's language; without it – the language of Windows.
        // A later choice in the program stays until the installer is run again with another language.
        var install = JsonStore.LoadOrNew<InstallInfo>(Path.Combine(AppContext.BaseDirectory, "install.json")).Language;
        if (settings.Language is null || settings.InstallLanguage is not null && install is { Length: > 0 } && install != settings.InstallLanguage)
            settings.Language = install is { Length: > 0 } ? install : Loc.Nearest(System.Globalization.CultureInfo.CurrentUICulture);
        if (settings.InstallLanguage != install)
        {
            settings.InstallLanguage = install;
            settings.Save();
        }
        Loc.Set(settings.Language);

        _engine = new ScanEngine(AppPaths.UserDir, isServer: false, Log);
        string? scan = null;
        var i = Array.IndexOf(args, "--scan");
        if (i >= 0 && i + 1 < args.Length) scan = args[i + 1].TrimEnd('\\');
        _main = new MainWindow(settings, _engine, scan);
        _main.Closing += (_, ev) =>
        {
            if (!_exiting && settings.RunInTray)
            {
                ev.Cancel = true;
                _main.Hide();
                ReleaseWindowOpen();
            }
        };
        _main.Closed += (_, _) => ExitApp();
        _main.IsVisibleChanged += (_, _) => { if (_main.IsVisible) TakeWindowOpen(); };
        // --tray: started with Windows – only the icon by the clock (warnings keep coming), no window.
        if (args.Contains("--tray")) _ = _main.StartAsync();
        else _main.Show();
        CreateTray();
        // Developer use: MaxaScan.exe --shot file.png [seconds] [view] – saves a picture of the window and closes.
        var shot = Array.IndexOf(args, "--shot");
        if (shot >= 0 && shot + 1 < args.Length)
        {
            var file = args[shot + 1];
            var wait = shot + 2 < args.Length && int.TryParse(args[shot + 2], out var sec) ? sec : 6;
            var t0 = new DispatcherTimer { Interval = TimeSpan.FromSeconds(wait) };
            t0.Tick += (_, _) =>
            {
                t0.Stop();
                SaveShot(_main, file);
                if (_toasts.Count > 0) SaveShot(_toasts[^1], Path.ChangeExtension(file, null) + "-toast.png");
                ExitApp();
            };
            t0.Start();
        }
        // Developer use: MaxaScan.exe --scan C: --demo <folder> [select:<path>] [ask:<path>] [clean] [quarantine] [server:C] [lang:de] [view:tiles|sun|list] – pictures of the
        // window with a tile chosen, of the question before deleting and of „Help me free some space“, after one scan.
        var demo = Array.IndexOf(args, "--demo");
        if (demo >= 0 && demo + 1 < args.Length) _ = _main.DemoAsync(args[demo + 1], args[(demo + 2)..]).ContinueWith(_ => Dispatcher.BeginInvoke(ExitApp), TaskScheduler.Default);
        Updater.MarkHealthy(AppPaths.UserDir);

        try
        {
            _end = new EventWaitHandle(false, EventResetMode.ManualReset, EndEvent);
            ThreadPool.RegisterWaitForSingleObject(_end, (_, _) => Dispatcher.BeginInvoke(ExitApp), null, Timeout.Infinite, executeOnlyOnce: true);
        }
        catch (Exception ex) { Log("end event: " + ex.Message); }

        // A second start (or the tray) shows the window.
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\MaxaScan.Show");
        var t = new Thread(() =>
        {
            while (true)
            {
                show.WaitOne();
                Dispatcher.Invoke(ShowMain);
            }
        }) { IsBackground = true };
        t.Start();
    }

    private sealed class InstallInfo
    {
        public string? Language { get; set; }
        public string Mode { get; set; } = "normal";
    }

    private void TakeWindowOpen()
    {
        if (_windowOpen is null) try { _windowOpen = new Mutex(false, Updater.WindowOpenMutex); } catch { }
    }

    private void ReleaseWindowOpen()
    {
        _windowOpen?.Dispose();
        _windowOpen = null;
    }

    private void CreateTray()
    {
        try
        {
            var icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
            _tray = new System.Windows.Forms.NotifyIcon { Icon = icon, Text = "MaxaScan", Visible = true };
            _tray.DoubleClick += (_, _) => ShowMain();
            TrayTexts();
        }
        catch (Exception ex) { Log("tray: " + ex.Message); }
    }

    /// <summary>The menu of the icon by the clock, in the language chosen now.</summary>
    public void TrayTexts()
    {
        if (_tray is null) return;
        var old = _tray.ContextMenuStrip;
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add(Loc.T("TrayOpen"), null, (_, _) => ShowMain());
        menu.Items.Add(Loc.T("TrayExit"), null, (_, _) => ExitApp());
        _tray.ContextMenuStrip = menu;
        old?.Dispose();
    }

    public void ShowMain()
    {
        if (_main is null) return;
        _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
    }

    public void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        try { _main?.Settings.Save(); } catch { }
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); }
        foreach (var t in _toasts.ToList()) t.Close();
        try { _main?.Close(); } catch { }
        _engine?.Dispose();
        ReleaseWindowOpen();
        Shutdown();
    }

    /// <summary>Shows a warning in the corner. „Remind me later“ shows it again in an hour.</summary>
    public void ShowAlert(AlertDto a, RemoteSource? from)
    {
        var machine = from?.DisplayName ?? a.Machine;
        var whileOff = a.TimeUtc < _started.AddMinutes(-2);
        ToastWindow? toast = null;
        toast = new ToastWindow(a, machine, whileOff,
            show: () => _ = _main?.ShowSourceAsync(from, a.Volume),
            later: () =>
            {
                var timer = new DispatcherTimer { Interval = TimeSpan.FromHours(1) };
                timer.Tick += (_, _) => { timer.Stop(); ShowAlert(a, from); };
                timer.Start();
            });
        toast.Closed += (_, _) => _toasts.Remove(toast);
        _toasts.Add(toast);
        toast.Show();
        try { System.Media.SystemSounds.Exclamation.Play(); } catch { }
    }

    /// <summary>Several warnings stack upwards instead of covering each other.</summary>
    public double ToastOffset(ToastWindow t)
    {
        double offset = 0;
        foreach (var o in _toasts)
        {
            if (ReferenceEquals(o, t)) break;
            offset += o.ActualHeight;
        }
        return offset;
    }

    public static void SaveShot(Window w, string file)
    {
        var root = (FrameworkElement)w.Content;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(w);
        // With the margins: they are around the content, not in its size.
        double width = root.ActualWidth + root.Margin.Left + root.Margin.Right, height = root.ActualHeight + root.Margin.Top + root.Margin.Bottom;
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(width * dpi.DpiScaleX), (int)(height * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, System.Windows.Media.PixelFormats.Pbgra32);
        var bg = new System.Windows.Media.DrawingVisual();
        using (var dc = bg.RenderOpen()) dc.DrawRectangle(w.Background, null, new Rect(0, 0, width, height));
        bmp.Render(bg);
        bmp.Render(root);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var f = File.Create(file);
        enc.Save(f);
    }

    public static void Log(string m)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.UserDir);
            File.AppendAllText(Path.Combine(AppPaths.UserDir, "maxascan.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {m}\r\n");
        }
        catch { }
    }
}
