using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Shell;
using MusicDeck.Services;

namespace MusicDeck;

/// <summary>Previous / play-pause / next under the window's taskbar thumbnail, and the song's progress on its button.</summary>
internal sealed partial class MainWindow
{
    private ThumbButtonInfo? _thumbPlay;
    private static readonly ImageSource PlayIcon = GlyphImage("\uE768"), PauseIcon = GlyphImage("\uE769");

    private void SetUpTaskbar()
    {
        var prev = new ThumbButtonInfo { ImageSource = GlyphImage("\uE892"), Description = "Previous" };
        prev.Click += (_, _) => Player.Previous();
        _thumbPlay = new ThumbButtonInfo { ImageSource = PlayIcon, Description = "Play" };
        _thumbPlay.Click += (_, _) => Player.Toggle();
        var next = new ThumbButtonInfo { ImageSource = GlyphImage("\uE893"), Description = "Next" };
        next.Click += (_, _) => Player.Next();
        TaskbarItemInfo = new TaskbarItemInfo { ThumbButtonInfos = [prev, _thumbPlay, next] };
        UpdateTaskbar();
    }

    private void UpdateTaskbar()
    {
        if (_thumbPlay is null || TaskbarItemInfo is null) return;
        var playing = Player.State is PlayState.Playing or PlayState.Loading;
        _thumbPlay.ImageSource = playing ? PauseIcon : PlayIcon;
        _thumbPlay.Description = playing ? "Pause" : "Play";
        var d = Player.Duration.TotalSeconds;
        if (Player.Current is null || d <= 0) TaskbarItemInfo.ProgressState = TaskbarItemProgressState.None;
        else
        {
            TaskbarItemInfo.ProgressState = Player.State == PlayState.Paused ? TaskbarItemProgressState.Paused : TaskbarItemProgressState.Normal;
            TaskbarItemInfo.ProgressValue = Math.Clamp(Player.Position.TotalSeconds / d, 0, 1);
        }
    }

    /// <summary>A Segoe Fluent Icons glyph as a white picture (thumbnail buttons want images).</summary>
    private static ImageSource GlyphImage(string glyph)
    {
        var face = new Typeface(new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var text = new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 16, Brushes.White, 1.0);
        var geometry = text.BuildGeometry(new Point(0, 0));
        var group = new DrawingGroup();
        // a clear square keeps every icon the same size and centred
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
        group.Children.Add(new GeometryDrawing(Brushes.White, null, geometry));
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }
}
