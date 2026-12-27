using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using MusicDeck.Services;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

using DeckUpdates;

namespace MusicDeck;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (FolderWindow.Asked(args)) return 0;
        Updater.Init("MusicDeck", Paths.Data, args, enabled: Environment.GetEnvironmentVariable("MUSICDECK_DATA") is not { Length: > 0 });

        if (args.Contains("--quit", StringComparer.OrdinalIgnoreCase)) { QuitRunning(); return 0; }

        // one MusicDeck per Windows user and data folder: a second start brings the window up (or plays the files it was given)
        var key = Environment.GetEnvironmentVariable("MUSICDECK_DATA") is { Length: > 0 } data
            ? "-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(data.ToLowerInvariant())))[..12]
            : "";
        using var mutex = new Mutex(false, @"Local\MusicDeck-SingleInstance" + key);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\MusicDeck-Show" + key);
        bool first;
        try { first = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { first = true; }
        var files = args.Where(a => !a.StartsWith("--") && File.Exists(a)).ToList();
        if (!first)
        {
            if (files.Count > 0) App.HandOver(files);
            show.Set();
            return 0;
        }
        try
        {
            var hidden = args.Contains("--tray", StringComparer.OrdinalIgnoreCase);
            new App(hidden, show, files).Run();
        }
        finally { mutex.ReleaseMutex(); }
        return 0;
    }

    /// <summary>"MusicDeck.exe --quit": asks the running MusicDeck (same data folder) to exit and waits up to 15 s for it to be gone.</summary>
    private static void QuitRunning()
    {
        var me = Environment.ProcessId;
        bool Running() => Process.GetProcessesByName("MusicDeck").Any(p => p.Id != me);
        if (!Running()) return;
        File.WriteAllText(Paths.QuitRequest, DateTime.UtcNow.ToString("O"));
        var until = DateTime.UtcNow.AddSeconds(15);
        while (Running() && DateTime.UtcNow < until) Thread.Sleep(200);
        try { File.Delete(Paths.QuitRequest); } catch { }
    }
}

