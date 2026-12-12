using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using MusicDeck.Services;

namespace MusicDeck;

/// <summary>Makes or changes one of your own smart playlists: a name and rules, with how many songs they pick right now.</summary>
internal static class SmartListEditor
{
    /// <summary>Returns the list's name once saved, or null.</summary>
    public static string? Open(Window owner, string? name = null, SmartRules? rules = null)
    {
        var r = rules ?? new SmartRules();
        var w = new Window { SizeToContent = SizeToContent.WidthAndHeight };
        var panel = new StackPanel { Width = 460 };
        panel.Children.Add(Ui.Heading(name is null ? "New smart playlist" : "Change " + name));
        panel.Children.Add(Ui.Muted("It fills itself from your songs with the rules you set, and keeps up as you play and add music. Leave a rule empty to skip it. The phone has it too.",
            margin: new Thickness(0, 8, 0, 14)));

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        void Row(string label, UIElement field)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 10) };
            Grid.SetRow(l, grid.RowDefinitions.Count - 1);
            grid.Children.Add(l);
            if (field is FrameworkElement fe) fe.Margin = new Thickness(0, 0, 0, 10);
            Grid.SetRow(field, grid.RowDefinitions.Count - 1);
            Grid.SetColumn(field, 1);
            grid.Children.Add(field);
        }
        TextBox Box(string text, string label, double width = double.NaN)
        {
            var b = new TextBox { Text = text, Width = width };
            Ui.AutomationName(b, label);
            return b;
        }
        string N(int? v) => v?.ToString(CultureInfo.InvariantCulture) ?? "";
        string T(int? s) => s is { } v ? Text.Time(v) : "";
        UIElement Pair(TextBox a, string middle, TextBox b, string after = "")
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            p.Children.Add(a);
            p.Children.Add(new TextBlock { Text = middle, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0), Foreground = Ui.R("Muted") });
            p.Children.Add(b);
            if (after.Length > 0) p.Children.Add(new TextBlock { Text = after, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Foreground = Ui.R("Muted") });
            return p;
        }
        UIElement Days(TextBox b) => Pair(b, "days", new TextBox { Visibility = Visibility.Collapsed });

        var nameBox = Box(name ?? "", "Name");
        Row("Name", nameBox);
        var fav = new CheckBox { Content = "Only favourites", IsChecked = r.Favorites, VerticalAlignment = VerticalAlignment.Center };
        Row("", fav);
        var artist = Box(r.Artist, "Artists");
        Row("Artists", artist);
        var played = Box(N(r.PlayedWithinDays), "Played in the last", 70);
        Row("Played in the last", Days(played));
        var notPlayed = Box(N(r.NotPlayedDays), "Not played in", 70);
        Row("Not played in", Days(notPlayed));
        var added = Box(N(r.AddedWithinDays), "Added in the last", 70);
        Row("Added in the last", Days(added));
        var minPlays = Box(N(r.MinPlays), "Plays at least", 70);
        var maxPlays = Box(N(r.MaxPlays), "Plays at most", 70);
        Row("Plays", Pair(minPlays, "to", maxPlays));
        var minLen = Box(T(r.MinSeconds), "Longer than", 70);
        var maxLen = Box(T(r.MaxSeconds), "Shorter than", 70);
        Row("Length", Pair(minLen, "to", maxLen, "(as 3:30)"));
        var yearFrom = Box(N(r.YearFrom), "Year from", 70);
        var yearTo = Box(N(r.YearTo), "Year to", 70);
        Row("Year", Pair(yearFrom, "to", yearTo));
        var order = new ComboBox();
        foreach (var (key, label) in SmartLists.Orders) order.Items.Add(new ComboBoxItem { Content = label, Tag = key });
        order.SelectedIndex = Math.Max(0, Array.FindIndex(SmartLists.Orders, o => o.Key == r.Order));
        Ui.AutomationName(order, "Order");
        Row("Order", order);
        var limit = Box(r.Limit > 0 ? N(r.Limit) : "", "At most", 70);
        Row("At most", Pair(limit, "songs", new TextBox { Visibility = Visibility.Collapsed }));
        panel.Children.Add(grid);

        var count = Ui.Muted("", 12.5, new Thickness(0, 4, 0, 4));
        var error = Ui.Muted("", 12);
        error.Foreground = Ui.R("Danger");
        panel.Children.Add(count);
        panel.Children.Add(error);

        var songs = Library.All();
        var plays = SmartLists.PlayCounts();
        SmartRules? Read(out string? whyNot)
        {
            string? why = null;
            int? Num(TextBox b, string what)
            {
                var t = b.Text.Trim();
                if (t.Length == 0) return null;
                if (int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v >= 0) return v;
                why ??= $"{what}: write a whole number.";
                return null;
            }
            int? Secs(TextBox b, string what)
            {
                var t = TrimEditor.ParseTime(b.Text, out var ok);
                if (!ok) { why ??= $"{what}: write a time as 3:30."; return null; }
                return t is { } v ? (int)v.TotalSeconds : null;
            }
            var rules = new SmartRules
            {
                Favorites = fav.IsChecked == true, Artist = artist.Text.Trim(),
                PlayedWithinDays = Num(played, "Played in the last"), NotPlayedDays = Num(notPlayed, "Not played in"), AddedWithinDays = Num(added, "Added in the last"),
                MinPlays = Num(minPlays, "Plays"), MaxPlays = Num(maxPlays, "Plays"), MinSeconds = Secs(minLen, "Length"), MaxSeconds = Secs(maxLen, "Length"),
                YearFrom = Num(yearFrom, "Year"), YearTo = Num(yearTo, "Year"),
                Order = order.SelectedItem is ComboBoxItem { Tag: string k } ? k : "random", Limit = Num(limit, "At most") ?? 0,
            };
            whyNot = why;
            return why is null ? rules : null;
        }
        void Preview()
        {
            if (Read(out var why) is { } rules)
            {
                var n = SmartLists.Apply(nameBox.Text, rules, songs, plays, Playlists.IsFavorite, DateTime.UtcNow).Count;
                count.Text = n == 0 ? "No songs fit these rules right now." : $"Picks {Text.Songs(n)} right now.";
                error.Text = "";
            }
            else { count.Text = ""; error.Text = why ?? ""; }
        }
        foreach (var b in new[] { artist, played, notPlayed, added, minPlays, maxPlays, minLen, maxLen, yearFrom, yearTo, limit }) b.TextChanged += (_, _) => Preview();
        fav.Checked += (_, _) => Preview();
        fav.Unchecked += (_, _) => Preview();
        order.SelectionChanged += (_, _) => Preview();
        Preview();

        string? saved = null;
        var (buttons, ok, _) = Dialog.Buttons("Save", "Cancel");
        ok.Click += (_, _) =>
        {
            var n = nameBox.Text.Trim();
            if (!Playlists.ValidName(n)) { error.Text = "Give it a name (without \\ / : * ? \" < > |)."; return; }
            var taken = Playlists.All().Any(p => p.Name.Equals(n, StringComparison.CurrentCultureIgnoreCase)) ||
                        (!n.Equals(name, StringComparison.CurrentCultureIgnoreCase) &&
                         Playlists.MadeForYou.Concat(SmartLists.All().Select(x => x.Name)).Any(x => x.Equals(n, StringComparison.CurrentCultureIgnoreCase)));
            if (taken) { error.Text = "There's a playlist with that name already."; return; }
            if (Read(out var why) is not { } rules) { error.Text = why ?? ""; return; }
            try { SmartLists.Save(n, rules, name); }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { error.Text = "Couldn't save it: " + e.Message; return; }
            saved = n;
            w.DialogResult = true;
        };
        panel.Children.Add(buttons);
        Dialog.Card(w, owner, "Smart playlist", panel);
        w.Loaded += (_, _) => nameBox.Focus();
        w.ShowDialog();
        return saved;
    }
}
