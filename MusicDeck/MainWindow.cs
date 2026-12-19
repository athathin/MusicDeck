using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MusicDeck.Services;

namespace MusicDeck;

/// <summary>
/// MusicDeck's window: pages on the left (Songs, Albums, Playlists, Stream, Queue, Now playing, Settings), the page on the
/// right, and the player along the bottom.
/// </summary>
internal sealed partial class MainWindow : Window
{
    private readonly Grid _right = new();
    private readonly StackPanel _nav = new() { Margin = new Thickness(10, 0, 10, 10) };
    private string _page = "Songs";
    private readonly System.Windows.Threading.DispatcherTimer _redrawSoon = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly System.Windows.Threading.DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private static MainWindow? _instance;

    public static readonly string[] Pages = ["Songs", "Albums", "Playlists", "Stream", "Queue", "Playing", "Settings", "Year", "Stats"];

    public MainWindow()
    {
        _instance = this;
        Title = "MusicDeck";
        Width = 1180;
        Height = 800;
        MinWidth = 900;
        MinHeight = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Ui.R("Bg");
        Foreground = Ui.R("Text");
        FontFamily = new FontFamily("Segoe UI");
        UseLayoutRounding = true;
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/icon.ico"));
        App.DarkTitleBar(this);

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition());
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _column.Background = Ui.R("Panel");
        _column.BorderBrush = Ui.R("Line");
        Grid.SetColumn(_column, 2);
        top.Children.Add(_column);
        top.Children.Add(new Border { Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(0, 0, 1, 0), Child = Sidebar() });
        Grid.SetColumn(_right, 1);
        top.Children.Add(_right);
        body.Children.Add(top);
        var bar = PlayerBar();
        Grid.SetRow(bar, 1);
        body.Children.Add(bar);
        Content = body;
        SizeChanged += (_, e) => { if ((e.PreviousSize.Width >= 1040) != (e.NewSize.Width >= 1040)) UpdateColumn(true); };

        _page = Pages.Contains(Store.Current.Page) && Store.Current.Page != "Settings" ? Store.Current.Page : "Songs";
        void Soon(params string[] pages) => Dispatcher.BeginInvoke(() =>
        {
            if (pages.Length > 0 && !pages.Contains(_page)) { FillNav(); return; }
            _redrawSoon.Stop();
            _redrawSoon.Start();
        });
        Library.Changed += () => Soon("Songs", "Albums", "Playlists");
        Library.Changed += () => Dispatcher.BeginInvoke(UpdateBar);
        Playlists.Changed += () => Soon("Playlists");
        Stats.Changed += () => Soon("Playlists");
        Player.Changed += PlayerChanged;
        Remote.Changed += UpdateDevice;
        Link.Changed += () => Dispatcher.BeginInvoke(DeckUpdates.SettingsKit.Refresh);
        // a theme switch: the page, the Now playing column and the bar are drawn again (colors kept for hover and the like follow)
        DeckUpdates.Theme.Changed += () => { Redraw(); UpdateColumn(true); UpdateBar(); };
        SetUpTaskbar();
        _redrawSoon.Tick += (_, _) =>
        {
            _redrawSoon.Stop();
            if (IsVisible) Redraw();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { Redraw(); _tick.Start(); }
            else _tick.Stop();
        };
        _tick.Tick += (_, _) => Tick();

