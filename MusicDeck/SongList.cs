using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MusicDeck.Services;

namespace MusicDeck;

/// <summary>A row in a song list (what the list's template shows).</summary>
internal sealed class SongRow(Song song, int number) : INotifyPropertyChanged
{
    public Song Song { get; } = song;
    public string Number { get; } = number.ToString();
    public string Title => Song.Title;
    public string Artist => Song.ArtistOrUnknown + (Song.IsStream ? "  ·  " + Song.SourceName + (Downloads.State(Song.StreamId) switch
    {
        null => "",
        "queued" => "  ·  waiting to download",
        var pct => "  ·  downloading " + pct
    }) : "");

    /// <summary>A download moved on: the artist line shows it.</summary>
    public void DownloadChanged() => Raise(nameof(Artist));
    public string Album => Song.IsStream ? "" : Song.Album;
    public string Time => Text.Time(Song.Seconds);
    public bool Missing { get; } = !song.IsStream && !File.Exists(song.Id);

    private bool _playing, _favorite;
    public bool Playing { get => _playing; set { if (_playing != value) { _playing = value; Raise(nameof(Playing)); } } }
    public bool Favorite { get => _favorite; set { if (_favorite != value) { _favorite = value; Raise(nameof(Favorite)); Raise(nameof(Heart)); } } }
    public string Heart => _favorite ? "" : "";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// A list of songs (only the rows on screen are drawn, so thousands are fine): double-click plays, the heart marks a favorite,
/// right-click offers play next, add to queue, add to a playlist and the list's own actions.
/// </summary>
internal sealed class SongList
{
    private static DataTemplate? _template;

    public ListBox Box { get; }
    private readonly List<SongRow> _rows;
    private readonly Action<int> _play;

    /// <summary>Extra right-click items for this list (selected songs and their row numbers given).</summary>
    public Func<List<Song>, List<int>, IEnumerable<Control>>? ExtraMenu { get; init; }

