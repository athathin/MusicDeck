using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using MusicDeck.Services;

namespace MusicDeck;

/// <summary>"Your year": what you listened to, on the PC and the phone together.</summary>
internal sealed partial class MainWindow
{
    private int _year = DateTime.Now.Year;

    private UIElement YearPage()
    {
        var years = History.Years();
        if (!years.Contains(DateTime.Now.Year)) years.Insert(0, DateTime.Now.Year);
        if (!years.Contains(_year)) _year = years[0];
        var pick = new ComboBox { MinWidth = 100, ItemsSource = years, SelectedItem = _year };
        pick.SelectionChanged += (_, _) => { if (pick.SelectedItem is int y && y != _year) { _year = y; Redraw(); } };

        var r = Roundup.For(_year, History.Read(_year));
        var panel = new StackPanel { MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
        if (r.Plays == 0)
        {
            panel.Children.Add(Ui.Muted(_year == DateTime.Now.Year
                ? "Nothing yet. Every song you listen to (half of it, or 30 seconds) is counted here, on this PC and on the phone (SyncDeck brings the phone's plays over)."
                : $"No plays in {_year}.", 14));
            return CenteredPage($"Your {_year}", panel, pick);
        }

        // the big numbers
        // four tiles across the column (the last one's right margin hangs outside it)
        var tiles = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Margin = new Thickness(0, 0, -12, 8) };
        void Tile(string value, string label)
        {
            var t = new StackPanel();
            t.Children.Add(new TextBlock { Text = value, FontSize = 30, FontWeight = FontWeights.SemiBold, Foreground = Ui.R("Accent") });
            t.Children.Add(Ui.Muted(label, 13));
            tiles.Children.Add(new Border { Background = Ui.R("Card"), CornerRadius = new CornerRadius(10), Padding = new Thickness(18, 14, 18, 14), Margin = new Thickness(0, 0, 12, 12), Child = t });
        }
        var hours = r.Minutes / 60;
        Tile(hours >= 10 ? $"{hours:N0} h" : $"{r.Minutes:N0} min", "listening");
        Tile(r.Plays.ToString("N0"), "plays");
        Tile(r.Songs.ToString("N0"), "different songs");
        Tile(r.Artists.ToString("N0"), "artists");
        panel.Children.Add(tiles);

        var lists = new Grid();
        lists.ColumnDefinitions.Add(new ColumnDefinition());
        lists.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        lists.ColumnDefinitions.Add(new ColumnDefinition());
        var songs = new StackPanel();
        for (var i = 0; i < r.TopSongs.Count; i++)
            songs.Children.Add(Ranked(i + 1, r.TopSongs[i].Title, r.TopSongs[i].Artist, r.TopSongs[i].Plays == 1 ? "1 play" : $"{r.TopSongs[i].Plays} plays"));
        var songsCard = Ui.Card("Top songs", null, songs);
        lists.Children.Add(songsCard);
        var artists = new StackPanel();
        for (var i = 0; i < r.TopArtists.Count; i++)
            artists.Children.Add(Ranked(i + 1, r.TopArtists[i].Artist, null, (r.TopArtists[i].Plays == 1 ? "1 play" : $"{r.TopArtists[i].Plays} plays") + $" · {r.TopArtists[i].Minutes / 60:0.#} h"));
        var artistsCard = Ui.Card("Top artists", null, artists);
        Grid.SetColumn(artistsCard, 2);
        lists.Children.Add(artistsCard);
        panel.Children.Add(lists);

        // minutes by month
        var max = Math.Max(1, r.MinutesByMonth.Max());
        var bars = new Grid { Height = 150, Margin = new Thickness(0, 6, 0, 0) };
        string[] names = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
        for (var m = 0; m < 12; m++)
        {
            bars.ColumnDefinitions.Add(new ColumnDefinition());
            var col = new DockPanel { Margin = new Thickness(4, 0, 4, 0), ToolTip = $"{names[m]}: {r.MinutesByMonth[m]:N0} minutes" };
            var label = Ui.Muted(names[m], 11.5, new Thickness(0, 4, 0, 0));
            label.HorizontalAlignment = HorizontalAlignment.Center;
            DockPanel.SetDock(label, Dock.Bottom);
            col.Children.Add(label);
            col.Children.Add(new Rectangle
            {
                Fill = Ui.R("Accent"), RadiusX = 3, RadiusY = 3, VerticalAlignment = VerticalAlignment.Bottom,
                Height = Math.Max(r.MinutesByMonth[m] > 0 ? 3 : 0, 120 * r.MinutesByMonth[m] / max)
            });
            Grid.SetColumn(col, m);
            bars.Children.Add(col);
        }
        var busiest = new List<string>();
        if (r.BusiestHour >= 0) busiest.Add($"You listen most around {new DateTime(2000, 1, 1, r.BusiestHour, 0, 0):h tt}.");
        if (r.BusiestDay.Plays > 0) busiest.Add($"Your biggest day: {r.BusiestDay.Day:d MMMM}, {r.BusiestDay.Plays} songs.");
        var monthPanel = new StackPanel();
        monthPanel.Children.Add(bars);
        monthPanel.Children.Add(Ui.Muted(string.Join(" ", busiest), 13, new Thickness(0, 12, 0, 0)));
        panel.Children.Add(Ui.Card("Minutes by month", null, monthPanel));
        panel.Children.Add(Ui.Muted("Counted on this PC and on the phone (SyncDeck brings the phone's plays over). A song counts after half of it, or 30 seconds.", 12, new Thickness(2, 4, 0, 24)));
        return CenteredPage($"Your {_year}", panel, pick);
    }

    private static UIElement Ranked(int n, string title, string? sub, string right)
    {
        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        var num = new TextBlock { Text = n.ToString(), Width = 26, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = n <= 3 ? Ui.R("Accent") : Ui.R("Muted"), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(num, Dock.Left);
        row.Children.Add(num);
        var r = Ui.Muted(right, 12.5, new Thickness(10, 0, 0, 0));
        r.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(r, Dock.Right);
        row.Children.Add(r);
        var t = new StackPanel();
        t.Children.Add(new TextBlock { Text = title, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
        if (sub is not null) t.Children.Add(Ui.Muted(sub, 12));
        row.Children.Add(t);
        return row;
    }
}
