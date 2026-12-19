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

    public Marquee()
    {
        ClipToBounds = true;
        Block.RenderTransform = _move;
        Children.Add(Block);
        SizeChanged += (_, _) => Restart();
    }

    public string Text
    {
        get => Block.Text;
        set
        {
            if (Block.Text == value) return;
            Block.Text = value;
            Restart();
        }
    }

    protected override Size MeasureOverride(Size constraint)
    {
        Block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return new Size(double.IsInfinity(constraint.Width) ? Block.DesiredSize.Width : 0, Block.DesiredSize.Height);
    }

    private void Restart()
    {
        _move.BeginAnimation(TranslateTransform.XProperty, null);
        _move.X = 0;
        Block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var over = Block.DesiredSize.Width - ActualWidth;
        if (ActualWidth <= 0 || over <= 2) return;
        // wait, slide to the end at an easy reading speed, wait, slide back
        var slide = TimeSpan.FromSeconds(Math.Max(1.5, over / 32));
        var wait = TimeSpan.FromSeconds(2.5);
        var a = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
        var t = wait;
        a.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(t)));
        t += slide;
        a.KeyFrames.Add(new EasingDoubleKeyFrame(-over - 4, KeyTime.FromTimeSpan(t), new SineEase { EasingMode = EasingMode.EaseInOut }));
        t += wait;
        a.KeyFrames.Add(new LinearDoubleKeyFrame(-over - 4, KeyTime.FromTimeSpan(t)));
        t += TimeSpan.FromSeconds(0.8);
        a.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(t), new SineEase { EasingMode = EasingMode.EaseInOut }));
        _move.BeginAnimation(TranslateTransform.XProperty, a);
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