/// <summary>MusicDeck: the songs in the Music folder, playlists shared with the phone, streaming, lyrics, equalizer, sleep timer.</summary>
internal sealed class App : Application
{
    public static string VersionText =>
        Assembly.GetExecutingAssembly().GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private readonly bool _startHidden;
    private readonly EventWaitHandle _show;
    private readonly List<string> _firstFiles;
    private Forms.NotifyIcon? _tray;
    private Forms.ToolStripMenuItem? _playItem, _songItem;
    private MainWindow? _window;
    private bool _toldAboutTray;
    private bool _exiting;
    private FileSystemWatcher? _quitWatcher;
    private FileSystemWatcher? _openWatcher;
    private Action? _balloonClick;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(5) };

    public new static App Current => (App)Application.Current;

    /// <summary>A copy started with its own data folder (tests): it leaves Windows' start list alone.</summary>
    public static bool IsTestCopy => Environment.GetEnvironmentVariable("MUSICDECK_DATA") is { Length: > 0 };

    public App(bool startHidden, EventWaitHandle show, List<string> files)
    {
        _startHidden = startHidden;
        _show = show;
        _firstFiles = files;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/MusicDeck;component/Theme.xaml") });
        // a new version installs first (and restarts as it); otherwise the start goes on
        Updater.Start(this, e.Args, quiet: _startHidden, then: Begin);
    }

    private void Begin()
    {
        Ui.DarkTextMenus();
        // a button whose menu is open looks pressed until the menu closes
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.ContextMenu), System.Windows.Controls.ContextMenu.OpenedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (sender is not System.Windows.Controls.ContextMenu { PlacementTarget: System.Windows.Controls.Button b } menu) return;
            menu.Tag ??= b.ReadLocalValue(System.Windows.Controls.Control.BackgroundProperty);   // put back when it closes
            b.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "CardHover");
        }));
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.ContextMenu), System.Windows.Controls.ContextMenu.ClosedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (sender is not System.Windows.Controls.ContextMenu { PlacementTarget: System.Windows.Controls.Button b } menu) return;
            if (menu.Tag == DependencyProperty.UnsetValue || menu.Tag is null) b.ClearValue(System.Windows.Controls.Control.BackgroundProperty);
            else b.SetValue(System.Windows.Controls.Control.BackgroundProperty, menu.Tag);
            menu.Tag = null;
        }));
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Write(args.Exception, "UI");
            args.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, args) => { Log.Write(args.Exception, "Task"); args.SetObserved(); };

        Player.Start(Dispatcher);
        Remote.Start(Dispatcher);
        Link.Start(Dispatcher);
        MediaControls.Start(Dispatcher);
        Player.Problem += text => Note("MusicDeck", text);
        var saved = 0;
        Downloads.Saved += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            saved++;
            if (Downloads.Pending > 0) return;
            Note("MusicDeck", (saved == 1 ? "Saved 1 song" : $"Saved {saved} songs") + " to Music\\Downloads. Playlists with them play the files now.",
                () => ShowInFolder(Downloads.Folder));
            saved = 0;
        });
        Downloads.Failed += (song, why) => Dispatcher.BeginInvoke(() => Note("MusicDeck", $"Couldn't download {song.Title}: {why}"));

        _window = new MainWindow();
        _window.Closing += (_, args) =>
        {
            if (_exiting) return;
            args.Cancel = true;
            _window.Hide();
            if (!_toldAboutTray && Player.State == PlayState.Playing)
            {
                _toldAboutTray = true;
                Note("MusicDeck is still playing", "It's in the tray: click the icon to open it, right-click for play, next and exit.");
            }
        };

        CreateTray();
        Player.Changed += UpdateTray;
        UpdateTray();
        if (!_startHidden) ShowWindow();
        Updater.AfterStart(() => _window, quit: Quit);
        WatchForQuit();
        WatchForOpens();

        Library.Watch();
        Playlists.Watch();
        Loudness.Start();
        // imported YouTube playlists: brought up to date a minute after starting, then every six hours
        _follow = new System.Threading.Timer(_ =>
        {
            if (!Streaming.Ready) return;
            var added = Playlists.UpdateAll().GetAwaiter().GetResult();
            if (added > 0) Log.Write($"Imported playlists: {added} new songs");
        }, null, TimeSpan.FromMinutes(1), TimeSpan.FromHours(6));
        Task.Run(() =>
        {
            Library.Scan();
            if (_firstFiles.Count > 0) Dispatcher.BeginInvoke(() => PlayFiles(_firstFiles));
        });
        if (Store.Current.StreamingOn) _ = Task.Run(Streaming.UpdateIfOld);

        _clock.Tick += (_, _) => Player.SavePosition();
        _clock.Start();

        new Thread(() =>
        {
            while (true)
            {
                try { _show.WaitOne(); }
                catch (ObjectDisposedException) { return; }
                Dispatcher.BeginInvoke(ShowWindow);
            }
        }) { IsBackground = true, Name = "MusicDeck show" }.Start();
    }

    // ---------- the tray ----------

    private void CreateTray()
    {
        var iconStream = GetResourceStream(new Uri("pack://application:,,,/Assets/icon.ico"))!.Stream;
        var menu = new Forms.ContextMenuStrip();
        TrayMenu.Style(menu);
        _songItem = new Forms.ToolStripMenuItem("Nothing playing") { Enabled = false };
        menu.Items.Add(_songItem);
        menu.Items.Add(TrayMenu.Separator());
        _playItem = TrayMenu.Item("Play", TrayMenu.PlayGlyph, (_, _) => Player.Toggle());
        menu.Items.Add(_playItem);
        menu.Items.Add(TrayMenu.Item("Next", TrayMenu.NextGlyph, (_, _) => Player.Next()));
        menu.Items.Add(TrayMenu.Item("Previous", TrayMenu.PrevGlyph, (_, _) => Player.Previous()));
        menu.Items.Add(TrayMenu.Separator());
        menu.Items.Add(TrayMenu.Item("Open MusicDeck", TrayMenu.OpenGlyph, (_, _) => ShowWindow()));
        menu.Items.Add(TrayMenu.Item("Mini player", "\uE73F", (_, _) => MiniPlayer.Toggle()));
        menu.Items.Add(TrayMenu.Item("Exit", TrayMenu.ExitGlyph, (_, _) => Quit()));
        TrayMenu.Fit(menu);
        _tray = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(iconStream, Forms.SystemInformation.SmallIconSize),
            Text = "MusicDeck",
            ContextMenuStrip = menu,
            Visible = true
        };
        _tray.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left) ShowWindow();
            else if (args.Button == Forms.MouseButtons.Middle) Player.Toggle();
        };
        _tray.BalloonTipClicked += (_, _) =>
        {
            var act = _balloonClick ?? ShowWindow;
            _balloonClick = null;
            act();
        };
        _tray.BalloonTipClosed += (_, _) => _balloonClick = null;
    }

    private void UpdateTray()
    {
        if (_tray is null) return;
        var song = Player.Current;
        var playing = Player.State is PlayState.Playing or PlayState.Loading;
        if (_playItem is not null)
        {
            _playItem.Text = playing ? "Pause" : "Play";
            _playItem.Tag = playing ? TrayMenu.PauseGlyph : TrayMenu.PlayGlyph;
        }
        if (_songItem is not null) _songItem.Text = song is null ? "Nothing playing" : Shorten(song.Title + (song.Artist.Length > 0 ? " · " + song.Artist : ""), 48);
        var text = song is null ? "MusicDeck" : $"{(playing ? "Playing" : "Paused")}: {song.Title}" + (song.Artist.Length > 0 ? "\n" + song.Artist : "");
        _tray.Text = Shorten(text, 127);
    }

    private static string Shorten(string s, int max) => s.Length > max ? s[..(max - 1)] + "…" : s;

    /// <summary>The followed-playlists timer: held here so the collector doesn't stop it.</summary>
    private System.Threading.Timer? _follow;

    /// <summary>A note from the tray icon (Windows shows it as a notification); a click runs <paramref name="click"/>.</summary>
    public void Note(string title, string text, Action? click = null)
    {
        if (_tray is null) return;
        _balloonClick = click;
        _tray.ShowBalloonTip(5000, title, text, Forms.ToolTipIcon.None);
    }

    // ---------- files opened with MusicDeck ----------

    private static string OpenRequests => Path.Combine(Paths.Data, "open");

    /// <summary>A second MusicDeck.exe started with files leaves them for the running one.</summary>
    public static void HandOver(List<string> files)
    {
        try
        {
            Directory.CreateDirectory(OpenRequests);
            var path = Path.Combine(OpenRequests, Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllLines(path + ".tmp", files);
            File.Move(path + ".tmp", path);
        }
        catch (Exception e) { Log.Write(e, "Open hand-over"); }
    }

    private void WatchForOpens()
    {
        try
        {
            Directory.CreateDirectory(OpenRequests);
            _openWatcher = new FileSystemWatcher(OpenRequests, "*.txt") { EnableRaisingEvents = true };
            _openWatcher.Renamed += (_, e) => Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    var files = File.ReadAllLines(e.FullPath).Where(File.Exists).ToList();
                    File.Delete(e.FullPath);
                    PlayFiles(files);
                }
                catch (IOException) { }
            });
        }
        catch (Exception e) { Log.Write(e, "Open watcher"); }
    }

    public static void PlayFiles(List<string> files)
    {
        var songs = files.Where(Library.IsAudio).Select(f => Library.Get(f) ?? Library.Read(f)).ToList();
        if (songs.Count > 0) Player.PlayList(songs);
    }

    // ---------- the window ----------

    /// <summary>"MusicDeck.exe --quit" leaves a request file: exit when it appears.</summary>
    private void WatchForQuit()
    {
        try
        {
            try { File.Delete(Paths.QuitRequest); } catch { }
            _quitWatcher = new FileSystemWatcher(Paths.Data, "*.request") { EnableRaisingEvents = true };
            void Seen(object _, FileSystemEventArgs e) => Dispatcher.BeginInvoke(() =>
            {
                if (!_exiting && string.Equals(e.FullPath, Paths.QuitRequest, StringComparison.OrdinalIgnoreCase)) Quit();
            });
            _quitWatcher.Created += Seen;
            _quitWatcher.Changed += Seen;
        }
        catch (Exception e) { Log.Write(e, "Quit watcher"); }
    }

    public void ShowWindow()
    {
        if (_window is null || _exiting) return;
        MiniPlayer.CloseIfOpen();
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    public MainWindow? Window => _window;

    public void Quit()
    {
        _exiting = true;
        _clock.Stop();
        Link.Shutdown();
        Player.Shutdown();
        MediaControls.Stop();
        Library.StopWatching();
        Playlists.StopWatching();
        _quitWatcher?.Dispose();
        _openWatcher?.Dispose();
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        _window?.Close();
        Shutdown();
    }

    /// <summary>Gives a window Windows' dark title bar.</summary>
    public static void DarkTitleBar(Window window) =>
        window.SourceInitialized += (_, _) => Native.DarkTitleBar(new WindowInteropHelper(window).Handle);

    public static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception e) { Log.Write(e, "Open folder"); }
    }

    public static void ShowInFolder(string file)
    {
        try
        {
            if (File.Exists(file)) FolderWindow.Show(file);
            else OpenFolder(Path.GetDirectoryName(file)!);
        }
        catch (Exception e) { Log.Write(e, "Show in folder"); }
    }

    public static void OpenLink(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception e) { Log.Write(e, "Open link"); }
    }

    // ---------- start with Windows (HKCU Run, "--tray") ----------

    public static bool StartsWithWindows
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue("MusicDeck") is string;
            }
            catch { return false; }
        }
        set
        {
            if (IsTestCopy) return;
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey);
                if (value && Environment.ProcessPath is { } exe) key.SetValue("MusicDeck", $"\"{exe}\" --tray");
                else key.DeleteValue("MusicDeck", throwOnMissingValue: false);
            }
            catch (Exception e) { Log.Write(e, "Start with Windows"); }
        }
    }
}

/// <summary>Shared wording for times.</summary>
internal static class Text
{
    public static string Time(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    public static string Time(double seconds) => seconds > 0 ? Time(TimeSpan.FromSeconds(Math.Round(seconds))) : "";

    public static string Songs(int n) => n == 1 ? "1 song" : $"{n:N0} songs";

    public static string Length(IEnumerable<Song> songs)
    {
        var total = TimeSpan.FromSeconds(songs.Sum(s => s.Seconds));
        return total.TotalHours >= 1 ? $"{(int)total.TotalHours} h {total.Minutes} min" : $"{(int)total.TotalMinutes} min";
    }
}