        // keys: Space plays/pauses (not while typing), Ctrl+arrows skip, Ctrl+F searches, Ctrl+1..7 pages
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.FocusedElement is TextBox) return;
            if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None) { Player.Toggle(); e.Handled = true; }
            else if (e.Key == Key.MediaPlayPause) { Player.Toggle(); e.Handled = true; }
        };
        void Bind(Key key, ModifierKeys mods, Action run) => InputBindings.Add(new KeyBinding(new Command(run), key, mods));
        for (var i = 0; i < Pages.Length; i++)
        {
            var page = Pages[i];
            Bind(Key.D1 + i, ModifierKeys.Control, () => Go(page));
        }
        Bind(Key.Right, ModifierKeys.Control, Player.Next);
        Bind(Key.Left, ModifierKeys.Control, Player.Previous);
        Bind(Key.Up, ModifierKeys.Control, () => Player.SetVolume(Store.Current.Volume + 0.05));
        Bind(Key.Down, ModifierKeys.Control, () => Player.SetVolume(Store.Current.Volume - 0.05));
        Bind(Key.F, ModifierKeys.Control, () =>
        {
            if (_page is not ("Songs" or "Stream")) Go("Songs");
            Dispatcher.BeginInvoke(() => { _searchBox?.Focus(); _searchBox?.SelectAll(); }, System.Windows.Threading.DispatcherPriority.Input);
        });
        Bind(Key.L, ModifierKeys.Control, () => Go(_page == "Playing" ? "Songs" : "Playing"));
        Bind(Key.M, ModifierKeys.Control, MiniPlayer.Open);
        Redraw();
        UpdateBar();
        Loaded += (_, _) => UpdateColumn(true);
    }

    public void Go(string page)
    {
        if (page == "Settings")
        {
            // (the settings are a window of their own, the same in every Deck app)
            ShowSettings();
            return;
        }
        _page = Pages.Contains(page) ? page : "Songs";
        Store.Update(s => s.Page = _page);
        Redraw();
    }

    public void Redraw()
    {
        FillNav();
        _right.Children.Clear();
        _searchBox = null;
        _pageLyrics = null;
        UIElement page;
        try
        {
            page = _page switch
            {
                "Albums" => AlbumsPage(),
                "Playlists" => PlaylistsPage(),
                "Stream" => StreamPage(),
                "Queue" => QueuePage(),
                "Playing" => PlayingPage(),
                "Year" => YearPage(),
                "Stats" => StatsPage(),
                _ => SongsPage()
            };
        }
        catch (Exception e)
        {
            Log.Write(e, "Page " + _page);
            page = Page(_page, Ui.Muted("This page couldn't be shown: " + e.Message + " (details in error.log in the data folder).", 14));
        }
        _right.Children.Add(page);
    }

    private string? _shownSong;
    private int _shownQueueCount = -1;

    private void PlayerChanged()
    {
        UpdateBar();
        UpdateTaskbar();
        UpdateColumn();
        var id = Player.Current?.Id;
        if (_page == "Queue" && (Player.Queue.Count != _shownQueueCount || id != _shownSong)) Redraw();
        else if (_page == "Playing" && id != _shownSong) Redraw();
        _shownSong = id;
        _shownQueueCount = Player.Queue.Count;
        FillNav();
    }

    // ---------- the left side ----------

    private UIElement Sidebar()
    {
        var dock = new DockPanel();
        var title = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(20, 18, 12, 18) };
        title.Children.Add(new Image { Source = new BitmapImage(new Uri("pack://application:,,,/Assets/icon-256.png")), Width = 28, Height = 28 });
        title.Children.Add(new TextBlock { Text = "MusicDeck", FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(title, Dock.Top);
        dock.Children.Add(title);

        var bottom = new StackPanel { Margin = new Thickness(10, 8, 10, 12) };
        bottom.Children.Add(NavButton("", "Settings", () => Go("Settings"), false));
        bottom.Children.Add(Ui.Muted("MusicDeck " + App.VersionText, 11.5, new Thickness(12, 8, 0, 0)));
        var bottomBorder = new Border { BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Child = bottom };
        DockPanel.SetDock(bottomBorder, Dock.Bottom);
        dock.Children.Add(bottomBorder);
        dock.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _nav });
        return dock;
    }


    private void FillNav()
    {
        _nav.Children.Clear();
        var songs = Library.Count;
        _nav.Children.Add(NavButton("", "Songs", () => Go("Songs"), _page == "Songs", songs > 0 ? songs.ToString("N0") : null));
        _nav.Children.Add(NavButton("", "Albums", () => Go("Albums"), _page == "Albums"));
        _nav.Children.Add(NavButton("", "Playlists", () => Go("Playlists"), _page == "Playlists"));
        _nav.Children.Add(NavButton("", "Stream", () => Go("Stream"), _page == "Stream"));
        _nav.Children.Add(NavButton("", "Queue", () => Go("Queue"), _page == "Queue", Player.Queue.Count > 0 ? Player.Queue.Count.ToString() : null));
        _nav.Children.Add(NavButton("\uE9D2", "Your year", () => Go("Year"), _page == "Year"));
        _nav.Children.Add(NavButton("\uE9D9", "Statistics", () => Go("Stats"), _page == "Stats"));
    }

    private static Button NavButton(string glyph, string label, Action click, bool current, string? count = null)
    {
        var row = new DockPanel();
        if (count is not null)
        {
            var c = new TextBlock { Text = count, FontSize = 12, Foreground = Ui.R("Muted"), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(c, Dock.Right);
            row.Children.Add(c);
        }
        var icon = Ui.Glyph(glyph, 15, current ? Ui.R("Text") : Ui.R("Muted"));
        icon.Width = 22;
        row.Children.Add(icon);
        row.Children.Add(new TextBlock { Text = label, FontSize = 14, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var b = new Button
        {
            Content = row,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 2),
            Background = current ? Ui.R("Card") : Brushes.Transparent
        };
        Ui.AutomationName(b, label);
        b.Click += (_, _) => click();
        return b;
    }

    // ---------- the player along the bottom ----------

    private Grid _barCover = new();
    private readonly Marquee _barTitle = new();
    private readonly TextBlock _barArtist = new() { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis };
    private Button _barHeart = null!, _playButton = null!, _shuffleButton = null!, _repeatButton = null!, _timerButton = null!, _lyricsButton = null!, _deviceButton = null!;
    private readonly Border _deviceStrip = new() { Visibility = Visibility.Collapsed, Padding = new Thickness(0, 3, 16, 4) };
    private readonly TextBlock _deviceText = new() { FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Slider _seek = new() { Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _elapsed = new() { FontSize = 11.5, Width = 46, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _total = new() { FontSize = 11.5, Width = 46, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _volume = new() { Minimum = 0, Maximum = 1, Width = 92, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _timerText = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
    private bool _seeking;
    private string? _barSong = "\0";

    private Border PlayerBar()
    {
        var grid = new Grid { Height = 88, Margin = new Thickness(16, 0, 16, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 220 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star), MinWidth = 300 });

        // left: cover, then the title with the heart right after it, then the artist
        var left = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        _barCover = new Grid { Width = 56, Height = 56, Cursor = Cursors.Hand };
        _barCover.MouseLeftButtonUp += (_, _) => { if (ActualWidth >= 1040) { if (!Store.Current.NowPlayingColumn) ToggleColumn(); } else Go("Playing"); };
        DockPanel.SetDock(_barCover, Dock.Left);
        left.Children.Add(_barCover);
        _barHeart = Ui.IconButton("", "Favorite", () =>
        {
            if (Player.Current is { } s) Playlists.SetFavorite(s, !Playlists.IsFavorite(s));
            Dispatcher.BeginInvoke(UpdateBar, System.Windows.Threading.DispatcherPriority.Background);
        });
        _barHeart.Margin = new Thickness(4, -6, 0, -6);   // right after the title, without making its line taller
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 6, 0) };
        _barArtist.Foreground = Ui.R("Muted");
        _barTitle.Block.FontSize = 14;
        _barTitle.Block.FontWeight = FontWeights.SemiBold;
        names.Children.Add(new TitleRow(_barTitle, _barHeart));
        names.Children.Add(_barArtist);
        left.Children.Add(names);
        // right-click the song playing (its title or cover): the song's own menu and the sleep timer
        foreach (var target in new Panel[] { names, _barCover })
        {
            target.Background ??= Brushes.Transparent;
            target.ContextMenuOpening += (_, e) =>
            {
                e.Handled = true;
                if (NowPlayingMenu() is { } menu) { menu.PlacementTarget = names; menu.Placement = PlacementMode.Top; menu.IsOpen = true; }
            };
            target.ContextMenu = new ContextMenu();   // (ContextMenuOpening only comes when there is one; the real one is made fresh)
        }
        grid.Children.Add(left);

        // middle: buttons, then the seek bar
        var middle = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        _shuffleButton = Ui.IconButton("", "Shuffle", Player.ToggleShuffle, 15);
        var prev = Ui.IconButton("", "Previous", Player.Previous, 16, "Previous (Ctrl+Left)");
        _playButton = new Button { Width = 40, Height = 40, Padding = new Thickness(0), Style = Ui.S("AccentButton"), Margin = new Thickness(8, 0, 8, 0) };
        _playButton.Resources.Add(typeof(Border), new Style(typeof(Border)) { Setters = { new Setter(Border.CornerRadiusProperty, new CornerRadius(20)) } });
        _playButton.Click += (_, _) => Player.Toggle();
        Ui.AutomationName(_playButton, "Play");
        var next = Ui.IconButton("", "Next", Player.Next, 16, "Next (Ctrl+Right)");
        _repeatButton = Ui.IconButton("", "Repeat", Player.CycleRepeat, 15);
        foreach (var b in new[] { _shuffleButton, prev, _playButton, next, _repeatButton }) buttons.Children.Add(b);
        middle.Children.Add(buttons);
        var seekRow = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        _elapsed.Foreground = _total.Foreground = Ui.R("Muted");
        DockPanel.SetDock(_elapsed, Dock.Left);
        DockPanel.SetDock(_total, Dock.Right);
        _elapsed.Margin = new Thickness(0, 0, 10, 0);
        _total.Margin = new Thickness(10, 0, 0, 0);
        seekRow.Children.Add(_elapsed);
        seekRow.Children.Add(_total);
        seekRow.Children.Add(_seek);
        Ui.AutomationName(_seek, "Position in the song");
        _seek.PreviewMouseLeftButtonDown += (_, _) => _seeking = true;
        _seek.PreviewMouseLeftButtonUp += (_, _) =>
        {
            _seeking = false;
            Player.Seek(TimeSpan.FromSeconds(_seek.Value));
        };
        _seek.ValueChanged += (_, _) =>
        {
            if (_seeking) _elapsed.Text = Text.Time(TimeSpan.FromSeconds(_seek.Value));
        };
        _seek.KeyUp += (_, e) => { if (e.Key is Key.Left or Key.Right or Key.PageUp or Key.PageDown or Key.Home or Key.End) Player.Seek(TimeSpan.FromSeconds(_seek.Value)); };
        _seek.SmallChange = 5;
        _seek.LargeChange = 15;
        middle.Children.Add(seekRow);
        Grid.SetColumn(middle, 1);
        grid.Children.Add(middle);

        // right: lyrics, queue, sleep timer, volume
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        _lyricsButton = Ui.IconButton("", "Lyrics", () => Go(_page == "Playing" ? "Songs" : "Playing"), 15, "Lyrics (Ctrl+L)");
        right.Children.Add(_lyricsButton);
        _columnButton = Ui.IconButton("\uE8A0", "Now playing column", ToggleColumn, 15);
        right.Children.Add(_columnButton);
        right.Children.Add(Ui.IconButton("", "Queue", () => Go("Queue"), 15, "Queue"));
        right.Children.Add(Ui.IconButton("", "Mini player", MiniPlayer.Open, 15, "Mini player (Ctrl+M)"));
        _timerText.Foreground = Ui.R("AccentHover");
        _timerButton = Ui.IconButton("", "Sleep timer", OpenTimerMenu, 15, "Sleep timer");
        right.Children.Add(_timerButton);
        right.Children.Add(_timerText);
        _deviceButton = Ui.IconButton("\uE772", "Play on another device", OpenDeviceMenu, 15, "Play on another device");
        right.Children.Add(_deviceButton);
        var speaker = Ui.IconButton("", "Mute", () =>
        {
            var v = Player.Volume;
            if (v > 0) { _beforeMute = v; Player.SetVolume(0); }
            else Player.SetVolume(_beforeMute > 0 ? _beforeMute : 0.6);
            _volume.Value = Player.Volume;
        }, 15);
        right.Children.Add(speaker);
        _volume.Value = Player.Volume;
        Ui.AutomationName(_volume, "Volume");
        _volume.ValueChanged += (_, _) =>
        {
            if (Math.Abs(Player.Volume - _volume.Value) > 0.001) Player.SetVolume(_volume.Value);
            ((TextBlock)speaker.Content).Text = _volume.Value < 0.01 ? "" : _volume.Value < 0.4 ? "" : "";
        };
        right.Children.Add(_volume);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);

        // like Spotify: a band under the bar while the music plays on the phone
        _deviceStrip.Child = _deviceText;
        _deviceStrip.Cursor = Cursors.Hand;
        _deviceStrip.MouseLeftButtonUp += (_, _) => OpenDeviceMenu();
        var whole = new DockPanel();
        DockPanel.SetDock(_deviceStrip, Dock.Bottom);
        whole.Children.Add(_deviceStrip);
        whole.Children.Add(grid);
        return new Border { Background = Ui.R("Panel"), BorderBrush = Ui.R("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Child = whole };
    }

    private double _beforeMute;

    /// <summary>The devices button and the band: which device plays the music.</summary>
    private void UpdateDevice()
    {
        var on = Remote.Playing;
        _deviceStrip.Visibility = on is null ? Visibility.Collapsed : Visibility.Visible;
        _deviceStrip.Background = Ui.R("Accent");
        _deviceText.Text = on is null ? "" : "Playing on " + on;
        Lit(_deviceButton, on is not null, on is null ? "Play on another device" : "Playing on " + on);
    }

    /// <summary>Like Spotify's devices list: this PC and the paired phones that are reachable now.</summary>
    private void OpenDeviceMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _deviceButton, Placement = PlacementMode.Top };
        menu.Items.Add(new MenuItem { Header = "Play on", IsEnabled = false });
        MenuItem Device(string glyph, string name, bool current, Action pick)
        {
            var item = new MenuItem { Header = name.Replace("_", "__"), Icon = Ui.Glyph(glyph, 14, current ? Ui.R("AccentHover") : Ui.R("Text")) };
            if (current) { item.FontWeight = FontWeights.SemiBold; item.Foreground = Ui.R("AccentHover"); }
            System.Windows.Automation.AutomationProperties.SetName(item, name);
            item.Click += (_, _) => { if (!current) pick(); };
            return item;
        }
        menu.Items.Add(Device("\uE7F4", "This PC", Remote.Playing is null, Remote.SwitchHere));
        if (!Store.Current.PhoneLink)
        {
            var on = new MenuItem { Header = "Connect a phone…" };
            on.Click += (_, _) => { Store.Update(x => x.PhoneLink = true); ShowSettings("Phone"); };
            menu.Items.Add(on);
        }
        else
        {
            var phones = Remote.Devices();
            foreach (var name in phones) menu.Items.Add(Device("\uE8EA", name, Remote.Playing == name, () => Remote.SwitchTo(name)));
            if (Remote.Playing is { } gone && !phones.Contains(gone)) menu.Items.Add(Device("\uE8EA", gone, true, () => { }));
            if (phones.Count == 0)
                menu.Items.Add(new MenuItem { Header = Store.Current.PairedPhones.Count == 0 ? "No phone paired yet" : "No phone around (open MusicDeck on it)", IsEnabled = false });
            var pair = new MenuItem { Header = Store.Current.PairedPhones.Count == 0 ? "Pair a phone…" : "Phone settings…" };
            pair.Click += (_, _) => ShowSettings("Phone");
            menu.Items.Add(pair);
        }
        menu.IsOpen = true;
    }

    private void OpenTimerMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _timerButton, Placement = PlacementMode.Top };
        foreach (var item in TimerItems()) menu.Items.Add(item);
        menu.IsOpen = true;
    }

    /// <summary>The sleep timer's choices (the clock button's menu, and "Sleep timer ›" on the song playing).</summary>
    private static List<Control> TimerItems()
    {
        var items = new List<Control>();
        foreach (var m in new[] { 15, 30, 45, 60, 90, 120 })
            items.Add(Ui.Item(m < 60 ? $"In {m} minutes" : m == 60 ? "In 1 hour" : $"In {m / 60.0:0.#} hours", () => Player.SleepIn(TimeSpan.FromMinutes(m))));
        items.Add(Ui.Item("At the end of this song", Player.SleepAtEndOfSong, Player.SleepAfterSong));
        if (Player.SleepAt is not null || Player.SleepAfterSong)
        {
            items.Add(new Separator());
            items.Add(Ui.Item("Turn the timer off", Player.CancelSleep, glyph: ""));
        }
        return items;
    }

    /// <summary>The menu of the song playing, as a song list's (queue, playlists, radio, details, trim, speed, folder) plus the sleep timer.</summary>
    private ContextMenu? NowPlayingMenu()
    {
        if (Player.Current is not { } song) return null;
        var one = new List<Song> { song };
        var menu = new ContextMenu();
        menu.Items.Add(Ui.Item("Add to queue", () => Player.AddToQueue(one), glyph: ""));
        menu.Items.Add(SongList.AddToPlaylistMenu(one));
        menu.Items.Add(Ui.Item("Start radio", () => Player.StartRadio(song), glyph: ""));
        if (song.IsStream && Streaming.Ready && Downloads.FileFor(song) is null && Downloads.State(song.StreamId) is null)
            menu.Items.Add(Ui.Item("Download", () => SongList.StartDownloads(one), glyph: ""));
        foreach (var item in SongList.DownloadItems(song, this)) menu.Items.Add(item);
        menu.Items.Add(new Separator());
        if (song.IsStream) menu.Items.Add(Ui.Item("Open on " + song.SourceName, () => App.OpenLink(Streaming.Link(song.StreamId)), glyph: ""));
        else menu.Items.Add(Ui.Item("Edit details…", () => TagEditor.Edit(this, one), glyph: ""));
        menu.Items.Add(Ui.Item(Trims.For(song)?.Trimmed == true ? "Change the trim…" : "Trim start and end…", () => TrimEditor.Open(this, song), glyph: ""));
        menu.Items.Add(Ui.Item(Trims.For(song) is { Sped: true } t ? $"Speed ({SpeedEditor.Show(t.Speed)})…" : "Speed and pitch…", () => SpeedEditor.Open(this, song), glyph: ""));
        if (!song.IsStream) menu.Items.Add(Ui.Item("Show in folder", () => App.ShowInFolder(song.Id), glyph: ""));
        menu.Items.Add(new Separator());
        var timer = new MenuItem { Header = Ui.IconText("", Player.SleepAt is { } at ? $"Sleep timer ({at.ToLocalTime():HH:mm})" : Player.SleepAfterSong ? "Sleep timer (end of song)" : "Sleep timer", null, 13) };
        Ui.AutomationName(timer, "Sleep timer");
        foreach (var item in TimerItems()) timer.Items.Add(item);
        menu.Items.Add(timer);
        return menu;
    }

    private void UpdateBar()
    {
        var song = Player.Current;
        if (song?.Id != _barSong)
        {
            _barSong = song?.Id;
            _barCover.Children.Clear();
            _barCover.Children.Add(Covers.Tile(song, 56, 6));
        }
        _barTitle.Text = song?.Title ?? "Nothing playing";
        _barArtist.Text = song is null ? (Library.Count > 0 ? "Pick a song, or press Space to play everything" : "") : song.ArtistOrUnknown + (song.IsStream ? "  ·  " + song.SourceName : "");
        _barHeart.Visibility = song is null ? Visibility.Hidden : Visibility.Visible;
        var fav = song is not null && Playlists.IsFavorite(song);
        ((TextBlock)_barHeart.Content).Text = fav ? "" : "";
        ((TextBlock)_barHeart.Content).Foreground = fav ? Ui.R("Accent") : Ui.R("Text");
        var playing = Player.State is PlayState.Playing;
        _playButton.Content = Player.State == PlayState.Loading
            ? Ui.Glyph("", 16, Brushes.White)
            : Ui.Glyph(playing ? "" : "", 16, Brushes.White);
        Ui.AutomationName(_playButton, playing ? "Pause" : "Play");
        _playButton.ToolTip = (playing ? "Pause" : "Play") + " (Space)";
        Lit(_shuffleButton, Player.Shuffle, Player.Shuffle ? "Shuffle is on" : "Shuffle is off");
        var repeat = Player.Repeat;
        ((TextBlock)_repeatButton.Content).Text = repeat == "one" ? "" : "";
        Lit(_repeatButton, repeat != "off", repeat switch { "all" => "Repeat: the whole queue", "one" => "Repeat: this song", _ => "Repeat is off" });
        Lit(_timerButton, Player.SleepAt is not null || Player.SleepAfterSong, "Sleep timer");
        Lit(_lyricsButton, _page == "Playing", "Lyrics (Ctrl+L)");
        Lit(_columnButton, Store.Current.NowPlayingColumn, Store.Current.NowPlayingColumn ? "Hide the Now playing column" : "Show the Now playing column");
        if (Math.Abs(_volume.Value - Player.Volume) > 0.001) _volume.Value = Player.Volume;
        UpdateDevice();
        Tick();
    }

    private static void Lit(Button b, bool on, string tip)
    {
        ((TextBlock)b.Content).Foreground = on ? Ui.R("AccentHover") : Ui.R("Text");
        b.ToolTip = tip;
    }

    /// <summary>Four times a second: the seek bar, the times, the sleep timer, the lyrics line.</summary>
    private int _taskbarTicks;

    private void Tick()
    {
        if (++_taskbarTicks % 8 == 0) UpdateTaskbar();   // every two seconds is plenty for a bar that small
        var pos = Player.Position;
        var dur = Player.Duration;
        if (!_seeking)
        {
            _seek.Maximum = Math.Max(1, dur.TotalSeconds);
            _seek.Value = Math.Min(_seek.Maximum, pos.TotalSeconds);
            _elapsed.Text = Player.Current is null ? "" : Text.Time(pos);
        }
        _seek.IsEnabled = Player.Current is not null;
        _total.Text = dur > TimeSpan.Zero ? Text.Time(dur) : "";
        _timerText.Text = Player.SleepAt is { } at ? Text.Time(at - DateTime.UtcNow < TimeSpan.Zero ? TimeSpan.Zero : at - DateTime.UtcNow) : Player.SleepAfterSong ? "end of song" : "";
        // lyrics follow what you hear: the sound handed to the device is ahead of it by the output's delay
        var heard = Player.State == PlayState.Playing ? pos - Player.OutputLag : pos;
        _pageLyrics?.Tick(heard);
        _columnLyrics?.Tick(heard);
    }

    // ---------- shared page pieces ----------

    /// <summary>A page: a title row (with buttons on the right), then its content (scrolling unless it scrolls itself).</summary>
    private static UIElement Page(string title, UIElement content, params UIElement[] buttons) => Page(title, null, content, true, buttons);

    private static UIElement Page(string title, string? subtitle, UIElement content, bool scroll, params UIElement[] buttons)
    {
        var dock = new DockPanel { Margin = new Thickness(32, 24, 26, 0) };
        var head = new DockPanel { Margin = new Thickness(0, 0, 6, 14) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var b in buttons)
        {
            if (b is FrameworkElement fe) fe.Margin = new Thickness(8, 0, 0, 0);
            right.Children.Add(b);
        }
        DockPanel.SetDock(right, Dock.Right);
        head.Children.Add(right);
        var titles = new StackPanel();
        titles.Children.Add(Ui.PageTitle(title));
        if (subtitle is not null) titles.Children.Add(Ui.Muted(subtitle, 13, new Thickness(0, 2, 0, 0)));
        head.Children.Add(titles);
        DockPanel.SetDock(head, Dock.Top);
        dock.Children.Add(head);
        if (scroll)
        {
            if (content is FrameworkElement f) f.Margin = new Thickness(0, 0, 6, 28);
            dock.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = content });
        }
        else
        {
            if (content is FrameworkElement f && f.Margin == default) f.Margin = new Thickness(0, 0, 0, 12);
            dock.Children.Add(content);
        }
        return dock;
    }

    /// <summary>
    /// A reading page (Settings, Your year, Statistics): title and content in one column centred in the window, the way
    /// Spotify lays out its settings; the whole page scrolls, its scroll bar at the window's edge.
    /// </summary>
    private static UIElement CenteredPage(string title, UIElement content, params UIElement[] buttons)
    {
        var column = new DockPanel { MaxWidth = 880, Margin = new Thickness(40, 24, 40, 32) };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var b in buttons)
        {
            if (b is FrameworkElement fe) fe.Margin = new Thickness(8, 0, 0, 0);
            right.Children.Add(b);
        }
        DockPanel.SetDock(right, Dock.Right);
        head.Children.Add(right);
        head.Children.Add(Ui.PageTitle(title));
        DockPanel.SetDock(head, Dock.Top);
        column.Children.Add(head);
        if (content is FrameworkElement f)
        {
            f.Margin = new Thickness(0);
            f.MaxWidth = double.PositiveInfinity;
            f.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
        column.Children.Add(content);
        return new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = column };
    }

    private static Button AccentButton(string glyph, string text, Action click)
    {
        var b = new Button { Content = Ui.IconText(glyph, text, Brushes.White, 13), Style = Ui.S("AccentButton"), Padding = new Thickness(14, 8, 14, 8) };
        Ui.AutomationName(b, text);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>A moon button: plays the songs for a while, then stops, the last two minutes fading out.</summary>
    private static Button SleepPlayButton(Func<List<Song>> songs)
    {
        var b = Ui.IconButton("", "Play with a sleep timer", () => { }, 15, "Play with a sleep timer");
        b.Margin = new Thickness(6, 0, 0, 0);
        b.Click += (_, _) =>
        {
            var list = songs();
            if (list.Count == 0) return;
            var menu = new ContextMenu { PlacementTarget = b };
            menu.Items.Add(new MenuItem { Header = "Play, then stop (the last 2 minutes fade out)", IsEnabled = false });
            foreach (var shuffle in new[] { false, true })
            {
                if (shuffle) menu.Items.Add(new Separator());
                foreach (var m in new[] { 15, 30, 45, 60, 90 })
                {
                    var label = (m < 60 ? $"For {m} minutes" : m == 60 ? "For 1 hour" : "For 1.5 hours") + (shuffle ? ", shuffled" : "");
                    menu.Items.Add(Ui.Item(label, () =>
                    {
                        Player.PlayList(list, shuffle ? Random.Shared.Next(list.Count) : 0, shuffle: shuffle);
                        Player.SleepIn(TimeSpan.FromMinutes(m), TimeSpan.FromMinutes(2));
                    }));
                }
            }
            menu.IsOpen = true;
        };
        return b;
    }

    private static Button PlainButton(string glyph, string text, Action click)
    {
        var b = new Button { Content = Ui.IconText(glyph, text, null, 13), Padding = new Thickness(12, 8, 12, 8) };
        Ui.AutomationName(b, text);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Asks for a playlist name (new, or renaming); null when cancelled.</summary>
    public static string? AskPlaylistName(string title, string initial)
    {
        var owner = _instance ?? Application.Current.MainWindow;
        while (true)
        {
            var name = Dialog.Ask(owner!, title, "A name for the playlist:", initial, title.StartsWith("Rename") ? "Rename" : "Create")?.Trim();
            if (name is null) return null;
            if (!Playlists.ValidName(name)) { Dialog.Tell(owner!, title, "A name can't be empty or use \\ / : * ? \" < > |."); initial = name; continue; }
            if (!name.Equals(initial, StringComparison.OrdinalIgnoreCase) && Playlists.Exists(name)) { Dialog.Tell(owner!, title, $"There's already a playlist called {name}."); initial = name; continue; }
            return name;
        }
    }
}
