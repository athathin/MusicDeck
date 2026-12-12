using System.IO;
using System.Windows;
using System.Windows.Controls;
using MusicDeck.Services;

namespace MusicDeck;

/// <summary>Songs saved more than once, a group each: pick the copy to keep (the best one is first).</summary>
internal static class DuplicatesWindow
{
    public static void Open(Window owner)
    {
        var groups = Duplicates.Find(Library.All());
        if (groups.Count == 0)
        {
            Dialog.Tell(owner, "No duplicates", "Every song in your music folder is there once.");
            return;
        }
        var w = new Window { SizeToContent = SizeToContent.WidthAndHeight };
        var panel = new StackPanel { Width = 600 };
        panel.Children.Add(Ui.Heading("Duplicates"));
        var note = Ui.Muted("", margin: new Thickness(0, 8, 0, 12));
        panel.Children.Add(note);
        var list = new StackPanel();
        var lists = Playlists.All();
        void Count() => note.Text = (groups.Count == 1 ? "1 song is" : $"{groups.Count} songs are") +
            " saved more than once. Keep one copy of each: the others go to the Recycle Bin, and playlists switch to the one you keep.";
        void Fill()
        {
            list.Children.Clear();
            Count();
            foreach (var group in groups.ToList())
            {
                var box = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
                box.Children.Add(new TextBlock { Text = group[0].ArtistOrUnknown + " – " + group[0].Title, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                foreach (var song in group)
                {
                    var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
                    var keep = new Button { Content = "Keep this one", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
                    if (song == group[0]) keep.Style = Ui.S("AccentButton");
                    Ui.AutomationName(keep, "Keep " + Path.GetFileName(song.Id));
                    keep.Click += (_, _) =>
                    {
                        var gone = Duplicates.Keep(song, group);
                        if (gone < group.Count - 1) Dialog.Tell(w, "Not all removed", "Some copies couldn't be moved to the Recycle Bin (open in another program?). They stay where they are.");
                        groups.Remove(group);
                        if (groups.Count == 0) w.Close(); else Fill();
                    };
                    DockPanel.SetDock(keep, Dock.Right);
                    row.Children.Add(keep);
                    var info = new StackPanel();
                    var rel = SavedLinks.Relative(Store.Current.MusicPath, song.Id) ?? song.Id;
                    info.Children.Add(new TextBlock { Text = rel, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = song.Id });
                    var inLists = lists.Count(p => p.Songs.Any(s => s.Id.Equals(song.Id, StringComparison.OrdinalIgnoreCase)));
                    var bits = new List<string> { Path.GetExtension(song.Id).TrimStart('.').ToUpperInvariant(), Text.Time(song.Seconds) };
                    if (Duplicates.Kbps(song) is > 0 and var k) bits.Add($"{k} kbps");
                    if (song.Size > 0) bits.Add($"{song.Size / 1048576.0:0.0} MB");
                    if (inLists > 0) bits.Add(inLists == 1 ? "in 1 playlist" : $"in {inLists} playlists");
                    info.Children.Add(Ui.Muted(string.Join(" · ", bits.Where(b => b.Length > 0)), 11.5));
                    row.Children.Add(info);
                    box.Children.Add(row);
                }
                list.Children.Add(box);
            }
        }
        Fill();
        panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var (buttons, ok, _) = Dialog.Buttons("Done", null);
        ok.Click += (_, _) => w.Close();
        ok.IsCancel = true;
        panel.Children.Add(buttons);
        Dialog.Card(w, owner, "Duplicates", panel);
        w.ShowDialog();
    }
}