    /// <summary>The row number column shows the position (playlists, queue) instead of the track number.</summary>
    public SongList(IReadOnlyList<Song> songs, Action<int> play, bool album = true)
    {
        _play = play;
        var favorites = new HashSet<string>(Playlists.Get(Playlists.FavoritesName)?.Songs.Select(s => s.Key) ?? []);
        _rows = songs.Select((s, i) => new SongRow(s, i + 1) { Favorite = favorites.Contains(s.Key) }).ToList();
        Box = new ListBox
        {
            Style = Ui.S("SongList"),
            ItemTemplate = Template(album),
            ItemsSource = _rows
        };
        Box.MouseDoubleClick += (_, e) =>
        {
            if (ItemUnder(e.OriginalSource) is { } row) _play(_rows.IndexOf(row));
        };
        Box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Box.SelectedItem is SongRow row) { _play(_rows.IndexOf(row)); e.Handled = true; }
        };
        Box.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is not Button { Tag: SongRow row } button) return;
            e.Handled = true;
            switch (button.Uid)
            {
                case "play":
                    _play(_rows.IndexOf(row));
                    break;
                case "more":
                    // the same menu as a right-click, for this song (or the selection it's part of)
                    if (!Box.SelectedItems.Contains(row)) Box.SelectedItem = row;
                    var selected = Box.SelectedItems.Cast<SongRow>().OrderBy(r => _rows.IndexOf(r)).ToList();
                    var menu = Menu(selected.Select(r => r.Song).ToList(), selected.Select(r => _rows.IndexOf(r)).ToList());
                    menu.PlacementTarget = button;
                    menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                    menu.IsOpen = true;
                    break;
                default:
                    var on = !row.Favorite;
                    Playlists.SetFavorite(row.Song, on);
                    foreach (var r in _rows.Where(r => r.Song.Key == row.Song.Key)) r.Favorite = on;
                    break;
            }
        }));
        Box.ContextMenuOpening += (_, e) =>
        {
            if (ItemUnder(e.OriginalSource) is { } row && !Box.SelectedItems.Contains(row)) Box.SelectedItem = row;
            var selected = Box.SelectedItems.Cast<SongRow>().OrderBy(r => _rows.IndexOf(r)).ToList();
            if (selected.Count == 0) { e.Handled = true; return; }
            Box.ContextMenu = Menu(selected.Select(r => r.Song).ToList(), selected.Select(r => _rows.IndexOf(r)).ToList());
        };
        Box.ContextMenu = new ContextMenu();
        // a streamed song the pointer rests on: its address is looked up already, so it starts sooner when played
        var hover = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        SongRow? hovered = null;
        hover.Tick += (_, _) =>
        {
            hover.Stop();
            if (hovered is { Song.IsStream: true } r) Streaming.Warm(r.Song);
        };
        Box.MouseMove += (_, e) =>
        {
            var row = ItemUnder(e.OriginalSource);
            if (row == hovered) return;
            hovered = row;
            hover.Stop();
            if (row is { Song.IsStream: true }) hover.Start();
        };
        Box.MouseLeave += (_, _) => { hovered = null; hover.Stop(); };
        Player.Changed += MarkPlaying;
        Downloads.Changed += DownloadsChanged;
        Box.Unloaded += (_, _) => { Player.Changed -= MarkPlaying; Downloads.Changed -= DownloadsChanged; };
        Box.Loaded += (_, _) =>
        {
            Player.Changed -= MarkPlaying; Player.Changed += MarkPlaying;
            Downloads.Changed -= DownloadsChanged; Downloads.Changed += DownloadsChanged;
            MarkPlaying();
        };
        MarkPlaying();
    }

    private void DownloadsChanged() => Box.Dispatcher.BeginInvoke(() =>
    {
        foreach (var r in _rows) if (r.Song.IsStream) r.DownloadChanged();
    });

    /// <summary>The song playing is shown in the accent color.</summary>
    private void MarkPlaying()
    {
        var id = Player.Current?.Id;
        foreach (var r in _rows) r.Playing = r.Song.Id == id;
    }

    public void ScrollToPlaying()
    {
        if (_rows.FirstOrDefault(r => r.Playing) is { } row) Box.ScrollIntoView(row);
    }

    private SongRow? ItemUnder(object source)
    {
        var d = source as DependencyObject;
        while (d is not null and not ListBoxItem) d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return (d as ListBoxItem)?.DataContext as SongRow;
    }

    private ContextMenu Menu(List<Song> songs, List<int> indexes)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Ui.Item(songs.Count == 1 ? "Play" : $"Play these {songs.Count}", () => _play(indexes[0]), glyph: ""));
        menu.Items.Add(Ui.Item("Play next", () => Player.PlayNext(songs), glyph: ""));
        menu.Items.Add(Ui.Item("Add to queue", () => Player.AddToQueue(songs), glyph: ""));
        menu.Items.Add(AddToPlaylistMenu(songs));
        if (songs.Count == 1) menu.Items.Add(Ui.Item("Start radio", () => Player.StartRadio(songs[0]), glyph: "\uEC05"));
        var streams = songs.Where(x => x.IsStream).ToList();
        if (streams.Count > 0 && Streaming.Ready)
            menu.Items.Add(Ui.Item(streams.Count == 1 ? "Download" : $"Download {streams.Count} songs", () => StartDownloads(streams), glyph: "\uE896"));
        if (songs.Count == 1)
            foreach (var item in DownloadItems(songs[0], Window.GetWindow(Box) ?? Application.Current.MainWindow!)) menu.Items.Add(item);
        if (ExtraMenu is not null)
        {
            var extra = ExtraMenu(songs, indexes).ToList();
            if (extra.Count > 0)
            {
                menu.Items.Add(new Separator());
                foreach (var item in extra) menu.Items.Add(item);
            }
        }
        menu.Items.Add(new Separator());
        if (songs.Count == 1 && songs[0].IsStream)
            menu.Items.Add(Ui.Item("Open on " + songs[0].SourceName, () => App.OpenLink(Streaming.Link(songs[0].StreamId)), glyph: ""));
        if (songs.All(s => !s.IsStream))
            menu.Items.Add(Ui.Item(songs.Count == 1 ? "Edit details…" : $"Edit details of {songs.Count} songs…", () => TagEditor.Edit(Window.GetWindow(Box) ?? Application.Current.MainWindow!, songs), glyph: "\uE70F"));
        if (songs.Count == 1)
        {
            menu.Items.Add(Ui.Item(Trims.For(songs[0])?.Trimmed == true ? "Change the trim…" : "Trim start and end…", () => TrimEditor.Open(Window.GetWindow(Box) ?? Application.Current.MainWindow!, songs[0]), glyph: "\uE7A8"));
            menu.Items.Add(Ui.Item(Trims.For(songs[0]) is { Sped: true } t ? $"Speed ({SpeedEditor.Show(t.Speed)})…" : "Speed and pitch…", () => SpeedEditor.Open(Window.GetWindow(Box) ?? Application.Current.MainWindow!, songs[0]), glyph: "\uEC4A"));
        }
        if (songs.Count == 1 && !songs[0].IsStream)
            menu.Items.Add(Ui.Item("Show in folder", () => App.ShowInFolder(songs[0].Id), glyph: ""));
        return menu;
    }

    /// <summary>"Cancel download" for a song waiting to download, "Remove download…" for one saved in Music\Downloads.</summary>
    public static IEnumerable<MenuItem> DownloadItems(Song song, Window owner)
    {
        if (song.IsStream && Downloads.State(song.StreamId) == "queued")
            yield return Ui.Item("Cancel download", () => Downloads.Cancel(song.StreamId), glyph: "\uE711");
        else if (Downloads.SavedFile(song) is { } saved)
            yield return Ui.Item("Remove download…", () => RemoveDownload(saved, song, owner), glyph: "\uE74D");
    }

    private static void RemoveDownload(string path, Song song, Window owner)
    {
        var stream = SavedLinks.StreamFor(path);
        if (!Dialog.Confirm(owner, $"Remove the download of {song.Title}?",
                "The file goes to the Recycle Bin." + (stream is not null ? " Playlists with it play the song from " + Streaming.SourceName(stream) + " again." : ""), "Remove"))
            return;
        try { Downloads.Remove(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            Dialog.Tell(owner, "Couldn't remove it", Player.Current?.Id == path ? "It's playing: play something else first, then remove it." : e.Message);
        }
    }

    /// <summary>Queues streamed songs for saving into Music\Downloads (the rows show how far along they are).</summary>
    public static void StartDownloads(List<Song> streams)
    {
        var added = Downloads.Add(streams);
        if (added == 0 && streams.Count > 0)
            App.Current.Note("MusicDeck", streams.Count == 1 ? "That song is already saved (or on its way)." : "Those songs are already saved (or on their way).");
    }

    /// <summary>"Add to playlist ›" with every playlist and "New playlist…".</summary>
    public static MenuItem AddToPlaylistMenu(List<Song> songs)
    {
        var item = new MenuItem { Header = Ui.IconText("", "Add to playlist", null, 13) };
        Ui.AutomationName(item, "Add to playlist");
        item.Items.Add(Ui.Item("New playlist…", () =>
        {
            if (MainWindow.AskPlaylistName("New playlist", "") is { } name) Playlists.Create(name, songs);
        }, glyph: ""));
        var lists = Playlists.All();
        if (lists.Count > 0) item.Items.Add(new Separator());
        foreach (var p in lists) item.Items.Add(Ui.Item(p.Name, () => Playlists.Add(p.Name, songs), glyph: p.Glyph));
        return item;
    }

    private static DataTemplate Template(bool album)
    {
        if (_template is not null && album) return _template;
        var albumColumn = album ? "<ColumnDefinition Width=\"0.7*\" />" : "<ColumnDefinition Width=\"0\" />";
        var xaml = $$"""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Grid Height="38">
                <Grid.ColumnDefinitions>
                  <ColumnDefinition Width="34" />
                  <ColumnDefinition Width="34" />
                  <ColumnDefinition Width="*" />
                  {{albumColumn}}
                  <ColumnDefinition Width="64" />
                  <ColumnDefinition Width="34" />
                  <ColumnDefinition Width="34" />
                </Grid.ColumnDefinitions>
                <TextBlock x:Name="Num" Text="{Binding Number}" FontSize="12" Foreground="#9A9DB0" VerticalAlignment="Center" />
                <Button Grid.Column="1" Uid="play" Tag="{Binding}" Width="30" Height="30" Padding="0" Background="Transparent" ToolTip="Play" Cursor="Hand" HorizontalAlignment="Left">
                  <TextBlock x:Name="P" Text="&#xE768;" FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" FontSize="13" Foreground="#9A9DB0" />
                </Button>
                <StackPanel Grid.Column="2" VerticalAlignment="Center" Margin="0,0,12,0">
                  <TextBlock x:Name="T" Text="{Binding Title}" FontSize="14" TextTrimming="CharacterEllipsis" />
                  <TextBlock Text="{Binding Artist}" FontSize="12" Foreground="#9A9DB0" TextTrimming="CharacterEllipsis" />
                </StackPanel>
                <TextBlock Grid.Column="3" Text="{Binding Album}" FontSize="12.5" Foreground="#9A9DB0" VerticalAlignment="Center" TextTrimming="CharacterEllipsis" Margin="0,0,12,0" />
                <TextBlock Grid.Column="4" Text="{Binding Time}" FontSize="12.5" Foreground="#9A9DB0" VerticalAlignment="Center" HorizontalAlignment="Right" Margin="0,0,10,0" />
                <Button Grid.Column="5" Uid="favorite" Tag="{Binding}" Width="30" Height="30" Padding="0" Background="Transparent" ToolTip="Favorite" Cursor="Hand">
                  <TextBlock x:Name="H" Text="{Binding Heart}" FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" FontSize="14" Foreground="#9A9DB0" />
                </Button>
                <Button Grid.Column="6" Uid="more" Tag="{Binding}" Width="30" Height="30" Padding="0" Background="Transparent" ToolTip="More" Cursor="Hand">
                  <TextBlock Text="&#xE712;" FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" FontSize="14" Foreground="#9A9DB0" />
                </Button>
              </Grid>
              <DataTemplate.Triggers>
                <DataTrigger Binding="{Binding Playing}" Value="True">
                  <Setter TargetName="T" Property="Foreground" Value="#EA6A95" />
                  <Setter TargetName="Num" Property="Text" Value="&#xE767;" />
                  <Setter TargetName="Num" Property="FontFamily" Value="Segoe Fluent Icons, Segoe MDL2 Assets" />
                  <Setter TargetName="Num" Property="Foreground" Value="#EA6A95" />
                </DataTrigger>
                <DataTrigger Binding="{Binding RelativeSource={RelativeSource AncestorType=ListBoxItem}, Path=IsMouseOver}" Value="True">
                  <Setter TargetName="P" Property="Foreground" Value="#F2F2F7" />
                </DataTrigger>
                <DataTrigger Binding="{Binding Playing}" Value="True">
                  <Setter TargetName="P" Property="Foreground" Value="#EA6A95" />
                </DataTrigger>
                <DataTrigger Binding="{Binding Favorite}" Value="True">
                  <Setter TargetName="H" Property="Foreground" Value="#E0467C" />
                </DataTrigger>
                <DataTrigger Binding="{Binding Missing}" Value="True">
                  <Setter TargetName="T" Property="Opacity" Value="0.45" />
                </DataTrigger>
              </DataTemplate.Triggers>
            </DataTemplate>
            """;
        var t = (DataTemplate)XamlReader.Parse(xaml);
        if (album) _template = t;
        return t;
    }
}

