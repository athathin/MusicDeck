using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MusicDeck.Services;

namespace MusicDeck;

/// <summary>
/// Write a song's lyrics (type or paste them), then optionally time them: the song plays and you tap Space as each line
/// starts. Saved as an .lrc next to your own song, or in the shared lyrics folder for a streamed one.
/// </summary>
internal sealed class LyricsEditor : Window
{
    private readonly Song _song;
    private readonly TextBox _text = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 380, FontSize = 14, VerticalContentAlignment = VerticalAlignment.Top };
    private readonly Grid _writePane = new();
    private readonly DockPanel _timePane = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel _lines = new();
    private readonly ScrollViewer _linesScroll;
    private readonly TextBlock _clock = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    private readonly System.Windows.Threading.DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private List<string> _texts = [];
    private List<TimeSpan?> _times = [];
    private int _at;
    private bool _saved;

    private LyricsEditor(Window owner, Song song, LyricsText? existing)
    {
        _song = song;
        Width = 560;
        SizeToContent = SizeToContent.Height;
        var panel = new StackPanel();
        panel.Children.Add(Ui.Heading("Lyrics for " + song.Title));
        panel.Children.Add(Ui.Muted(song.ArtistOrUnknown, 12.5, new Thickness(0, 2, 0, 12)));

        // 1. writing
        _text.Text = existing is null ? "" : string.Join("\n", existing.Lines.Select(l => l.Text));
        var hinted = Ui.HintBox(_text, "Type or paste the lyrics, one line each");
        var write = new StackPanel();
        write.Children.Add(hinted);
        write.Children.Add(Ui.Muted("Saved " + (song.IsStream ? "in your music folder (.musicdeck\\lyrics), so the phone gets them too." : "as an .lrc file next to the song, which other players read too."), 11.5, new Thickness(0, 8, 0, 0)));
        _writePane.Children.Add(write);
        panel.Children.Add(_writePane);

        // 2. timing
        _linesScroll = new ScrollViewer { Height = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _lines };
        var help = Ui.Muted("Play the song and press Space (or click Stamp) as each line starts. Backspace steps back a line; click a line to go to it.", 12, new Thickness(0, 0, 0, 8));
        help.TextWrapping = TextWrapping.Wrap;
        DockPanel.SetDock(help, Dock.Top);
        _timePane.Children.Add(help);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(controls, Dock.Bottom);
        var play = new Button { Content = "Play / pause", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0) };
        play.Click += (_, _) => { PlayIfNeeded(); Player.Toggle(); };
        var stamp = new Button { Content = "Stamp line (Space)", Style = Ui.S("AccentButton"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0) };
        stamp.Click += (_, _) => Stamp();
        var back = new Button { Content = "Back a line", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 12, 0) };
        back.Click += (_, _) => Back();
        foreach (var b in new[] { play, stamp, back }) { b.Focusable = false; controls.Children.Add(b); }
        controls.Children.Add(_clock);
        _timePane.Children.Add(controls);
        _timePane.Children.Add(_linesScroll);
        panel.Children.Add(_timePane);

        var (buttons, ok, cancel) = Dialog.Buttons("Save", "Cancel");
        var time = new Button { Content = existing is { Timed: true } ? "Re-time them" : "Time them to the song", MinWidth = 84, Margin = new Thickness(0, 0, 8, 0) };
        time.Click += (_, _) =>
        {
            if (_timePane.Visibility == Visibility.Visible) { ShowWriting(); time.Content = "Time them to the song"; }
            else if (StartTiming(existing)) time.Content = "Back to the text";
        };
        buttons.Children.Insert(0, time);
        ok.Click += (_, _) => Save();
        if (cancel is not null) cancel.Click += (_, _) => Close();
        panel.Children.Add(buttons);

        Dialog.Card(this, owner, "Lyrics", panel);
        PreviewKeyDown += Keys;
        _tick.Tick += (_, _) => ShowClock();
        Closed += (_, _) => _tick.Stop();
        Loaded += (_, _) => _text.Focus();
    }

    /// <summary>Opens the editor; true when lyrics were saved.</summary>
    public static bool Open(Song song, LyricsText? existing)
    {
        var e = new LyricsEditor(Application.Current.MainWindow, song, existing);
        e.ShowDialog();
        return e._saved;
    }

    private void PlayIfNeeded()
    {
        if (Player.Current?.Id != _song.Id) Player.PlayList([_song]);
    }

    private bool StartTiming(LyricsText? existing)
    {
        var texts = _text.Text.Replace("\r", "").Split('\n').Select(l => l.Trim()).ToList();
        while (texts.Count > 0 && texts[^1].Length == 0) texts.RemoveAt(texts.Count - 1);
        if (texts.Count == 0) { _text.Focus(); return false; }
        // keep earlier times when the text didn't change
        var keep = existing is { Timed: true } && existing.Lines.Select(l => l.Text.Trim()).SequenceEqual(texts);
        _texts = texts;
        _times = texts.Select((_, i) => keep ? existing!.Lines[i].At : (TimeSpan?)null).ToList();
        _at = keep ? texts.Count : 0;
        _lines.Children.Clear();
        for (var i = 0; i < texts.Count; i++)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 8, 2), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            var when = new TextBlock { Width = 64, FontSize = 12.5, Foreground = Ui.R("Muted"), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(when, Dock.Left);
            row.Children.Add(when);
            row.Children.Add(new TextBlock { Text = texts[i].Length == 0 ? "♪" : texts[i], FontSize = 14.5, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(6, 4, 6, 4) });
            var index = i;
            row.MouseLeftButtonUp += (_, _) =>
            {
                _at = index;
                if (_times[index] is { } t && Player.Current?.Id == _song.Id) Player.Seek(t - TimeSpan.FromSeconds(2) < TimeSpan.Zero ? TimeSpan.Zero : t - TimeSpan.FromSeconds(2));
                ShowLines();
            };
            _lines.Children.Add(row);
        }
        _writePane.Visibility = Visibility.Collapsed;
        _timePane.Visibility = Visibility.Visible;
        if (_at >= texts.Count) _at = 0;
        PlayIfNeeded();
        ShowLines();
        _tick.Start();
        Keyboard.Focus(this);
        return true;
    }

    private void ShowWriting()
    {
        _tick.Stop();
        _timePane.Visibility = Visibility.Collapsed;
        _writePane.Visibility = Visibility.Visible;
        _text.Focus();
    }

    private void Keys(object sender, KeyEventArgs e)
    {
        if (_timePane.Visibility != Visibility.Visible) return;
        if (e.Key == Key.Space) { Stamp(); e.Handled = true; }
        else if (e.Key == Key.Back) { Back(); e.Handled = true; }
    }

    private void Stamp()
    {
        if (_at >= _texts.Count || Player.Current?.Id != _song.Id) return;
        // a tap is a little late: the line started a moment before
        var t = Player.Position - TimeSpan.FromMilliseconds(150);
        _times[_at] = t < TimeSpan.Zero ? TimeSpan.Zero : t;
        _at++;
        ShowLines();
    }

    private void Back()
    {
        if (_at == 0) return;
        _at--;
        _times[_at] = null;
        var before = _at > 0 && _times[_at - 1] is { } t ? t : TimeSpan.Zero;
        if (Player.Current?.Id == _song.Id) Player.Seek(before - TimeSpan.FromSeconds(1) < TimeSpan.Zero ? TimeSpan.Zero : before - TimeSpan.FromSeconds(1));
        ShowLines();
    }

    private void ShowLines()
    {
        for (var i = 0; i < _lines.Children.Count; i++)
        {
            var row = (DockPanel)_lines.Children[i];
            ((TextBlock)row.Children[0]).Text = _times[i] is { } t ? $"{(int)t.TotalMinutes}:{t.Seconds:00}.{t.Milliseconds / 100}" : "";
            var line = (TextBlock)row.Children[1];
            line.Foreground = i == _at ? Ui.R("Text") : _times[i] is null ? Ui.R("Muted") : Ui.Hex("#9A9DB0");
            row.Background = i == _at ? Ui.R("CardHover") : Brushes.Transparent;
        }
        if (_at < _lines.Children.Count && _lines.Children[_at] is FrameworkElement el)
            Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    var y = el.TransformToAncestor(_lines).Transform(new Point(0, 0)).Y;
                    _linesScroll.ScrollToVerticalOffset(Math.Max(0, y - _linesScroll.ViewportHeight * 0.4));
                }
                catch (InvalidOperationException) { }
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        ShowClock();
    }

    private void ShowClock()
    {
        var p = Player.Current?.Id == _song.Id ? Player.Position : TimeSpan.Zero;
        var done = _times.Count(t => t is not null);
        _clock.Text = $"{(int)p.TotalMinutes}:{p.Seconds:00}  ·  {done}/{_texts.Count} timed";
        _clock.Foreground = Ui.R("Muted");
    }

    private void Save()
    {
        List<(TimeSpan?, string)> lines;
        if (_timePane.Visibility == Visibility.Visible)
        {
            // times must go forward: a line without one (or out of order) is saved without a time
            lines = [];
            var last = TimeSpan.MinValue;
            var anyTimed = _times.Any(t => t is not null);
            for (var i = 0; i < _texts.Count; i++)
            {
                TimeSpan? t = _times[i] is { } x && x >= last ? x : null;
                if (t is { } ok) last = ok;
                else if (anyTimed) t = last == TimeSpan.MinValue ? TimeSpan.Zero : last;   // keeps the file all timed
                lines.Add((t, _texts[i]));
            }
        }
        else
        {
            var texts = _text.Text.Replace("\r", "").Split('\n').Select(l => l.TrimEnd()).ToList();
            while (texts.Count > 0 && texts[^1].Length == 0) texts.RemoveAt(texts.Count - 1);
            if (texts.Count == 0) { _text.Focus(); return; }
            lines = texts.Select(t => ((TimeSpan?)null, t)).ToList();
        }
        try
        {
            Lyrics.Save(_song, Lyrics.ToLrc(_song, lines));
            _saved = true;
            Close();
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            Dialog.Tell(this, "Couldn't save the lyrics", e.Message);
        }
    }
}
