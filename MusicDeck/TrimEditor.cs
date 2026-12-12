using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using MusicDeck.Services;

namespace MusicDeck;

/// <summary>Where a song starts and stops (skip a long intro or outro): two times, each with "Use where it's playing".</summary>
internal static class TrimEditor
{
    /// <summary>"1:05", "65", "1:05.5" → time; "" → null; null when it can't be read.</summary>
    public static TimeSpan? ParseTime(string text, out bool ok)
    {
        ok = true;
        text = text.Trim();
        if (text.Length == 0) return null;
        var parts = text.Split(':');
        double seconds = 0;
        foreach (var p in parts)
        {
            if (!double.TryParse(p.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v < 0) { ok = false; return null; }
            seconds = seconds * 60 + v;
        }
        return TimeSpan.FromSeconds(seconds);
    }

    private static string Show(TimeSpan? t) => t is { } v ? (v.TotalHours >= 1 ? v.ToString(@"h\:mm\:ss\.f") : v.ToString(@"m\:ss\.f")).Replace(".0", "") : "";

    public static void Open(Window owner, Song song)
    {
        var trim = Trims.For(song);
        var w = new Window { SizeToContent = SizeToContent.WidthAndHeight };
        var panel = new StackPanel { Width = 380 };
        panel.Children.Add(Ui.Heading("Trim " + song.Title));
        panel.Children.Add(Ui.Muted("Skip a long intro or outro: the song starts and stops here, on this PC and on the phone. Times as 1:05 or 65.",
            margin: new Thickness(0, 8, 0, 14)));
        TextBox Field(string label, TimeSpan? value, string hint)
        {
            panel.Children.Add(new TextBlock { Text = label, FontSize = 12.5, Margin = new Thickness(0, 0, 0, 4) });
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            var box = new TextBox { Text = Show(value) };
            Ui.AutomationName(box, label);
            var now = new Button { Content = "Where it's playing", Margin = new Thickness(8, 0, 0, 0), IsEnabled = Player.Current?.Id == song.Id };
            now.Click += (_, _) => box.Text = Show(TimeSpan.FromSeconds(Math.Round(Player.Position.TotalSeconds, 1)));
            DockPanel.SetDock(now, Dock.Right);
            row.Children.Add(now);
            row.Children.Add(box);
            panel.Children.Add(row);
            panel.Children.Add(Ui.Muted(hint, 11.5, new Thickness(0, -8, 0, 12)));
            return box;
        }
        var start = Field("Start at", trim?.Start is { } s && s > TimeSpan.Zero ? s : null, "Empty: from the beginning.");
        var end = Field("Stop at", trim?.End, "Empty: to the end" + (song.Seconds > 0 ? $" ({Text.Time(song.Seconds)})." : "."));
        var error = Ui.Muted("", 12);
        error.Foreground = Ui.R("Danger");
        panel.Children.Add(error);
        var (buttons, ok, cancel) = Dialog.Buttons("Save", "Cancel");
        if (trim?.Trimmed == true)
        {
            var clear = new Button { Content = "Play it whole", Margin = new Thickness(0, 0, 8, 0) };
            clear.Click += (_, _) => { Trims.Set(song, TimeSpan.Zero, null); w.DialogResult = true; };
            buttons.Children.Insert(0, clear);
        }
        ok.Click += (_, _) =>
        {
            var a = ParseTime(start.Text, out var okA) ?? TimeSpan.Zero;
            var b = ParseTime(end.Text, out var okB);
            if (!okA || !okB) { error.Text = "Write times as 1:05 or 65."; return; }
            if (b is { } e && e <= a + TimeSpan.FromSeconds(5)) { error.Text = "It would stop before it starts (or after less than 5 seconds)."; return; }
            if (song.Seconds > 0 && b is { } e2 && e2.TotalSeconds >= song.Seconds - 0.5) b = null;
            Trims.Set(song, a, b);
            w.DialogResult = true;
        };
        panel.Children.Add(buttons);
        Dialog.Card(w, owner, "Trim", panel);
        w.Loaded += (_, _) => start.Focus();
        if (w.ShowDialog() == true) Player.TrimChanged(song);
    }
}
