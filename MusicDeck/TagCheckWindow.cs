using System.IO;
using System.Windows;
using System.Windows.Controls;
using MusicDeck.Services;

namespace MusicDeck;

/// <summary>Songs whose tags disagree with their file's name (<see cref="TagCheck"/>): fix each from the name, or leave it.</summary>
internal static class TagCheckWindow
{
    public static void Open(Window owner)
    {
        var issues = TagCheck.Find(Library.All(), Store.Current.TagCheckIgnored.ToHashSet(StringComparer.OrdinalIgnoreCase));
        if (issues.Count == 0)
        {
            Dialog.Tell(owner, "Tags look right", "Every song's tags agree with its file's name.");
            return;
        }
        var w = new Window { SizeToContent = SizeToContent.WidthAndHeight };
        var panel = new StackPanel { Width = 620 };
        panel.Children.Add(Ui.Heading("Check tags"));
        var note = Ui.Muted("", margin: new Thickness(0, 8, 0, 12));
        panel.Children.Add(note);
        var list = new StackPanel();
        void Fill()
        {
            list.Children.Clear();
            note.Text = (issues.Count == 1 ? "1 song's" : $"{issues.Count} songs'") +
                " tags name another version or artist than the file's name. Wrong tags can bring the wrong lyrics. \"Use the file's name\" fixes the tags (the phone gets them when SyncDeck syncs); \"Leave it\" stops asking about the song on this PC.";
            foreach (var issue in issues.ToList())
            {
                var song = issue.Song;
                var box = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
                box.Children.Add(new TextBlock { Text = Path.GetFileName(song.Id), FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = song.Id });
                void Line(string label, string tags, string name)
                {
                    var t = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
                    t.Inlines.Add(new System.Windows.Documents.Run(label + ": ") { Foreground = Ui.R("Muted") });
                    t.Inlines.Add(new System.Windows.Documents.Run(tags) { TextDecorations = TextDecorations.Strikethrough, Foreground = Ui.R("Muted") });
                    t.Inlines.Add(new System.Windows.Documents.Run("  →  " + name));
                    box.Children.Add(t);
                }
                if (issue.OtherVersion) Line("Title", song.Title, issue.NameTitle);
                if (issue.OtherArtist) Line("Artist", song.Artist, issue.NameArtist);
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
                var fix = new Button { Content = "Use the file's name", Style = Ui.S("AccentButton") };
                Ui.AutomationName(fix, "Use the file's name for " + Path.GetFileName(song.Id));
                fix.Click += (_, _) =>
                {
                    var failed = Tags.Save([song], TagCheck.FixFor(issue));
                    if (failed.Count > 0) { Dialog.Tell(w, "Couldn't change it", $"{Path.GetFileName(song.Id)}: {failed[0].Why}."); return; }
                    Lyrics.ForgetOnline(song);
                    issues.Remove(issue);
                    if (issues.Count == 0) w.Close(); else Fill();
                };
                var edit = new Button { Content = "Edit details…", Margin = new Thickness(8, 0, 0, 0) };
                edit.Click += (_, _) =>
                {
                    TagEditor.Edit(w, [song]);
                    issues.Remove(issue);
                    if (issues.Count == 0) w.Close(); else Fill();
                };
                var leave = new Button { Content = "Leave it", Margin = new Thickness(8, 0, 0, 0) };
                leave.Click += (_, _) =>
                {
                    Store.Update(s => s.TagCheckIgnored.Add(song.Id));
                    issues.Remove(issue);
                    if (issues.Count == 0) w.Close(); else Fill();
                };
                row.Children.Add(fix);
                row.Children.Add(edit);
                row.Children.Add(leave);
                box.Children.Add(row);
                list.Children.Add(box);
            }
        }
        Fill();
        panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var (buttons, ok, _) = Dialog.Buttons("Done", null);
        ok.Click += (_, _) => w.Close();
        ok.IsCancel = true;
        panel.Children.Add(buttons);
        Dialog.Card(w, owner, "Check tags", panel);
        w.ShowDialog();
    }
}