/// <summary>Album covers, read from the songs once and kept (small copies for lists, larger for Now playing).</summary>
internal static class Covers
{
    private static readonly Dictionary<string, ImageSource?> Cache = [];

    /// <summary>Forgets the songs' covers (after their tags were changed), so they're read again.</summary>
    public static void Forget(IEnumerable<Song> songs)
    {
        var prefixes = songs.Select(s => KeyOf(s, 0)[..^2]).ToHashSet();
        lock (Cache)
            foreach (var key in Cache.Keys.Where(k => prefixes.Contains(k[..k.LastIndexOf('@')])).ToList()) Cache.Remove(key);
    }

    private static string KeyOf(Song s, int size) => (s.IsStream ? s.Id : s.Album.Length > 0 ? s.ArtistOrUnknown + "|" + s.Album : s.Id) + "@" + size;

    /// <summary>Puts the song's cover into <paramref name="image"/> when it's read (at once when it was read before).</summary>
    public static void Load(Song song, Image image, int size)
    {
        var key = KeyOf(song, size);
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var known)) { image.Source = known; return; }
        }
        image.Source = null;
        image.Tag = key;
        var ui = image.Dispatcher;
        Task.Run(() =>
        {
            ImageSource? source = null;
            try
            {
                if (song.IsStream)
                {
                    // YouTube's thumbnail for the video (the square middle of it), or the SoundCloud/Bandcamp/Spotify cover
                    if (Streaming.Cover(song).GetAwaiter().GetResult() is { } got) source = Decode(got.Bytes, size, square: got.Crop);
                }
                else if (Library.Cover(song) is { } bytes) source = Decode(bytes, size, square: false);
            }
            catch { }
            lock (Cache) Cache[key] = source;
            ui.BeginInvoke(() => { if (image.Tag as string == key) image.Source = source; });
        });
    }

    private static ImageSource? Decode(byte[] bytes, int size, bool square)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = new MemoryStream(bytes);
        bmp.DecodePixelWidth = square ? size * 4 / 3 * 2 : size * 2;
        bmp.EndInit();
        bmp.Freeze();
        if (!square) return bmp;
        // video frames: crop the middle square
        // (hqdefault is 4:3 with black bars above and below a 16:9 picture: its middle three quarters are the picture)
        var side = Math.Min(bmp.PixelWidth, (int)(bmp.PixelHeight * 0.75));
        var x = (bmp.PixelWidth - side) / 2;
        var y = (bmp.PixelHeight - side) / 2;
        var crop = new CroppedBitmap(bmp, new Int32Rect(x, y, side, side));
        crop.Freeze();
        return crop;
    }

    /// <summary>A rounded square holding a cover, with a note shown while there is none.</summary>
    public static FrameworkElement Tile(Song? song, double size, double radius = 8)
    {
        var grid = new Grid { Width = size, Height = size };
        var back = new Border { CornerRadius = new CornerRadius(radius), Background = Ui.R("Card") };
        var note = Ui.Glyph("", size * 0.36, Ui.R("Muted"));
        note.HorizontalAlignment = HorizontalAlignment.Center;
        note.VerticalAlignment = VerticalAlignment.Center;
        back.Child = note;
        grid.Children.Add(back);
        var image = new Image { Stretch = Stretch.UniformToFill, Width = size, Height = size };
        image.Clip = new RectangleGeometry(new Rect(0, 0, size, size), radius, radius);
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        grid.Children.Add(image);
        if (song is not null) Load(song, image, (int)size);
        return grid;
    }
}
