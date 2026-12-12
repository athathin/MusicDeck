using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using MusicDeck.Services;

namespace MusicDeck;

/// <summary>Statistics: the last 4 weeks, 12 months or all time; minutes each week; top songs and artists; PC and phone.</summary>
internal sealed partial class MainWindow
{
    private int _statsRange; // 0: 4 weeks, 1: 12 months, 2: all time

    private UIElement StatsPage()
    {
        string[] ranges = ["Last 4 weeks", "Last 12 months", "All time"];
        var pick = new ComboBox { MinWidth = 140, ItemsSource = ranges, SelectedIndex = _statsRange };
        pick.SelectionChanged += (_, _) => { if (pick.SelectedIndex >= 0 && pick.SelectedIndex != _statsRange) { _statsRange = pick.SelectedIndex; Redraw(); } };

        var today = DateTime.Now.Date;
        DateTime? from = _statsRange switch { 0 => today.AddDays(-28).ToUniversalTime(), 1 => today.AddMonths(-12).ToUniversalTime(), _ => null };
        var weeksFrom = Listening.WeeksFrom(today);
        var s = Listening.Of(History.Since(from is { } f && f < weeksFrom ? f : from is null ? null : weeksFrom), from, today);

        var panel = new StackPanel { MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
        if (s.Plays == 0 && s.Weeks.All(w => w.Minutes == 0))
        {
            panel.Children.Add(Ui.Muted("Nothing yet. Every song you listen to (half of it, or 30 seconds) is counted here, on this PC and on the phone (SyncDeck brings the phone's plays over).", 14));
            return CenteredPage("Statistics", panel, pick);
        }

        // four tiles across the column (the last one's right margin hangs outside it)
        var tiles = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Margin = new Thickness(0, 0, -12, 8) };
        void Tile(string value, string label)
        {
            var t = new StackPanel();
            t.Children.Add(new TextBlock { Text = value, FontSize = 30, FontWeight = FontWeights.SemiBold, Foreground = Ui.R("Accent") });
            t.Children.Add(Ui.Muted(label, 13));
            tiles.Children.Add(new Border { Background = Ui.R("Card"), CornerRadius = new CornerRadius(10), Padding = new Thickness(18, 14, 18, 14), Margin = new Thickness(0, 0, 12, 12), Child = t });
        }
        var hours = s.Minutes / 60;
        Tile(hours >= 10 ? $"{hours:N0} h" : $"{s.Minutes:N0} min", "listening");
        Tile(s.Plays.ToString("N0"), "plays");
        Tile(s.Songs.ToString("N0"), "different songs");
        Tile(s.Streak >= 84 ? "84+" : s.Streak.ToString(), s.Streak == 1 ? "day in a row" : "days in a row");
        panel.Children.Add(tiles);

        // minutes each week
        var max = Math.Max(1, s.Weeks.Max(w => w.Minutes));
        var bars = new Grid { Height = 170, Margin = new Thickness(0, 6, 0, 0) };
        for (var i = 0; i < s.Weeks.Count; i++)
        {
            var (monday, min) = s.Weeks[i];
            bars.ColumnDefinitions.Add(new ColumnDefinition());
            var col = new DockPanel { Margin = new Thickness(4, 0, 4, 0), ToolTip = $"Week of {monday:d MMMM}: {min:N0} minutes" };
            var label = Ui.Muted((s.Weeks.Count - 1 - i) % 2 == 0 ? monday.ToString("d MMM") : "", 11, new Thickness(0, 4, 0, 0));
            label.TextWrapping = TextWrapping.NoWrap;
            label.HorizontalAlignment = HorizontalAlignment.Center;
            DockPanel.SetDock(label, Dock.Bottom);
            col.Children.Add(label);
            var bar = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
            if (min > 0)
            {
                var value = Ui.Muted(min.ToString("N0"), 10.5);
                value.HorizontalAlignment = HorizontalAlignment.Center;
                bar.Children.Add(value);
            }
            bar.Children.Add(new Rectangle
            {
                Fill = Ui.R("Accent"), Opacity = i == s.Weeks.Count - 1 ? 0.6 : 1, RadiusX = 3, RadiusY = 3,
                Height = Math.Max(min > 0 ? 3 : 0, 120 * min / max)
            });
            col.Children.Add(bar);
            Grid.SetColumn(col, i);
            bars.Children.Add(col);
        }
        var weekPanel = new StackPanel();
        weekPanel.Children.Add(bars);
        // a usual week: the average of the earlier weeks since the first with music
        var earlier = s.Weeks.Take(s.Weeks.Count - 1).SkipWhile(w => w.Minutes == 0).ToList();
        weekPanel.Children.Add(Ui.Muted($"This week so far: {s.Weeks[^1].Minutes:N0} minutes." + (earlier.Count > 0 ? $" A usual week lately: {earlier.Average(w => w.Minutes):N0} minutes." : ""), 13, new Thickness(0, 12, 0, 0)));
        panel.Children.Add(Ui.Card("Minutes each week", null, weekPanel));

        if (s.Plays > 0)
        {
            var lists = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            lists.ColumnDefinitions.Add(new ColumnDefinition());
            lists.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            lists.ColumnDefinitions.Add(new ColumnDefinition());
            var songs = new StackPanel();
            for (var i = 0; i < s.TopSongs.Count; i++)
                songs.Children.Add(Ranked(i + 1, s.TopSongs[i].Title, s.TopSongs[i].Artist, s.TopSongs[i].Plays == 1 ? "1 play" : $"{s.TopSongs[i].Plays} plays"));
            lists.Children.Add(Ui.Card("Top songs", null, songs));
            var artists = new StackPanel();
            for (var i = 0; i < s.TopArtists.Count; i++)
            {
                var a = s.TopArtists[i];
                artists.Children.Add(Ranked(i + 1, a.Artist, null, (a.Plays == 1 ? "1 play · " : $"{a.Plays} plays · ") + (a.Minutes >= 60 ? $"{a.Minutes / 60:0.#} h" : $"{a.Minutes:N0} min")));
            }
            var artistsCard = Ui.Card("Top artists", null, artists);
            Grid.SetColumn(artistsCard, 2);
            lists.Children.Add(artistsCard);
            panel.Children.Add(lists);

            // where: this PC and the phone
            var total = Math.Max(1, s.PhoneMinutes + s.PcMinutes);
            var pc = s.PcMinutes / total;
            var split = new Grid { Height = 14, Margin = new Thickness(0, 6, 0, 0) };
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(pc, 0.0001), GridUnitType.Star) });
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(1 - pc, 0.0001), GridUnitType.Star) });
            var pcBar = new Border { Background = Ui.R("Accent"), CornerRadius = new CornerRadius(7, 0, 0, 7) };
            var phoneBar = new Border { Background = Ui.R("Muted"), CornerRadius = new CornerRadius(0, 7, 7, 0) };
            if (pc >= 1) pcBar.CornerRadius = new CornerRadius(7);
            if (pc <= 0) phoneBar.CornerRadius = new CornerRadius(7);
            split.Children.Add(pcBar);
            Grid.SetColumn(phoneBar, 1);
            split.Children.Add(phoneBar);
            var labels = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            var phoneLabel = Ui.Muted($"Phone · {100 - Math.Round(pc * 100):0}%", 13);
            DockPanel.SetDock(phoneLabel, Dock.Right);
            labels.Children.Add(phoneLabel);
            labels.Children.Add(new TextBlock { Text = $"This PC · {Math.Round(pc * 100):0}%", Foreground = Ui.R("Accent"), FontSize = 13 });
            var where = new StackPanel();
            where.Children.Add(split);
            where.Children.Add(labels);
            var whereCard = Ui.Card("Where you listened", null, where);
            whereCard.Margin = new Thickness(0, 12, 0, 0);
            panel.Children.Add(whereCard);
        }
        // skipped before they counted as played
        var skipped = Skips.Top(from);
        if (skipped.Count > 0)
        {
            var list = new StackPanel();
            for (var i = 0; i < skipped.Count; i++)
                list.Children.Add(Ranked(i + 1, skipped[i].Title, skipped[i].Artist.Length > 0 ? skipped[i].Artist : "Unknown artist", skipped[i].Skips == 1 ? "1 skip" : $"{skipped[i].Skips} skips"));
            list.Children.Add(Ui.Muted("Skipped with Next before half of the song (or 30 seconds) played. Smart shuffle plays often skipped songs later.", 12, new Thickness(0, 8, 0, 0)));
            var skipCard = Ui.Card("Most skipped", null, list);
            skipCard.Margin = new Thickness(0, 12, 0, 0);
            panel.Children.Add(skipCard);
        }
        panel.Children.Add(Ui.Muted("Counted on this PC and on the phone (SyncDeck brings the phone's plays over). A song counts after half of it, or 30 seconds.", 12, new Thickness(2, 8, 0, 24)));
        return CenteredPage("Statistics", panel, pick);
    }
}
