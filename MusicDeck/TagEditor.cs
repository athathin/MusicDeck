using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MusicDeck.Services;

namespace MusicDeck;

/// <summary>
/// "Edit details": the title, artist, album, track, year, genre and cover of one of your own songs, or what several have
/// in common (an album, say). The cover can be found online (iTunes and Deezer), picked from a file, or removed.
/// </summary>
internal sealed class TagEditor : Window
{
    private readonly List<Song> _songs;
    private readonly bool _single;
    private readonly TextBox _title = new(), _artist = new(), _album = new(), _track = new() { Width = 70 }, _year = new() { Width = 80 }, _genre = new();
    private readonly Dictionary<TextBox, string> _initial = [];
    private readonly Image _coverImage = new() { Stretch = Stretch.UniformToFill };
    private readonly TextBlock _coverNote = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly WrapPanel _found = new();
    private readonly TextBlock _findStatus = new() { FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
    private readonly Border _results;
    private readonly CheckBox _wholeAlbum = new() { Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
    private byte[]? _newCover;
    private bool _removeCover;
    private CancellationTokenSource? _search;

    /// <summary>Opens the editor for your own songs (streams are left out); true when something was saved.</summary>
    public static bool Edit(Window owner, IEnumerable<Song> songs)
    {
        var own = songs.Where(s => !s.IsStream).ToList();
        if (own.Count == 0) return false;
        return new TagEditor(owner, own).ShowDialog() == true;
    }

    private TagEditor(Window owner, List<Song> songs)
    {
        _songs = songs;
        _single = songs.Count == 1;
        SizeToContent = SizeToContent.WidthAndHeight;
        var panel = new StackPanel { Width = 600 };
        panel.Children.Add(Ui.Heading(_single ? "Edit details" : $"Edit {songs.Count} songs"));
        panel.Children.Add(Ui.Muted(_single
            ? Path.GetFileName(songs[0].Id)
            : "Empty fields differ between the songs: leave them empty and each song keeps its own.", 12, new Thickness(0, 4, 0, 14)));

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(176) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(CoverSide());
        var fields = Fields();
        Grid.SetColumn(fields, 1);
        grid.Children.Add(fields);
        panel.Children.Add(grid);

        _results = new Border { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 14, 0, 0), Child = ResultsBox() };
        panel.Children.Add(_results);

        // one song in an album: its cover can go to the whole album
        if (_single && songs[0].Album.Length > 0)
        {
            var mates = AlbumMates(songs[0]);
            if (mates.Count > 1)
            {
                _wholeAlbum.Content = $"Use the cover for the whole album ({mates.Count} songs)";
                _wholeAlbum.Foreground = Ui.R("Text");
            }
        }
        panel.Children.Add(_wholeAlbum);

        var (buttons, ok, _) = Dialog.Buttons("Save", "Cancel");
        ok.Click += (_, _) => Save();
        panel.Children.Add(buttons);
        Dialog.Card(this, owner, "Edit details", panel);
        Loaded += (_, _) => { (_single ? _title : _artist).Focus(); };
        Closed += (_, _) => _search?.Cancel();
        ShowCover(_single ? Library.Cover(songs[0]) : CommonCover());
    }

    private static List<Song> AlbumMates(Song s) =>
        Library.All().Where(x => !x.IsStream && x.Album.Equals(s.Album, StringComparison.OrdinalIgnoreCase) && x.ArtistOrUnknown.Equals(s.ArtistOrUnknown, StringComparison.OrdinalIgnoreCase)).ToList();

    private byte[]? CommonCover() => _songs.Select(s => s.Album).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1 ? Library.Cover(_songs[0]) : null;

    // ---------- the cover ----------

    private UIElement CoverSide()
    {
        var side = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
        side.Children.Add(new Border { Width = 160, Height = 160, CornerRadius = new CornerRadius(8), Background = Ui.R("Card"), ClipToBounds = true, Child = _coverImage, HorizontalAlignment = HorizontalAlignment.Left });
        _coverNote.Foreground = Ui.R("Muted");
        side.Children.Add(_coverNote);
        var find = new Button { Content = Ui.IconText("", "Find cover online", Brushes.White, 12.5), Style = Ui.S("AccentButton"), Margin = new Thickness(0, 10, 0, 6), Padding = new Thickness(10, 6, 10, 6), HorizontalAlignment = HorizontalAlignment.Left };
        Ui.AutomationName(find, "Find cover online");
        find.Click += (_, _) => FindOnline();
        side.Children.Add(find);
        var pick = Ui.SmallButton("Choose a picture…", "Choose a picture");
        pick.HorizontalAlignment = HorizontalAlignment.Left;
        pick.Click += (_, _) => PickFile();
        side.Children.Add(pick);
        var remove = Ui.SmallButton("Remove the cover", "Remove the cover");
        remove.HorizontalAlignment = HorizontalAlignment.Left;
        remove.Click += (_, _) => { _newCover = null; _removeCover = true; ShowCover(null, "The cover will be removed."); UpdateWholeAlbum(); };
        side.Children.Add(remove);
        return side;
    }

    private void ShowCover(byte[]? bytes, string? note = null)
    {
        _coverImage.Source = bytes is null ? null : Decode(bytes, 320);
        _coverNote.Text = note ?? (bytes is null ? "No cover yet." : "");
    }

    private static BitmapImage? Decode(byte[] bytes, int px)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = px;
            bmp.StreamSource = new MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    private void SetCover(byte[] bytes, string note)
    {
        if (Decode(bytes, 32) is null) { _coverNote.Text = "That picture couldn't be read."; return; }
        _newCover = bytes;
        _removeCover = false;
        ShowCover(bytes, note);
        UpdateWholeAlbum();
    }

    private void UpdateWholeAlbum()
    {
        if (_wholeAlbum.Content is null) return;
        _wholeAlbum.Visibility = _newCover is not null || _removeCover ? Visibility.Visible : Visibility.Collapsed;
        _wholeAlbum.IsChecked = true;
    }

    private void PickFile()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Choose a cover", Filter = "Pictures (*.jpg, *.jpeg, *.png)|*.jpg;*.jpeg;*.png" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var bytes = File.ReadAllBytes(dlg.FileName);
            if (bytes.Length > 8 * 1024 * 1024) { _coverNote.Text = "That picture is too big (over 8 MB)."; return; }
            SetCover(bytes, "New cover from " + Path.GetFileName(dlg.FileName) + ".");
        }
        catch (Exception e) { _coverNote.Text = "Couldn't read it: " + e.Message; }
    }

    // ---------- finding covers online ----------

    private UIElement ResultsBox()
    {
        var box = new StackPanel();
        _findStatus.Foreground = Ui.R("Muted");
        box.Children.Add(_findStatus);
        box.Children.Add(new ScrollViewer { MaxHeight = 236, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _found, Margin = new Thickness(0, 8, 0, 0) });
        return box;
    }

    private async void FindOnline()
    {
        _search?.Cancel();
        var cancel = (_search = new CancellationTokenSource()).Token;
        _results.Visibility = Visibility.Visible;
        _found.Children.Clear();
        var artist = _artist.Text.Trim().Length > 0 ? _artist.Text : _songs[0].Artist;
        var album = _album.Text.Trim();
        var title = _single ? _title.Text : "";
        _findStatus.Text = "Looking on iTunes and Deezer…";
        List<CoverCandidate> found;
        try { found = await CoverFinder.Find(artist, album, title, cancel); }
        catch (OperationCanceledException) { return; }
        if (cancel.IsCancellationRequested) return;
        if (found.Count == 0)
        {
            _findStatus.Text = album.Length + title.Length == 0 ? "Type the album (or the title) first, then look again." : "Nothing found. Check the artist and album spelling, or choose a picture yourself.";
            return;
        }
        _findStatus.Text = album.Length > 0 ? "Pick the right one:" : "Albums with this song: picking one also fills in the album and year when they're empty.";
        foreach (var c in found) _found.Children.Add(Tile(c));
    }

    private Button Tile(CoverCandidate c)
    {
        var stack = new StackPanel { Width = 104 };
        var img = new Image { Width = 104, Height = 104, Stretch = Stretch.UniformToFill };
        try { img.Source = new BitmapImage(new Uri(c.Thumb)) { }; } catch { }
        stack.Children.Add(new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, Background = Ui.R("Card"), Child = img });
        stack.Children.Add(new TextBlock { Text = c.Album, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0), Foreground = Ui.R("Text") });
        stack.Children.Add(new TextBlock { Text = c.Artist + (c.Year > 0 ? " · " + c.Year : ""), FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ui.R("Muted") });
        var b = new Button { Content = stack, Padding = new Thickness(4), Margin = new Thickness(0, 0, 6, 6), Background = Brushes.Transparent, ToolTip = $"{c.Album} — {c.Artist}{(c.Year > 0 ? " (" + c.Year + ")" : "")}, from {c.Source}" };
        Ui.AutomationName(b, c.Album + " by " + c.Artist);
        b.Click += async (_, _) =>
        {
            _coverNote.Text = "Getting the cover…";
            try
            {
                var bytes = await CoverFinder.Download(c);
                SetCover(bytes, $"New cover: {c.Album} ({c.Source}).");
                if (_album.Text.Trim().Length == 0) _album.Text = c.Album;
                if (_year.Text.Trim().Length == 0 && c.Year > 0) _year.Text = c.Year.ToString();
            }
            catch (Exception e) { _coverNote.Text = "Couldn't get it: " + e.Message; }
        };
        return b;
    }

    // ---------- the text fields ----------

    private UIElement Fields()
    {
        var stack = new StackPanel();
        void Field(string label, TextBox box, Func<Song, string> value)
        {
            var values = _songs.Select(value).Distinct(StringComparer.Ordinal).ToList();
            box.Text = values.Count == 1 ? values[0] : "";
            _initial[box] = box.Text;
            Ui.AutomationName(box, label);
            stack.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = Ui.R("Muted"), Margin = new Thickness(0, stack.Children.Count == 0 ? 0 : 8, 0, 3) });
            stack.Children.Add(box);
        }
        if (_single) Field("Title", _title, s => s.Title);
        Field("Artist", _artist, s => s.Artist);
        Field("Album", _album, s => s.Album);
        Field("Genre", _genre, s => s.Genre);

        var numbers = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        StackPanel Small(string label, TextBox box, Func<Song, int> value)
        {
            var values = _songs.Select(value).Distinct().ToList();
            box.Text = values.Count == 1 && values[0] > 0 ? values[0].ToString() : "";
            _initial[box] = box.Text;
            Ui.AutomationName(box, label);
            box.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(char.IsDigit);
            var col = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            col.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = Ui.R("Muted"), Margin = new Thickness(0, 0, 0, 3) });
            col.Children.Add(box);
            return col;
        }
        if (_single) numbers.Children.Add(Small("Track", _track, s => s.TrackNo));
        numbers.Children.Add(Small("Year", _year, s => s.Year));
        stack.Children.Add(numbers);
        return stack;
    }

    private string? Changed(TextBox box) => box.Text.Trim() == _initial[box].Trim() ? null : box.Text.Trim();

    private static int? Number(string? text) => text is null ? null : int.TryParse(text, out var n) ? n : 0;

    private void Save()
    {
        // several songs: an empty field that was empty (they differ) means "keep each song's own"
        string? Keep(TextBox box) => !_single && _initial[box].Length == 0 && box.Text.Trim().Length == 0 ? null : Changed(box);
        var text = new TagChange
        {
            Title = _single ? Changed(_title) : null,
            Artist = Keep(_artist),
            Album = Keep(_album),
            Genre = Keep(_genre),
            Track = _single ? Number(Changed(_track)) : null,
            Year = Number(Keep(_year)),
        };
        var cover = new TagChange { Cover = _newCover, RemoveCover = _removeCover };
        var failed = new List<(Song Song, string Why)>();
        // the cover can go to the whole album; the text only to the songs being edited
        var coverSongs = _wholeAlbum.Visibility == Visibility.Visible && _wholeAlbum.IsChecked == true ? AlbumMates(_songs[0]) : _songs;
        Cursor = Cursors.Wait;
        try
        {
            failed.AddRange(Tags.Save(_songs, text with { Cover = _newCover, RemoveCover = _removeCover }));
            var others = coverSongs.Where(s => !_songs.Any(x => x.Id == s.Id)).ToList();
            if (others.Count > 0) failed.AddRange(Tags.Save(others, cover));
        }
        finally { Cursor = null; }
        if (failed.Count > 0)
        {
            var list = string.Join("\n", failed.Take(6).Select(f => $"• {f.Song.Title}: {f.Why}")) + (failed.Count > 6 ? $"\n…and {failed.Count - 6} more" : "");
            Dialog.Tell(this, "Some songs weren't changed", list + (failed.Any(f => f.Song.Id == Player.Current?.Id) ? "\n\nSave again once the song has finished, or play another one first." : ""));
            if (failed.Count == _songs.Count) return;
        }
        if (_songs.Concat(coverSongs).Any(Tags.Waiting))
            App.Current.Note("MusicDeck", "The playing song's new details are saved as soon as it finishes.");
        DialogResult = true;
    }
}
