using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MusicDeck.Services;

namespace MusicDeck;

/// <summary>
/// The Now playing column on the right (like Spotify's): the cover, the title (sliding when it's long), the artist and
/// details, the lyrics, and what plays next. Shown or hidden with the bar's column button; hidden when the window is narrow.
/// </summary>
internal sealed partial class MainWindow
{
    private const double ColumnWidth = 330;
    private readonly Border _column = new() { Width = ColumnWidth, BorderThickness = new Thickness(1, 0, 0, 0) };
    private Button _columnButton = null!;
    private LyricsView? _columnLyrics;
    private string? _columnSong = "\0";
    private int _columnQueue = -1;

    private bool ColumnShown => Store.Current.NowPlayingColumn && ActualWidth >= 1040;

    private void ToggleColumn()
    {
        Store.Update(s => s.NowPlayingColumn = !s.NowPlayingColumn);
        UpdateColumn(true);
    }

    private void UpdateColumn(bool force = false)
    {
        var shown = ColumnShown;
        _column.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        if (_columnButton is not null) Lit(_columnButton, Store.Current.NowPlayingColumn, Store.Current.NowPlayingColumn ? "Hide the Now playing column" : "Show the Now playing column");
        if (!shown) { _columnLyrics = null; _columnSong = "\0"; return; }
        var song = Player.Current;
        var next = Player.Queue.Count > Player.Index + 1 ? Player.Queue[Player.Index + 1].Id : null;
        if (!force && song?.Id == _columnSong && Player.Queue.Count == _columnQueue && next == _columnNext) return;
        _columnSong = song?.Id;
        _columnQueue = Player.Queue.Count;
        _columnNext = next;
        _column.Child = ColumnContent(song);
    }

    private string? _columnNext;

    private UIElement ColumnContent(Song? song)
    {
        _columnLyrics = null;
        var stack = new StackPanel { Margin = new Thickness(18, 16, 14, 18) };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var close = Ui.IconButton("\uE711", "Hide the Now playing column", ToggleColumn, 12);
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        head.Children.Add(new TextBlock { Text = "Now playing", FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        stack.Children.Add(head);
        if (song is null)
        {
            stack.Children.Add(Ui.Muted("Nothing playing. Pick a song, or press Space to play everything.", 13));
            return stack;
        }
        // room for the scroll bar on the right
        var cover = Covers.Tile(song, ColumnWidth - 52, 10);
        if (cover is FrameworkElement fc) fc.Cursor = Cursors.Hand;
        cover.MouseLeftButtonUp += (_, _) => Go("Playing");
        stack.Children.Add(cover);

        var names = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        var fav = Playlists.IsFavorite(song);
        var heart = Ui.IconButton(fav ? "\uEB52" : "\uEB51", "Favorite", () => { Playlists.SetFavorite(song, !Playlists.IsFavorite(song)); UpdateBar(); UpdateColumn(true); });
        ((TextBlock)heart.Content).Foreground = fav ? Ui.R("Accent") : Ui.R("Text");
        DockPanel.SetDock(heart, Dock.Right);
        names.Children.Add(heart);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = new Marquee { Text = song.Title };
        title.Block.FontSize = 20;
        title.Block.FontWeight = FontWeights.SemiBold;
        titles.Children.Add(title);
        titles.Children.Add(new TextBlock { Text = song.ArtistOrUnknown, FontSize = 13.5, Foreground = Ui.R("Muted"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
        names.Children.Add(titles);
        stack.Children.Add(names);

        var details = new List<string>();
        if (song.Album.Length > 0) details.Add(song.Album);
        if (song.Year > 0) details.Add(song.Year.ToString());
        if (song.IsStream) details.Add(song.Id.StartsWith(Streaming.SpotifyPrefix, StringComparison.Ordinal) ? "From a Spotify playlist (plays your copy, else its match)" : "Streaming from " + song.SourceName);
        if (Trims.For(song) is { } trim)
        {
            if (trim.Trimmed) details.Add("plays " + (trim.Start > TimeSpan.Zero ? "from " + Text.Time(trim.Start) : "from the start") + (trim.End is { } e ? " to " + Text.Time(e) : " to the end"));
            if (trim.Sped) details.Add(SpeedEditor.Describe(trim));
        }
        var plays = Stats.Of(song).Plays;
        if (plays > 0) details.Add(plays == 1 ? "played once" : $"played {plays} times");
        if (details.Count > 0)
        {
            var d = Ui.Muted(string.Join(" · ", details), 12, new Thickness(0, 6, 0, 0));
            d.TextWrapping = TextWrapping.Wrap;
            stack.Children.Add(d);
        }

        // lyrics
        _columnLyrics = new LyricsView(song, false);
        _columnLyrics.Element.MaxHeight = 340;
        var lyricsHead = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var full = new TextBlock { Text = "Full screen", Foreground = Ui.R("AccentHover"), FontSize = 12, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
        full.MouseLeftButtonUp += (_, _) => Go("Playing");
        DockPanel.SetDock(full, Dock.Right);
        lyricsHead.Children.Add(full);
        lyricsHead.Children.Add(new TextBlock { Text = "Lyrics", FontSize = 14, FontWeight = FontWeights.SemiBold });
        var lyricsBox = new StackPanel();
        lyricsBox.Children.Add(lyricsHead);
        lyricsBox.Children.Add(_columnLyrics.Element);
        stack.Children.Add(Box(lyricsBox));

        // who made it (own files' tags)
        if (Library.Credits(song) is { Count: > 0 } credits)
        {
            var box = new StackPanel();
            box.Children.Add(new TextBlock { Text = "Credits", FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
            foreach (var (role, who) in credits)
            {
                box.Children.Add(new TextBlock { Text = who, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
                box.Children.Add(Ui.Muted(role, 11.5));
            }
            stack.Children.Add(Box(box));
        }

        // next up
        if (Player.Queue.Count > Player.Index + 1)
        {
            var next = Player.Queue[Player.Index + 1];
            var nextBox = new StackPanel();
            var nh = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var openQueue = new TextBlock { Text = "Open queue", Foreground = Ui.R("AccentHover"), FontSize = 12, Cursor = Cursors.Hand };
            openQueue.MouseLeftButtonUp += (_, _) => Go("Queue");
            DockPanel.SetDock(openQueue, Dock.Right);
            nh.Children.Add(openQueue);
            nh.Children.Add(new TextBlock { Text = "Next in queue", FontSize = 14, FontWeight = FontWeights.SemiBold });
            nextBox.Children.Add(nh);
            var row = new DockPanel { Cursor = Cursors.Hand, Background = Brushes.Transparent };
            var art = Covers.Tile(next, 44, 5);
            DockPanel.SetDock(art, Dock.Left);
            row.Children.Add(art);
            var nn = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            nn.Children.Add(new TextBlock { Text = next.Title, FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis });
            nn.Children.Add(new TextBlock { Text = next.ArtistOrUnknown, FontSize = 12, Foreground = Ui.R("Muted"), TextTrimming = TextTrimming.CharacterEllipsis });
            row.Children.Add(nn);
            var at = Player.Index + 1;
            row.MouseLeftButtonUp += (_, _) => Player.PlayAt(at);
            row.ToolTip = "Play it now";
            nextBox.Children.Add(row);
            stack.Children.Add(Box(nextBox));
        }
        return new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack };
    }

    private static Border Box(UIElement child) => new()
    {
        Background = Ui.R("Card"),
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(14, 12, 10, 12),
        Margin = new Thickness(0, 16, 0, 0),
        Child = child
    };
}
