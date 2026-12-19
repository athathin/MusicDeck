using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MusicDeck.Services;

namespace MusicDeck;

/// <summary>
/// A song's lyrics as a scrolling list (timed lines light up with the song; click a line to jump there), or what to do when
/// there are none: look them up on LRCLIB, or write and time them yourself. Used by the Now playing column and the full
/// lyrics page.
/// </summary>
internal sealed class LyricsView
{
    private readonly Song _song;
    private readonly bool _big;
    private readonly StackPanel _panel = new();
    private TextBlock? _pressed;
    private LyricsText? _lyrics;
    private int _line = -2;
    private int _delay;

    public ScrollViewer Element { get; }

    public LyricsView(Song song, bool big)
    {
        _song = song;
        _big = big;
        _panel.Margin = new Thickness(0, 0, 12, big ? 200 : 40);
        // not focusable: a click focusing it made the Now playing column scroll it into view, and the line under the
        // pointer when the button came up (the one that played) was another than the one pressed
        Element = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _panel, Focusable = false };
        // the next line starting moved the lines under the pointer, and a click then played the line after the one aimed
        // at: while the pointer is on the lyrics they stay put, and catch up when it leaves
        Element.MouseLeave += (_, _) => _line = -2;
        Fill();
    }

    private void Fill()
    {
        _panel.Children.Clear();
        _line = -2;
        _lyrics = Lyrics.For(_song);
        _delay = Lyrics.DelayFor(_song);
        if (_lyrics is not null) { Show(_lyrics); return; }
        var where = _song.IsStream ? "" : " MusicDeck shows lyrics saved in the song's tags, or in a .lrc file next to it with the same name.";
        if (Store.Current.LyricsOnline)
        {
            _panel.Children.Add(Ui.Muted("Looking for lyrics on LRCLIB…", _big ? 14 : 13));
            var panel = _panel;
            _ = Application.Current.Dispatcher.InvokeAsync(async () =>
            {
                var found = await Lyrics.Online(_song);
                if (!ReferenceEquals(panel, _panel) || _lyrics is not null) return;
                _panel.Children.Clear();
                if (found is null) Empty("No lyrics for this song, here or on LRCLIB." + where);
                else { _lyrics = found; Show(found); }
            });
        }
        else
        {
            Empty("No lyrics for this song." + where);
            var turnOn = Small("Look up lyrics online", () => { Store.Update(x => x.LyricsOnline = true); Fill(); });
            _panel.Children.Insert(1, turnOn);
            _panel.Children.Add(Ui.Muted("Looking up uses LRCLIB, a free lyrics site: only the song's artist, title and length are sent.", 11.5, new Thickness(0, 8, 0, 0)));
        }
    }

    private void Empty(string text)
    {
        _panel.Children.Add(Ui.Muted(text, _big ? 14 : 13));
        _panel.Children.Add(Small("Write them yourself…", Edit));
    }

    private static Button Small(string text, Action click)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        b.Click += (_, _) => click();
        return b;
    }

    private void Edit()
    {
        if (LyricsEditor.Open(_song, _lyrics)) Fill();
    }

    private void Show(LyricsText lyrics)
    {
        foreach (var (at, text) in lyrics.Lines)
        {
            var line = new TextBlock
            {
                Text = text.Length == 0 ? " " : text,
                FontSize = lyrics.Timed ? (_big ? 22 : 17) : (_big ? 17 : 14),
                FontWeight = lyrics.Timed ? FontWeights.SemiBold : FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, lyrics.Timed ? (_big ? 14 : 10) : 5),
                Foreground = lyrics.Timed ? Ui.R("Muted") : Ui.R("Text"),
                Cursor = lyrics.Timed ? Cursors.Hand : null
            };
            if (lyrics.Timed)
            {
                var jump = at;
                // the line pressed and let go of is the one that plays
                line.MouseLeftButtonDown += (_, _) => _pressed = line;
                line.MouseLeftButtonUp += (_, _) =>
                {
                    if (_pressed == line && Player.Current?.Id == _song.Id) Player.Seek(jump + TimeSpan.FromMilliseconds(_delay));
                    _pressed = null;
                };
            }
            _panel.Children.Add(line);
        }
        var foot = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
        var edit = new TextBlock { Text = lyrics.Timed ? "Edit" : "Edit or time them", Foreground = Ui.R("AccentHover"), FontSize = 11.5, Cursor = Cursors.Hand, Margin = new Thickness(10, 0, 0, 0) };
        edit.MouseLeftButtonUp += (_, _) => Edit();
        DockPanel.SetDock(edit, Dock.Right);
        foot.Children.Add(edit);
        foot.Children.Add(Ui.Muted(lyrics.Source == "your own lyrics" ? "Written in MusicDeck" : "Lyrics from " + lyrics.Source, 11.5));
        _panel.Children.Add(foot);
        if (lyrics.Timed) _panel.Children.Add(Nudge());
    }

    /// <summary>Timed lyrics a bit off for this version of the song: move them half a second a click (kept for the song).</summary>
    private UIElement Nudge()
    {
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        var label = Ui.Muted("", 11.5);
        label.VerticalAlignment = VerticalAlignment.Center;
        void Show() => label.Text = _delay == 0 ? "Lyrics early or late?" : _delay > 0 ? $"Lyrics {_delay / 1000.0:0.0} s later" : $"Lyrics {-_delay / 1000.0:0.0} s sooner";
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        TextBlock Link(string text, Func<int> by)
        {
            var t = new TextBlock { Text = text, Foreground = Ui.R("AccentHover"), FontSize = 11.5, Cursor = Cursors.Hand, Margin = new Thickness(10, 0, 0, 0) };
            t.MouseLeftButtonUp += (_, _) =>
            {
                _delay = Math.Clamp(_delay + by(), -30_000, 30_000);
                Lyrics.SetDelay(_song, _delay);
                _line = -2;
                Show();
            };
            return t;
        }
        buttons.Children.Add(Link("Sooner", () => -500));
        buttons.Children.Add(Link("Later", () => 500));
        buttons.Children.Add(Link("Reset", () => -_delay));
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(buttons);
        row.Children.Add(label);
        Show();
        return row;
    }

    /// <summary>Timed lyrics: the line being sung lights up and stays in view.</summary>
    public void Tick(TimeSpan position)
    {
        if (_lyrics is not { Timed: true } lyrics || Player.Current?.Id != _song.Id) return;
        var line = lyrics.LineAt(position + TimeSpan.FromMilliseconds(150 - _delay));
        if (line == _line) return;
        _line = line;
        for (var i = 0; i < lyrics.Lines.Count && i < _panel.Children.Count; i++)
            if (_panel.Children[i] is TextBlock t) t.Foreground = i == line ? Ui.R("Text") : i < line ? Ui.Hex("#6B6E80") : Ui.R("Muted");
        if (Element.IsMouseOver) return;
        if (line >= 0 && line < _panel.Children.Count && _panel.Children[line] is FrameworkElement el)
        {
            try
            {
                var y = el.TransformToAncestor(_panel).Transform(new Point(0, 0)).Y;
                Element.ScrollToVerticalOffset(Math.Max(0, y - Element.ViewportHeight * 0.35));
            }
            catch (InvalidOperationException) { _line = -2; }   // not laid out yet: next tick
        }
    }
}
