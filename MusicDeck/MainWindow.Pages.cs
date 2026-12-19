using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MusicDeck.Services;

namespace MusicDeck;

internal sealed partial class MainWindow
{
    private TextBox? _searchBox;
    private string _songSearch = "";
    private string? _album;          // the album open on the Albums page
    private string _playlist = "";   // the playlist open on the Playlists page
    private string _streamQuery = "";
    private List<Song> _streamResults = [];
    private string _streamStatus = "";
    private CancellationTokenSource? _streamSearch;

    // ---------- songs ----------

    private static readonly (string Key, string Label)[] Sorts =
        [("artist", "Artist"), ("title", "Title"), ("album", "Album"), ("added", "Recently added"), ("plays", "Most played")];

    private static IEnumerable<Song> Sorted(IEnumerable<Song> songs, string sort) => sort switch
    {
        "title" => songs.OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase),
        "album" => songs.OrderBy(s => s.AlbumOrUnknown, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.TrackNo).ThenBy(s => s.Title),
        "added" => songs.OrderByDescending(s => s.AddedUtc),
        "plays" => songs.OrderByDescending(s => Stats.Of(s).Plays).ThenBy(s => s.Artist),
        _ => songs.OrderBy(s => s.ArtistOrUnknown, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.Album).ThenBy(s => s.TrackNo).ThenBy(s => s.Title)
    };

    private static bool Matches(Song s, string search)
    {
        if (search.Length == 0) return true;
        foreach (var word in search.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            if (!(s.Title.Contains(word, StringComparison.CurrentCultureIgnoreCase) || s.Artist.Contains(word, StringComparison.CurrentCultureIgnoreCase) ||
                  s.Album.Contains(word, StringComparison.CurrentCultureIgnoreCase) || s.Genre.Contains(word, StringComparison.CurrentCultureIgnoreCase)))
                return false;
        return true;
    }

    private UIElement SongsPage()
    {
        var all = Library.All();
        if (all.Count == 0) return EmptyLibrary();
        var sort = Store.Current.SongSort;
        var shown = Sorted(all.Where(s => Matches(s, _songSearch)), sort).ToList();

        var top = new DockPanel { Margin = new Thickness(0, 0, 6, 10) };
        var sortBox = new ComboBox { Width = 170, Margin = new Thickness(10, 0, 0, 0) };
        foreach (var (key, label) in Sorts) sortBox.Items.Add(new ComboBoxItem { Content = "Sort: " + label, Tag = key });
        sortBox.SelectedIndex = Math.Max(0, Array.FindIndex(Sorts, x => x.Key == sort));
        sortBox.SelectionChanged += (_, _) =>
        {
            if (sortBox.SelectedItem is ComboBoxItem { Tag: string k }) { Store.Update(s => s.SongSort = k); Redraw(); }
        };
        Ui.AutomationName(sortBox, "Sort songs");
        DockPanel.SetDock(sortBox, Dock.Right);
        top.Children.Add(sortBox);
        var search = new TextBox { Text = _songSearch, FontSize = 13.5 };
        _searchBox = search;
        var list = new SongList(shown, i => Player.PlayList(shown, i));
        var count = Ui.Muted("", 12.5, new Thickness(2, 0, 0, 8));
        void Count(int n) => count.Text = _songSearch.Length > 0 ? $"{Text.Songs(n)} found" : $"{Text.Songs(all.Count)} · {Text.Length(all)}";
        Count(shown.Count);
        var inLyrics = Ui.Muted("", 12.5, new Thickness(2, -4, 0, 8));
        inLyrics.TextWrapping = TextWrapping.Wrap;
        inLyrics.Visibility = Visibility.Collapsed;
        var searchTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        async void FindInLyrics(string query)
        {
            // songs with the words in their lyrics come after the ones matched by name
            var hits = await LyricsIndex.Search(query);
            if (query != _songSearch || _songsHost is null) return;
            var named = shown.Select(s => s.Id).ToHashSet();
            var extra = hits.Where(h => !named.Contains(h.Song.Id)).ToList();
            var lines = hits.Take(3).Select(h => $"{h.Song.Title}: “{h.Line.Trim()}”").ToList();
            inLyrics.Text = hits.Count == 0 ? "" : (hits.Count == 1 ? "In the lyrics of 1 song · " : $"In the lyrics of {hits.Count} songs · ") + string.Join("   ", lines);
            inLyrics.Visibility = hits.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (extra.Count == 0) return;
            shown = [.. shown, .. extra.Select(h => h.Song)];
            _songsHost.Child = new SongList(shown, i => Player.PlayList(shown, i)).Box;
            Count(shown.Count);
        }
        searchTimer.Tick += (_, _) =>
        {
            searchTimer.Stop();
            _songSearch = search.Text.Trim();
            shown = Sorted(all.Where(s => Matches(s, _songSearch)), sort).ToList();
            var fresh = new SongList(shown, i => Player.PlayList(shown, i));
            _songsHost!.Child = fresh.Box;
            Count(shown.Count);
            inLyrics.Visibility = Visibility.Collapsed;
            FindInLyrics(_songSearch);
        };
        search.TextChanged += (_, _) => { searchTimer.Stop(); searchTimer.Start(); };
        search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) search.Text = "";
            if (e.Key == Key.Enter && shown.Count > 0) Player.PlayList(shown, 0);
        };
        top.Children.Add(Ui.HintBox(search, "Search songs, artists, albums, lyrics (Ctrl+F)"));

        _songsHost = new Border { Child = list.Box };
        var body = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        body.Children.Add(top);
        DockPanel.SetDock(count, Dock.Top);
        body.Children.Add(count);
        DockPanel.SetDock(inLyrics, Dock.Top);
        body.Children.Add(inLyrics);
        if (_songSearch.Length > 0) FindInLyrics(_songSearch);
        body.Children.Add(_songsHost);
        return Page("Songs", null, body, false,
            PlainButton("\uE8C8", "Find duplicates", () => DuplicatesWindow.Open(this)),
            PlainButton("\uE8EC", "Check tags", () => TagCheckWindow.Open(this)),
            PlainButton("", "Shuffle all", () => Player.PlayList(shown, Random.Shared.Next(Math.Max(1, shown.Count)), shuffle: true)),
            AccentButton("", "Play all", () => Player.PlayList(shown, 0, shuffle: false)));
    }

    private Border? _songsHost;

    private UIElement EmptyLibrary()
    {
        var folder = Store.Current.MusicPath;
        var panel = new StackPanel { MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Left };
        panel.Children.Add(Ui.Card(Library.Scanning ? "Looking for songs…" : "No songs yet",
            $"MusicDeck plays the songs in {folder} (and its folders). Put music there, or let SyncDeck bring the phone's Music folder here " +
            "(SyncDeck › Folders › Add a folder, pick this folder, and on the phone sync it with Music). You can also stream songs without saving them: Stream page.",
            Buttons(PlainButton("", "Open the folder", () => App.OpenFolder(folder)),
                    PlainButton("", "Use another folder…", ChangeMusicFolder),
                    AccentButton("", "Stream songs", () => Go("Stream")))));
        return Page("Songs", panel);
    }

    private static StackPanel Buttons(params Button[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var b in buttons)
        {
            b.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(b);
        }
        return row;
    }

    // ---------- albums ----------

    private UIElement AlbumsPage()
    {
        var all = Library.All();
        if (all.Count == 0) return EmptyLibrary();
        var albums = all.GroupBy(s => s.ArtistOrUnknown + "|" + s.AlbumOrUnknown, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => (Key: g.Key, Songs: g.OrderBy(s => s.TrackNo).ThenBy(s => s.Title).ToList()))
            .OrderBy(a => a.Songs[0].ArtistOrUnknown, StringComparer.CurrentCultureIgnoreCase).ThenBy(a => a.Songs[0].Album)
            .ToList();
        if (_album is not null && albums.FirstOrDefault(a => a.Key == _album) is { Songs: { Count: > 0 } open })
        {
            var first = open[0];
            var list = new SongList(open, i => Player.PlayList(open, i), album: false);
            var head = new DockPanel { Margin = new Thickness(0, 0, 6, 16) };
            var cover = Covers.Tile(first, 150, 10);
            DockPanel.SetDock(cover, Dock.Left);
            head.Children.Add(cover);
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(20, 0, 0, 0) };
            info.Children.Add(Ui.Muted("ALBUM", 11.5));
            info.Children.Add(new TextBlock { Text = first.AlbumOrUnknown, FontSize = 26, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            info.Children.Add(Ui.Muted($"{first.ArtistOrUnknown}{(first.Year > 0 ? " · " + first.Year : "")} · {Text.Songs(open.Count)} · {Text.Length(open)}", 13.5, new Thickness(0, 4, 0, 12)));
            info.Children.Add(Buttons(AccentButton("", "Play", () => Player.PlayList(open, 0, shuffle: false)),
                                      PlainButton("", "Shuffle", () => Player.PlayList(open, Random.Shared.Next(open.Count), shuffle: true)),
                                      PlainButton("", "Add to queue", () => Player.AddToQueue(open)), SleepPlayButton(() => open)));
            head.Children.Add(info);
            var body = new DockPanel();
            DockPanel.SetDock(head, Dock.Top);
            body.Children.Add(head);
            body.Children.Add(list.Box);
            return Page("Albums", null, body, false, PlainButton("", "All albums", () => { _album = null; Redraw(); }));
        }
        _album = null;
        var wrap = new WrapPanel();
        foreach (var (key, songs) in albums)
        {
            var s = songs[0];
            var card = new StackPanel { Width = 160 };
            card.Children.Add(Covers.Tile(s, 160, 10));
            card.Children.Add(new TextBlock { Text = s.AlbumOrUnknown, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 8, 2, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            card.Children.Add(Ui.Muted(s.ArtistOrUnknown + " · " + Text.Songs(songs.Count), 12, new Thickness(2, 1, 2, 0)));
            var b = new Button { Content = card, Background = Brushes.Transparent, Padding = new Thickness(8), Margin = new Thickness(0, 0, 6, 8), ToolTip = s.AlbumOrUnknown + " — " + s.ArtistOrUnknown };
            Ui.AutomationName(b, s.AlbumOrUnknown);
            var k = key;
            b.Click += (_, _) => { _album = k; Redraw(); };
            var menu = new ContextMenu();
            menu.Items.Add(Ui.Item("Play", () => Player.PlayList(songs, 0, shuffle: false), glyph: ""));
            menu.Items.Add(Ui.Item("Play next", () => Player.PlayNext(songs), glyph: ""));
            menu.Items.Add(Ui.Item("Add to queue", () => Player.AddToQueue(songs), glyph: ""));
            menu.Items.Add(SongList.AddToPlaylistMenu(songs));
            b.ContextMenu = menu;
            wrap.Children.Add(b);
        }
        return Page("Albums", $"{albums.Count} albums", wrap, true);
    }

    // ---------- playlists ----------

    /// <summary>Playlist folders folded shut in the side list (this run only).</summary>
    private readonly HashSet<string> _closedFolders = new(StringComparer.CurrentCultureIgnoreCase);

    private string? AskFolderName(string title, string initial) =>
        Dialog.Ask(this, title, "A name for the folder:", initial, title.StartsWith("Rename", StringComparison.Ordinal) ? "Rename" : "Create");

    private UIElement PlaylistsPage()
    {
        var mine = Playlists.All();
        var smart = Playlists.Smart();
        var everything = smart.Concat(mine).ToList();
        if (everything.All(p => p.Name != _playlist)) _playlist = mine.FirstOrDefault()?.Name ?? smart[0].Name;
        var open = everything.First(p => p.Name == _playlist);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var side = new StackPanel { Margin = new Thickness(0, 0, 18, 0) };
        side.Children.Add(Ui.Muted("YOUR PLAYLISTS", 11.5, new Thickness(12, 0, 0, 6)));
        if (mine.Count == 0) side.Children.Add(Ui.Muted("None yet. Make one, or right-click songs › Add to playlist.", 12.5, new Thickness(12, 0, 0, 8)));
        Button ListButton(Playlist p) => NavButton(p.Glyph, p.Name, () => { _playlist = p.Name; Redraw(); }, p.Name == _playlist, p.Songs.Count.ToString());
        foreach (var p in mine.Where(p => p.Folder.Length == 0)) side.Children.Add(ListButton(p));
        foreach (var folder in Playlists.Folders(mine))
        {
            var inside = mine.Where(p => p.Folder.Equals(folder, StringComparison.CurrentCultureIgnoreCase)).ToList();
            // the open playlist's folder stays open
            var closed = _closedFolders.Contains(folder) && inside.All(p => p.Name != _playlist);
            var folderHead = NavButton(closed ? "\uE8B7" : "\uE838", folder, () =>
            {
                if (!_closedFolders.Remove(folder)) _closedFolders.Add(folder);
                Redraw();
            }, false, closed ? inside.Count.ToString() : null);
            folderHead.ToolTip = closed ? "Open the folder" : "Fold the folder";
            var folderMenu = new ContextMenu();
            folderMenu.Items.Add(Ui.Item("Rename folder…", () =>
            {
                if (AskFolderName("Rename folder", folder) is { } n && n != folder) Playlists.RenameFolder(folder, n);
            }, glyph: "\uE8AC"));
            folderMenu.Items.Add(Ui.Item("Ungroup (the playlists stay)", () => Playlists.RenameFolder(folder, ""), glyph: "\uE8C6"));
            folderHead.ContextMenu = folderMenu;
            side.Children.Add(folderHead);
            if (closed) continue;
            foreach (var p in inside)
            {
                var b = ListButton(p);
                b.Margin = new Thickness(18, b.Margin.Top, b.Margin.Right, b.Margin.Bottom);
                side.Children.Add(b);
            }
        }
        var make = PlainButton("", "New playlist", () =>
        {
            if (AskPlaylistName("New playlist", "") is { } name) { Playlists.Create(name); _playlist = name; Redraw(); }
        });
        make.Margin = new Thickness(0, 6, 0, 0);
        make.HorizontalAlignment = HorizontalAlignment.Left;
        side.Children.Add(make);
        side.Children.Add(Ui.Muted("MADE FOR YOU", 11.5, new Thickness(12, 22, 0, 6)));
        foreach (var p in smart) side.Children.Add(NavButton(p.Glyph, p.Name, () => { _playlist = p.Name; Redraw(); }, p.Name == _playlist, p.Songs.Count.ToString()));
        var makeSmart = PlainButton("\uE71C", "New smart playlist", () =>
        {
            if (SmartListEditor.Open(this) is { } name) { _playlist = name; Redraw(); }
        });
        makeSmart.Margin = new Thickness(0, 6, 0, 0);
        makeSmart.HorizontalAlignment = HorizontalAlignment.Left;
        side.Children.Add(makeSmart);
        side.Children.Add(Ui.Muted("Playlists are .m3u8 files in " + Playlists.Folder + ", so the phone app shares them when SyncDeck syncs the music folder.", 11.5, new Thickness(12, 18, 0, 0)));
        var sideScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = side };
        grid.Children.Add(sideScroll);

        var songs = open.Songs;
        var list = new SongList(songs, i => Player.PlayList(songs, i), album: true)
        {
            ExtraMenu = open.Smart ? null : (picked, rows) =>
            {
                var name = open.Name;
                var items = new List<Control>
                {
                    Ui.Item(rows.Count == 1 ? "Remove from this playlist" : $"Remove these {rows.Count} from this playlist", () =>
                    {
                        var current = Playlists.Get(name)?.Songs ?? [];
                        foreach (var r in rows.OrderByDescending(r => r)) if (r < current.Count) current.RemoveAt(r);
                        Playlists.Write(name, current);
                    }, glyph: "")
                };
                if (rows.Count == 1)
                {
                    if (rows[0] > 0) items.Add(Ui.Item("Move up", () => Playlists.Move(name, rows[0], rows[0] - 1), glyph: ""));
                    if (rows[0] < songs.Count - 1) items.Add(Ui.Item("Move down", () => Playlists.Move(name, rows[0], rows[0] + 1), glyph: ""));
                }
                return items;
            }
        };
        var head = new DockPanel { Margin = new Thickness(0, 0, 6, 12) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (songs.Count > 0)
        {
            actions.Children.Add(AccentButton("", "Play", () => Player.PlayList(songs, 0, shuffle: false)));
            var sh = PlainButton("", "Shuffle", () => Player.PlayList(songs, Random.Shared.Next(songs.Count), shuffle: true));
            sh.Margin = new Thickness(8, 0, 0, 0);
            actions.Children.Add(sh);
            actions.Children.Add(SleepPlayButton(() => songs));
        }
        if (open.Rules is { } rules)
        {
            var smartMore = Ui.IconButton("\uE712", "More", () => { });
            smartMore.Margin = new Thickness(6, 0, 0, 0);
            smartMore.Click += (_, _) =>
            {
                var menu = new ContextMenu { PlacementTarget = smartMore };
                menu.Items.Add(Ui.Item("Change the rules…", () =>
                {
                    if (SmartListEditor.Open(this, open.Name, rules) is { } n) { _playlist = n; Redraw(); }
                }, glyph: "\uE70F"));
                menu.Items.Add(Ui.Item("Save as a playlist (stops changing)…", () =>
                {
                    if (AskPlaylistName("Save as a playlist", open.Name + " (saved)") is { } n) { Playlists.Write(n, songs); _playlist = n; Redraw(); }
                }, glyph: "\uE74E"));
                menu.Items.Add(Ui.Item("Delete smart playlist…", () =>
                {
                    if (Dialog.Confirm(this, $"Delete {open.Name}?", "Only its rules go; your songs stay where they are.", "Delete")) { SmartLists.Delete(open.Name); _playlist = ""; Redraw(); }
                }, glyph: "\uE74D"));
                menu.IsOpen = true;
            };
            actions.Children.Add(smartMore);
        }
        if (!open.Smart)
        {
            var more = Ui.IconButton("", "More", () => { });
            more.Margin = new Thickness(6, 0, 0, 0);
            more.Click += (_, _) =>
            {
                var menu = new ContextMenu { PlacementTarget = more };
                menu.Items.Add(Ui.Item("Rename…", () =>
                {
                    if (AskPlaylistName("Rename playlist", open.Name) is { } n && n != open.Name) { Playlists.Rename(open.Name, n); _playlist = n; Redraw(); }
                }, glyph: ""));
                var move = new MenuItem { Header = Ui.IconText("\uE8B7", open.Folder.Length > 0 ? "Move to another folder" : "Put in a folder", null, 13) };
                Ui.AutomationName(move, "Put in a folder");
                move.Items.Add(Ui.Item("New folder…", () =>
                {
                    if (AskFolderName("New folder", "") is { } f) Playlists.SetFolder(open.Name, f);
                }, glyph: "\uE8F4"));
                var folders = Playlists.Folders(mine).Where(f => !f.Equals(open.Folder, StringComparison.CurrentCultureIgnoreCase)).ToList();
                if (folders.Count > 0) move.Items.Add(new Separator());
                foreach (var f in folders) move.Items.Add(Ui.Item(f, () => Playlists.SetFolder(open.Name, f), glyph: "\uE8B7"));
                menu.Items.Add(move);
                if (open.Folder.Length > 0) menu.Items.Add(Ui.Item("Take out of " + open.Folder, () => Playlists.SetFolder(open.Name, ""), glyph: "\uE8C6"));
                menu.Items.Add(Ui.Item("Show the file", () => App.ShowInFolder(open.Path), glyph: ""));
                var streamed = songs.Where(x => x.IsStream).ToList();
                if (open.Source is not null && Streaming.Ready)
                {
                    menu.Items.Add(Ui.Item("Update from YouTube now", async () =>
                    {
                        try
                        {
                            var n = await Playlists.Update(open.Name);
                            App.Current.Note("MusicDeck", n == 0 ? $"{open.Name} is up to date." : $"{n} new song{(n == 1 ? "" : "s")} added to {open.Name}.");
                        }
                        catch (Exception e) { App.Current.Note("MusicDeck", "Couldn't update it: " + e.Message); }
                    }, glyph: "\uE72C"));
                    menu.Items.Add(Ui.Item("Stop following YouTube", () => Playlists.Write(open.Name, open.Songs, ("", [])), glyph: "\uE711"));
                }
                if (streamed.Count > 0 && Streaming.Ready)
                    menu.Items.Add(Ui.Item($"Download the streamed songs ({streamed.Count})", () => SongList.StartDownloads(streamed), glyph: "\uE896"));
                menu.Items.Add(Ui.Item("Delete playlist…", () =>
                {
                    if (Dialog.Confirm(this, $"Delete {open.Name}?", "The playlist goes to the Recycle Bin; its songs stay where they are.", "Delete")) { Playlists.Delete(open.Name); Redraw(); }
                }, glyph: ""));
                menu.IsOpen = true;
            };
            actions.Children.Add(more);
        }
        DockPanel.SetDock(actions, Dock.Right);
        head.Children.Add(actions);
        var titles = new StackPanel();
        titles.Children.Add(new TextBlock { Text = open.Name, FontSize = 22, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        var missing = songs.Count(s => !s.IsStream && !File.Exists(s.Id));
        titles.Children.Add(Ui.Muted((open.Note.Length > 0 ? open.Note + " · " : "") + Text.Songs(songs.Count) + (songs.Count > 0 ? " · " + Text.Length(songs) : "") +
                                     (missing > 0 ? $" · {missing} not on this PC" : ""), 12.5, new Thickness(0, 2, 0, 0)));
        head.Children.Add(titles);
        // a narrow window (the Now playing column open): the buttons go under the name, which keeps its room
        head.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 560;
            if (narrow == (DockPanel.GetDock(actions) == Dock.Bottom)) return;
            DockPanel.SetDock(actions, narrow ? Dock.Bottom : Dock.Right);
            actions.Margin = narrow ? new Thickness(0, 10, 0, 0) : new Thickness(0);
            actions.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        };
        var right = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        right.Children.Add(head);
        right.Children.Add(songs.Count > 0 ? list.Box : Ui.Muted(open.Smart ? "Nothing here yet: it fills up as you play and add music." : "Empty. Right-click songs anywhere › Add to playlist › " + open.Name + ".", 13.5, new Thickness(2, 8, 0, 0)));
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return Page("Playlists", null, grid, false);
    }

    // ---------- streaming ----------

    private UIElement StreamPage()
    {
        if (!Streaming.Ready) return StreamSetup();
        var top = new DockPanel { Margin = new Thickness(0, 0, 6, 10) };
        var search = new TextBox { Text = _streamQuery, FontSize = 13.5 };
        _searchBox = search;
        var go = AccentButton("", "Search", () => { });
        go.Margin = new Thickness(10, 0, 0, 0);
        DockPanel.SetDock(go, Dock.Right);
        top.Children.Add(go);
        // where to search (remembered; the same choice as in Settings)
        var where = new ComboBox { Width = 132, Margin = new Thickness(10, 0, 0, 0), VerticalContentAlignment = VerticalAlignment.Center };
        foreach (var (value, text) in StreamSources) where.Items.Add(new ComboBoxItem { Content = text, Tag = value });
        where.SelectedItem = where.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == Store.Current.SearchSource) ?? where.Items[0];
        Ui.AutomationName(where, "Search on");
        where.ToolTip = "Where to search. Links from any of them work whatever is picked here.";
        DockPanel.SetDock(where, Dock.Right);
        top.Children.Add(where);
        top.Children.Add(Ui.HintBox(search, "Search for a song, or paste a link"));
        var status = Ui.Muted(_streamStatus, 12.5, new Thickness(2, 0, 0, 8));
        var save = new Button { Content = "Save as a playlist that stays up to date", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 0, 10), HorizontalAlignment = HorizontalAlignment.Left };
        save.Visibility = CanFollow(_streamQuery) && _streamResults.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        save.Click += async (_, _) =>
        {
            save.IsEnabled = false;
            try
            {
                var name = await Playlists.Import(_streamQuery);
                App.Current.Note("MusicDeck", $"Saved as the playlist \"{name}\". Songs added to it on {SourceOfLink(_streamQuery)} come in by themselves.");
                save.Visibility = Visibility.Collapsed;
            }
            catch (Exception e) { App.Current.Note("MusicDeck", "Couldn't save it: " + e.Message); }
            finally { save.IsEnabled = true; }
        };
        var host = new Border();
        var results = _streamResults;
        void Show()
        {
            host.Child = results.Count > 0
                ? new SongList(results, i => Player.PlayList(results, i)).Box
                : Ui.Muted("Search for a song, an artist or an album (or paste a YouTube, SoundCloud, Bandcamp or Spotify link), then double-click a result to play it (the results after it play next, like a list). " +
                           "Right-click: play next, add to the queue or to a playlist (a playlist keeps the link, not the song). " +
                           "Press Enter with Ctrl to play the first result straight away, like a music bot's \"play\".\n\n" +
                           "SoundCloud has remixes, DJ sets and new artists (songs it only lets play as 30-second previews are left out); Bandcamp has independent music, mostly whole albums. " +
                           "A Spotify playlist or album link (up to 100 songs) plays each song from your own copy, or else from YouTube.", 13.5, new Thickness(2, 8, 0, 0));
        }
        Show();
        async void Run(bool playFirst)
        {
            var q = search.Text.Trim();
            if (q.Length == 0) return;
            _streamQuery = q;
            _streamSearch?.Cancel();
            var cancel = _streamSearch = new CancellationTokenSource();
            var source = where.SelectedItem is ComboBoxItem { Tag: string v } ? v : "youtube";
            status.Text = _streamStatus = Streaming.IsLink(q)
                ? (Streaming.LinkSource(q) == "soundcloud" && Streaming.ListUrl(q) is not null ? "Opening the SoundCloud playlist (about half a second a song)…" : "Opening the link…")
                : "Searching " + StreamSources.First(x => x.Value == source).Text + "…";
            go.IsEnabled = false;
            try
            {
                var found = await Streaming.Search(q, 25, source, cancel.Token);
                if (cancel.IsCancellationRequested) return;
                _streamResults = results = found;
                status.Text = _streamStatus = found.Count == 0 ? "Nothing found." : $"{found.Count} results for \"{q}\"";
                save.Visibility = CanFollow(q) && found.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                Show();
                if (playFirst && found.Count > 0) Player.PlayList(found, 0);
                else foreach (var song in found.Take(3)) Streaming.Warm(song);   // the likeliest picks start sooner
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                status.Text = _streamStatus = "Couldn't search: " + e.Message + (e is System.Net.Http.HttpRequestException or TimeoutException ? " (is the internet on?)" : "");
            }
            finally { go.IsEnabled = true; }
        }
        go.Click += (_, _) => Run(false);
        search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Run(Keyboard.Modifiers.HasFlag(ModifierKeys.Control)); e.Handled = true; }
        };
        var body = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        body.Children.Add(top);
        DockPanel.SetDock(status, Dock.Top);
        body.Children.Add(status);
        DockPanel.SetDock(save, Dock.Top);
        body.Children.Add(save);
        body.Children.Add(host);
        where.SelectionChanged += (_, _) =>
        {
            if (where.SelectedItem is ComboBoxItem { Tag: string v }) Store.Update(s => s.SearchSource = v);
            if (search.Text.Trim().Length > 0 && !Streaming.IsLink(search.Text)) Run(false);
        };
        return Page("Stream", "Plays songs from YouTube, SoundCloud and Bandcamp without saving them, the way Discord music bots do", body, false);
    }

    internal static readonly (string Value, string Text)[] StreamSources = [("youtube", "YouTube"), ("soundcloud", "SoundCloud"), ("bandcamp", "Bandcamp"), ("all", "All three")];

    /// <summary>A playlist or album link (not one song in it): it can be saved as a playlist that follows it.</summary>
    private static bool CanFollow(string q) => Streaming.ListUrl(q) is not null && (Streaming.LinkSource(q) != "youtube" || Streaming.IdFromLink(q) is null);

    private static string SourceOfLink(string q) => Streaming.LinkSource(q) switch { "soundcloud" => "SoundCloud", "bandcamp" => "Bandcamp", "spotify" => "Spotify", _ => "YouTube" };

    private UIElement StreamSetup()
    {
        var panel = new StackPanel { MaxWidth = 680, HorizontalAlignment = HorizontalAlignment.Left };
        var progress = Ui.Muted("", 13, new Thickness(0, 10, 0, 0));
        Button turnOn = null!;
        turnOn = AccentButton("", "Turn on streaming", async () =>
        {
            turnOn.IsEnabled = false;
            try
            {
                await Streaming.Install(new Progress<string>(t => progress.Text = t));
                Store.Update(s => s.StreamingOn = true);
                Redraw();
            }
            catch (Exception e)
            {
                Log.Write(e, "yt-dlp download");
                progress.Text = "Couldn't download it: " + e.Message;
                turnOn.IsEnabled = true;
            }
        });
        var inside = new StackPanel();
        inside.Children.Add(Buttons(turnOn));
        inside.Children.Add(progress);
        panel.Children.Add(Ui.Card("Stream songs from YouTube, SoundCloud and Bandcamp",
            "Search for any song (or paste a YouTube, SoundCloud, Bandcamp or Spotify link) and it plays straight away, without being saved, the way Discord music bots do it. " +
            "Streamed songs can go in playlists and the queue like your own. To find the songs MusicDeck uses yt-dlp, a free open-source tool " +
            "(about 20 MB), downloaded once from its GitHub page and kept up to date by itself. It needs the internet; your own songs never do.",
            inside));
        return Page("Stream", panel);
    }

    // ---------- the queue ----------

    private UIElement QueuePage()
    {
        var queue = Player.Queue.ToList();
        _shownQueueCount = queue.Count;
        _shownSong = Player.Current?.Id;
        if (queue.Count == 0)
            return Page("Queue", Ui.Muted("Nothing queued. Play a song, an album or a playlist, or right-click songs › Add to queue.", 14));
        var list = new SongList(queue, i => Player.PlayAt(i))
        {
            ExtraMenu = (_, rows) =>
            {
                var items = new List<Control>
                {
                    Ui.Item(rows.Count == 1 ? "Remove from the queue" : $"Remove these {rows.Count} from the queue", () =>
                    {
                        foreach (var r in rows.OrderByDescending(r => r)) Player.RemoveFromQueue(r);
                    }, glyph: "")
                };
                if (rows.Count == 1)
                {
                    if (rows[0] > 0) items.Add(Ui.Item("Move up", () => Player.MoveInQueue(rows[0], rows[0] - 1), glyph: ""));
                    if (rows[0] < queue.Count - 1) items.Add(Ui.Item("Move down", () => Player.MoveInQueue(rows[0], rows[0] + 1), glyph: ""));
                }
                return items;
            }
        };
        list.Box.Loaded += (_, _) => list.ScrollToPlaying();
        var after = queue.Skip(Math.Max(0, Player.Index + 1)).ToList();
        var subtitle = Player.Current is null ? Text.Songs(queue.Count) : $"{Text.Songs(queue.Count)} · {Text.Songs(after.Count)} still to come ({Text.Length(after)})";
        return Page("Queue", subtitle, list.Box, false,
            PlainButton("", "Save as playlist", () =>
            {
                if (AskPlaylistName("New playlist", "") is { } name) Playlists.Create(name, queue);
            }),
            PlainButton("", "Clear", Player.ClearQueue));
    }

    // ---------- lyrics (full page) ----------

    private LyricsView? _pageLyrics;

    private UIElement PlayingPage()
    {
        var song = Player.Current;
        _shownSong = song?.Id;
        _pageLyrics = null;
        if (song is null) return Page("Lyrics", Ui.Muted("Nothing playing.", 14));
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var left = new StackPanel { Margin = new Thickness(0, 0, 32, 0) };
        left.Children.Add(Covers.Tile(song, 228, 12));
        left.Children.Add(new TextBlock { Text = song.Title, FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 14, 0, 0), TextWrapping = TextWrapping.Wrap });
        left.Children.Add(Ui.Muted(song.ArtistOrUnknown, 14.5, new Thickness(0, 4, 0, 0)));
        grid.Children.Add(left);
        _pageLyrics = new LyricsView(song, true);
        Grid.SetColumn(_pageLyrics.Element, 1);
        grid.Children.Add(_pageLyrics.Element);
        return Page("Lyrics", null, grid, false);
    }
}
