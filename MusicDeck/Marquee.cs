using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MusicDeck;

/// <summary>
/// One line of text that, when it doesn't fit, slides along to show the rest, waits, and comes back (song titles in the
/// player bar and the Now playing column).
/// </summary>
internal sealed class Marquee : Canvas
{
    public TextBlock Block { get; } = new() { TextWrapping = TextWrapping.NoWrap };
    private readonly TranslateTransform _move = new();
    // the waits are a timer, not part of an endless animation: WPF draws every frame while an animation runs, so the
    // title only animates while it moves (and not at all while it can't be seen: MusicDeck in the tray, minimized)
    private readonly System.Windows.Threading.DispatcherTimer _wait = new() { Interval = Pause };
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(2.5), Back = TimeSpan.FromSeconds(0.8);
    private double _over;
    private bool _atEnd;
    private Window? _window;

    public Marquee()
    {
        ClipToBounds = true;
        Block.RenderTransform = _move;
        // drawn once into a bitmap that then only moves: redrawing the text at every frame of a slide cost about a fifth
        // of a processor core (measured with two titles sliding)
        Block.CacheMode = new BitmapCache { SnapsToDevicePixels = true };
        Children.Add(Block);
        SizeChanged += (_, _) => Restart();
        IsVisibleChanged += (_, _) => Restart();
        _wait.Tick += (_, _) => Step();
        Loaded += (_, _) =>
        {
            if (_window is null && Window.GetWindow(this) is { } w)
            {
                _window = w;
                w.StateChanged += (_, _) => Restart();
            }
            Restart();
        };
        Unloaded += (_, _) => _wait.Stop();
    }

    public string Text
    {
        get => Block.Text;
        set
        {
            if (Block.Text == value) return;
            Block.Text = value;
            // a fitted Marquee asks for no width, so a new text changes nothing its parent would notice: the row it's in
            // (TitleRow) is told, else it kept the last title's width
            InvalidateMeasure();
            (VisualTreeHelper.GetParent(this) as UIElement)?.InvalidateMeasure();
            Restart();
        }
    }

    protected override Size MeasureOverride(Size constraint)
    {
        Block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return new Size(double.IsInfinity(constraint.Width) ? Block.DesiredSize.Width : 0, Block.DesiredSize.Height);
    }

    /// <summary>Back to the start; then, if the text is too long and can be seen: wait, slide to the end at an easy reading
    /// speed, wait, slide back, and again.</summary>
    private void Restart()
    {
        _wait.Stop();
        _move.BeginAnimation(TranslateTransform.XProperty, null);
        _move.X = 0;
        _atEnd = false;
        Block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _over = Block.DesiredSize.Width - ActualWidth;
        if (ActualWidth <= 0 || _over <= 2 || !IsVisible || _window?.WindowState == WindowState.Minimized) return;
        _wait.Interval = Pause;
        _wait.Start();
    }

    /// <summary>The wait is over: slide one way, then wait again.</summary>
    private void Step()
    {
        _wait.Stop();
        var slide = _atEnd ? Back : TimeSpan.FromSeconds(Math.Max(1.5, _over / 32));
        _atEnd = !_atEnd;
        var a = new DoubleAnimation(_atEnd ? -_over - 4 : 0, new Duration(slide)) { EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
        Timeline.SetDesiredFrameRate(a, 30);   // smooth enough for a slow slide, half the frames
        _move.BeginAnimation(TranslateTransform.XProperty, a);
        _wait.Interval = slide + Pause;
        _wait.Start();
    }
}

/// <summary>
/// A title and a button right after it (the favorite heart): the title takes the width it needs, up to the room the button
/// leaves; a longer one slides (<see cref="Marquee"/>). Both are centred on the line.
/// </summary>
internal sealed class TitleRow : Panel
{
    public TitleRow(UIElement title, UIElement after)
    {
        Children.Add(title);
        Children.Add(after);
    }

    private double _natural;   // the title's whole width

    private (double Title, double After) Widths(double room)
    {
        var after = Children[1].DesiredSize.Width;
        return (Math.Min(_natural, Math.Max(0, room - after)), after);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        Children[1].Measure(constraint);
        Children[0].Measure(new Size(double.PositiveInfinity, constraint.Height));
        _natural = Children[0].DesiredSize.Width;
        var (title, after) = Widths(constraint.Width);
        // measured again at the width it gets: asking for its whole width would keep it from being narrower (no clip, no slide)
        Children[0].Measure(new Size(title, constraint.Height));
        return new Size(title + after, Math.Max(Children[0].DesiredSize.Height, Children[1].DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size size)
    {
        var (title, after) = Widths(size.Width);
        double Top(UIElement e) => Math.Max(0, (size.Height - e.DesiredSize.Height) / 2);
        Children[0].Arrange(new Rect(0, Top(Children[0]), title, Children[0].DesiredSize.Height));
        Children[1].Arrange(new Rect(title, Top(Children[1]), after, Children[1].DesiredSize.Height));
        return size;
    }
}
