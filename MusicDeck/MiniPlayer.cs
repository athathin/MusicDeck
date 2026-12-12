using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MusicDeck.Services;

namespace MusicDeck;

/// <summary>
/// The mini player: a small window that stays on top of the others, with the cover, title, artist, previous / play /
/// next and the seek bar. Drag it anywhere; it remembers where. Opening it hides the big window; the expand button
/// brings that back.
/// </summary>
internal sealed class MiniPlayer : Window
{
    private static MiniPlayer? _open;

    public static bool IsOpen => _open is not null;

    /// <summary>Shows the mini player (and hides the big window).</summary>
    public static void Open()
    {
        if (_open is null)
        {
            _open = new MiniPlayer();
            _open.Closed += (_, _) => _open = null;
            _open.Show();
        }
        _open.Activate();
        (Application.Current as App)?.Window?.Hide();
    }

    /// <summary>Back to the big window.</summary>
    public static void Expand()
    {
        _open?.Close();
        (Application.Current as App)?.ShowWindow();
    }

    public static void CloseIfOpen() => _open?.Close();

    public static void Toggle()
    {
        if (_open is null) Open();
        else Expand();
    }

    private const double W = 380;
    private readonly Grid _cover = new() { Width = 64, Height = 64 };
    private readonly Marquee _title = new();
    private readonly TextBlock _artist = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _play;
    private readonly Slider _seek = new() { Minimum = 0, Maximum = 1, Margin = new Thickness(0, 6, 0, 0), SmallChange = 5, LargeChange = 15 };
    private readonly TextBlock _time = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
    private readonly System.Windows.Threading.DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool _seeking;
    private string? _shown = "\0";

    private MiniPlayer()
    {
        Title = "MusicDeck";
        Width = W;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        Foreground = Ui.R("Text");
        FontFamily = new FontFamily("Segoe UI");
        UseLayoutRounding = true;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _cover.VerticalAlignment = VerticalAlignment.Top;
        _cover.Cursor = Cursors.Hand;
        _cover.ToolTip = "Open MusicDeck";
        _cover.MouseLeftButtonUp += (_, e) => { e.Handled = true; Expand(); };
        grid.Children.Add(_cover);

        // title, artist, then the buttons
        var middle = new StackPanel { Margin = new Thickness(12, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        _title.Block.FontSize = 14;
        _title.Block.FontWeight = FontWeights.SemiBold;
        _title.Height = 20;
        _artist.Foreground = Ui.R("Muted");
        middle.Children.Add(_title);
        middle.Children.Add(_artist);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-6, 4, 0, 0) };
        buttons.Children.Add(Ui.IconButton("", "Previous", Player.Previous, 14));
        _play = new Button { Width = 32, Height = 32, Padding = new Thickness(0), Style = Ui.S("AccentButton"), Margin = new Thickness(4, 0, 4, 0) };
        _play.Resources.Add(typeof(Border), new Style(typeof(Border)) { Setters = { new Setter(Border.CornerRadiusProperty, new CornerRadius(16)) } });
        _play.Click += (_, _) => Player.Toggle();
        buttons.Children.Add(_play);
        buttons.Children.Add(Ui.IconButton("", "Next", Player.Next, 14));
        _time.Foreground = Ui.R("Muted");
        buttons.Children.Add(_time);
        middle.Children.Add(buttons);
        Grid.SetColumn(middle, 1);
        grid.Children.Add(middle);

        // the big window, and close
        var side = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -4, -6, 0) };
        side.Children.Add(Ui.IconButton("", "Close the mini player", Close, 10, "Close (the music keeps playing)"));
        side.Children.Add(Ui.IconButton("", "Open MusicDeck", Expand, 12, "Back to the big window (Esc)"));
        Grid.SetColumn(side, 2);
        grid.Children.Add(side);

        Ui.AutomationName(_seek, "Position in the song");
        _seek.PreviewMouseLeftButtonDown += (_, _) => _seeking = true;
        _seek.PreviewMouseLeftButtonUp += (_, _) => { _seeking = false; Player.Seek(TimeSpan.FromSeconds(_seek.Value)); };
        _seek.ValueChanged += (_, _) => { if (_seeking) ShowTime(TimeSpan.FromSeconds(_seek.Value)); };
        Grid.SetRow(_seek, 1);
        Grid.SetColumnSpan(_seek, 3);
        grid.Children.Add(_seek);

        var card = new Border
        {
            Background = Ui.R("Panel"),
            BorderBrush = Ui.R("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12, 12, 12, 8),
            Margin = new Thickness(10),
            Child = grid,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.45, Color = Colors.Black }
        };
        // drag from anywhere that isn't a button or the seek bar
        card.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            try { DragMove(); } catch (InvalidOperationException) { return; }
            Store.Update(s => { s.MiniLeft = Left; s.MiniTop = Top; });
        };
        Content = card;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Space) { Player.Toggle(); e.Handled = true; }
            else if (e.Key == Key.Escape) { Expand(); e.Handled = true; }
            else if (e.Key == Key.Right && Keyboard.Modifiers == ModifierKeys.Control) Player.Next();
            else if (e.Key == Key.Left && Keyboard.Modifiers == ModifierKeys.Control) Player.Previous();
        };

        Loaded += (_, _) => Place();
        Player.Changed += Changed;
        Closed += (_, _) => { Player.Changed -= Changed; _tick.Stop(); };
        _tick.Tick += (_, _) => Tick();
        _tick.Start();
        Update();
    }

    /// <summary>Where it was last time, or the bottom right of the screen; always fully on a screen.</summary>
    private void Place()
    {
        var s = Store.Current;
        var area = SystemParameters.WorkArea;
        var left = s.MiniLeft ?? area.Right - ActualWidth - 8;
        var top = s.MiniTop ?? area.Bottom - ActualHeight - 8;
        left = Math.Clamp(left, SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - ActualWidth);
        top = Math.Clamp(top, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - ActualHeight);
        Left = left;
        Top = top;
    }

    private void Changed() => Dispatcher.BeginInvoke(Update);

    private void Update()
    {
        var song = Player.Current;
        if (song?.Id != _shown)
        {
            _shown = song?.Id;
            _cover.Children.Clear();
            _cover.Children.Add(Covers.Tile(song, 64, 8));
        }
        _title.Text = song?.Title ?? "Nothing playing";
        _artist.Text = song is null ? "" : song.ArtistOrUnknown + (song.IsStream ? "  ·  " + song.SourceName : "");
        var playing = Player.State is PlayState.Playing;
        _play.Content = Ui.Glyph(Player.State == PlayState.Loading ? "" : playing ? "" : "", 13, Brushes.White);
        Ui.AutomationName(_play, playing ? "Pause" : "Play");
        _play.ToolTip = (playing ? "Pause" : "Play") + " (Space)";
        Tick();
    }

    private void Tick()
    {
        if (_seeking) return;
        var dur = Player.Duration;
        _seek.Maximum = Math.Max(1, dur.TotalSeconds);
        _seek.Value = Math.Min(_seek.Maximum, Player.Position.TotalSeconds);
        _seek.IsEnabled = Player.Current is not null;
        ShowTime(Player.Position);
    }

    private void ShowTime(TimeSpan pos)
    {
        var dur = Player.Duration;
        _time.Text = Player.Current is null ? "" : Text.Time(pos) + (dur > TimeSpan.Zero ? " / " + Text.Time(dur) : "");
    }
}
