using Windows.Media;
using Windows.Storage.Streams;

namespace MusicDeck.Services;

/// <summary>
/// Windows' own media controls: the keyboard's play/next/previous keys, and the song (with its cover) in the volume pop-up and
/// on the lock screen. A Windows media player object provides them to a desktop app; it plays nothing itself.
/// </summary>
internal static class MediaControls
{
    private static Windows.Media.Playback.MediaPlayer? _host;
    private static SystemMediaTransportControls? _smtc;
    private static string? _shownId;
    private static PlayState _shownState = (PlayState)(-1);

    public static void Start(System.Windows.Threading.Dispatcher ui)
    {
        try
        {
            _host = new Windows.Media.Playback.MediaPlayer();
            _host.CommandManager.IsEnabled = false;
            _smtc = _host.SystemMediaTransportControls;
            _smtc.IsEnabled = true;
            _smtc.IsPlayEnabled = _smtc.IsPauseEnabled = _smtc.IsNextEnabled = _smtc.IsPreviousEnabled = _smtc.IsStopEnabled = true;
            _smtc.ButtonPressed += (_, e) => ui.BeginInvoke(() =>
            {
                switch (e.Button)
                {
                    case SystemMediaTransportControlsButton.Play: Player.Toggle(); break;
                    case SystemMediaTransportControlsButton.Pause: Player.Pause(); break;
                    case SystemMediaTransportControlsButton.Next: Player.Next(); break;
                    case SystemMediaTransportControlsButton.Previous: Player.Previous(); break;
                    case SystemMediaTransportControlsButton.Stop: Player.Stop(); break;
                }
            });
            _smtc.PlaybackPositionChangeRequested += (_, e) => ui.BeginInvoke(() => Player.Seek(e.RequestedPlaybackPosition));
            Player.Changed += Update;
            Update();
        }
        catch (Exception e)
        {
            Log.Write(e, "Media controls");
            _smtc = null;
        }
    }

    private static void Update()
    {
        if (_smtc is null) return;
        try
        {
            var song = Player.Current;
            var state = Player.State;
            if (state != _shownState)
            {
                _shownState = state;
                _smtc.PlaybackStatus = state switch
                {
                    PlayState.Playing => MediaPlaybackStatus.Playing,
                    PlayState.Paused => MediaPlaybackStatus.Paused,
                    PlayState.Loading => MediaPlaybackStatus.Changing,
                    _ => song is null ? MediaPlaybackStatus.Closed : MediaPlaybackStatus.Stopped
                };
            }
            if (song?.Id != _shownId)
            {
                _shownId = song?.Id;
                var d = _smtc.DisplayUpdater;
                d.ClearAll();
                if (song is not null)
                {
                    d.Type = MediaPlaybackType.Music;
                    d.MusicProperties.Title = song.Title;
                    d.MusicProperties.Artist = song.Artist;
                    d.MusicProperties.AlbumTitle = song.Album;
                    if (Library.Cover(song) is { } cover)
                    {
                        var stream = new InMemoryRandomAccessStream();
                        using (var w = new DataWriter(stream.GetOutputStreamAt(0)))
                        {
                            w.WriteBytes(cover);
                            w.StoreAsync().AsTask().Wait();
                            w.DetachStream();
                        }
                        d.Thumbnail = RandomAccessStreamReference.CreateFromStream(stream);
                    }
                }
                d.Update();
            }
            if (song is not null)
            {
                var timeline = new SystemMediaTransportControlsTimelineProperties
                {
                    StartTime = TimeSpan.Zero,
                    MinSeekTime = TimeSpan.Zero,
                    Position = Player.Position,
                    MaxSeekTime = Player.Duration,
                    EndTime = Player.Duration
                };
                _smtc.UpdateTimelineProperties(timeline);
            }
        }
        catch (Exception e) { Log.Write(e, "Media controls update"); }
    }

    public static void Stop()
    {
        try
        {
            if (_smtc is not null) _smtc.IsEnabled = false;
            _host?.Dispose();
        }
        catch { }
    }
}
