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
