using System.IO;
using System.Windows.Threading;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace MusicDeck.Services;

internal enum PlayState { Stopped, Loading, Playing, Paused }

/// <summary>
/// The player: the queue, what's playing, shuffle and repeat, the sleep timer, and counting plays. Lives on the UI thread
/// (its events too); the sound itself runs on NAudio's thread through <see cref="Feed"/>.
/// </summary>
internal static class Player
{
    private static Dispatcher _ui = null!;
    private static IWavePlayer? _out;
    private static readonly Feed TheFeed = new();
    private static EqualizerProvider? _eq;
    private static Leveler? _leveler;
    private static VolumeSampleProvider? _volume;
    private static readonly DispatcherTimer Clock = new() { Interval = TimeSpan.FromMilliseconds(250) };

    private static List<Song> _queue = [];
    private static List<Song>? _unshuffled;
    private static int _index = -1;
    private static int _opening;   // which open is the latest (older ones are dropped when they finish)
    private static bool _counted;
    private static string? _preparedFor;
    private static TimeSpan _resumeAt;
    private static double _fade = 1;

    /// <summary>Anything changed: the song, playing or not, the queue, shuffle, repeat, the timer.</summary>
    public static event Action? Changed;
    /// <summary>A song couldn't be played (message for the user).</summary>
    public static event Action<string>? Problem;

    private static PlayState _state
    {
        get;
        set { field = value; RunClock(); }
    } = PlayState.Stopped;

    /// <summary>The clock runs only while there's something to time: a song playing, or the sleep timer.</summary>
    private static void RunClock() => Clock.IsEnabled = _state == PlayState.Playing || SleepAt is not null;

    // what the controls show: this PC's player, or the phone's while the music plays there (see Remote)
    public static PlayState State => Remote.Active ? Remote.State : _state;
    public static IReadOnlyList<Song> Queue => Remote.Active ? Remote.Queue : _queue;
    public static int Index => Remote.Active ? Remote.Index : _index;
    public static Song? Current => Remote.Active ? Remote.Song : LocalCurrent;
    public static bool Shuffle => Remote.Active ? Remote.Shuffle : Store.Current.Shuffle;
    public static string Repeat => Remote.Active ? Remote.Repeat : Store.Current.Repeat;
    public static TimeSpan Position => Remote.Active ? Remote.Position : LocalPosition;
    public static TimeSpan Duration => Remote.Active ? Remote.Duration : LocalDuration;
    public static double Volume => Remote.Active ? Remote.Volume : Store.Current.Volume;

    /// <summary>This PC's own player (also while the controls are on the phone).</summary>
    public static PlayState LocalState => _state;
    public static IReadOnlyList<Song> LocalQueue => _queue;
    public static int LocalIndex => _index;
    public static Song? LocalCurrent => _index >= 0 && _index < _queue.Count ? _queue[_index] : null;
    public static TimeSpan LocalPosition => TheFeed.Current is { } t && t.Song == LocalCurrent ? t.Position : _resumeAt;
    /// <summary>
    /// How far behind <see cref="LocalPosition"/> the speakers are: sound handed to Windows but not heard yet (from the device's
    /// own clock; about 0.12 s when it can't say). Listening together on the phone uses it.
    /// </summary>
    public static TimeSpan OutputLag
    {
        get
        {
            try
            {
                if (!Remote.Active && _out is NAudio.Wave.IWavePosition clock && _handed is { } h)
                {
                    var heard = clock.GetPosition() / (double)clock.OutputWaveFormat.AverageBytesPerSecond;
                    var handed = h.Bytes / (double)h.WaveFormat.AverageBytesPerSecond;
                    var lag = handed - heard;
                    if (lag is >= 0 and < 1) return TimeSpan.FromSeconds(lag);
                }
            }
            catch { }
            return Remote.Active ? TimeSpan.Zero : TimeSpan.FromMilliseconds(120);
        }
    }

    private static CountingWaveProvider? _handed;

    public static TimeSpan LocalDuration => TheFeed.Current is { } t && t.Song == LocalCurrent ? t.Duration : TimeSpan.FromSeconds(LocalCurrent?.Seconds ?? 0);

    /// <summary>When the sleep timer stops the music (null = off).</summary>
    public static DateTime? SleepAt { get; private set { field = value; RunClock(); } }
    /// <summary>The sleep timer stops the music when this song ends.</summary>
    public static bool SleepAfterSong { get; private set; }

    public static void Start(Dispatcher ui)
    {
        _ui = ui;
        _leveler = new Leveler(TheFeed);
        _eq = new EqualizerProvider(_leveler);
        _volume = new VolumeSampleProvider(_eq);
        ApplySettings();
        TheFeed.Ended += (finished, joined) => _ui.BeginInvoke(() => Ended(finished, joined));
        Clock.Tick += (_, _) => Tick();
        Store.Changed += () => _ui.BeginInvoke(ApplySettings);
        Restore();
    }

    /// <summary>Volume, equalizer and gapless from the settings.</summary>
    public static void ApplySettings()
    {
        var s = Store.Current;
        if (_volume is not null) _volume.Volume = (float)(Math.Clamp(s.Volume, 0, 1) * Math.Clamp(s.Volume, 0, 1) * _fade);
        _eq?.Set(s.EqOn ? s.Eq : null);
        TheFeed.Gapless = (s.Gapless || s.Crossfade > 0) && !SleepAfterSong;
        TheFeed.Crossfade = s.Crossfade;
        if (_leveler is not null) _leveler.On = s.Level;
        OpenTrack.UseGain = s.Level;
    }

    /// <summary>
    /// Opens the sound device: Windows' default output through WASAPI (shared, so other apps keep sounding), or the older
    /// waveOut if that fails.
    /// </summary>
    private static void EnsureOutput()
    {
        if (_out is not null) return;
        var source = _handed = new CountingWaveProvider(new SampleToWaveProvider(_volume!));
        try
        {
            var wasapi = new NAudio.Wave.WasapiOut(NAudio.CoreAudioApi.AudioClientShareMode.Shared, true, 120);
            wasapi.Init(source);
            _out = wasapi;
        }
        catch (Exception e)
        {
            Log.Write(e, "WASAPI output");
            var wave = new WaveOutEvent { DesiredLatency = 200, NumberOfBuffers = 3 };
            wave.Init(source);
            _out = wave;
        }
        _out.PlaybackStopped += (_, e) =>
        {
            if (e.Exception is null) return;
            // the sound device went away (headphones unplugged, another default picked): open the default one again
            Log.Write(e.Exception, "Sound output");
            _ui.BeginInvoke(() =>
            {
                try { _out?.Dispose(); } catch { }
                _out = null;
                if (_state == PlayState.Playing)
                {
                    try
                    {
                        EnsureOutput();
                        _out!.Play();
                    }
                    catch (Exception again)
                    {
                        Log.Write(again, "Sound output again");
                        _state = PlayState.Paused;
                        Problem?.Invoke("The sound device stopped working: pick another one in Windows' sound settings, then press play.");
                        Changed?.Invoke();
                    }
                }
            });
        };
    }

    // ---------- the queue ----------

    /// <summary>Plays a list from one of its songs (the list becomes the queue; shuffled if shuffle is on).</summary>
    public static void PlayList(IList<Song> songs, int start = 0, bool? shuffle = null)
    {
        if (Remote.Active) { if (songs.Count > 0) Remote.Send(new LinkCommand { Do = "load", Queue = new LinkQueue { Items = songs.Select(LinkSong.Of).ToList(), Index = Math.Clamp(start, 0, songs.Count - 1), Playing = true }, Shuffle = shuffle }); return; }
        if (songs.Count == 0) return;
        if (shuffle is { } sh && sh != Store.Current.Shuffle) Store.Update(s => s.Shuffle = sh);
        start = Math.Clamp(start, 0, songs.Count - 1);
        _queue = [.. songs];
        _unshuffled = null;
        if (Store.Current.Shuffle)
        {
            _unshuffled = [.. _queue];
            var first = _queue[start];
            _queue.RemoveAt(start);
            ShuffleInPlace(_queue);
            _queue.Insert(0, first);
            SpreadAfterFirst(_queue);
            start = shuffle == true && songs.Count > 1 ? 0 : 0;
        }
        PlayAt(start);
    }

    /// <summary>Puts songs right after the one playing.</summary>
    public static void PlayNext(IEnumerable<Song> songs)
    {
        if (Remote.Active) { Remote.Send(new LinkCommand { Do = "add", Items = songs.Select(LinkSong.Of).ToList(), Value = 1 }); return; }
        var list = songs.ToList();
        if (list.Count == 0) return;
        if (LocalCurrent is null) { PlayList(list); return; }
        _queue.InsertRange(_index + 1, list);
        _unshuffled?.AddRange(list);
        QueueChanged();
    }

    /// <summary>Adds songs at the end of the queue.</summary>
    public static void AddToQueue(IEnumerable<Song> songs)
    {
        if (Remote.Active) { Remote.Send(new LinkCommand { Do = "add", Items = songs.Select(LinkSong.Of).ToList(), Value = 0 }); return; }
        var list = songs.ToList();
        if (list.Count == 0) return;
        var wasEmpty = _queue.Count == 0;
        _queue.AddRange(list);
        _unshuffled?.AddRange(list);
        if (wasEmpty) PlayAt(0);
        else QueueChanged();
    }

    public static void RemoveFromQueue(int i)
    {
        if (Remote.Active) { Remote.Send(new LinkCommand { Do = "remove", To = Remote.QueueStart + i }); return; }
        if (i < 0 || i >= _queue.Count) return;
        var playing = i == _index;
        var song = _queue[i];
        _queue.RemoveAt(i);
        _unshuffled?.Remove(song);
        if (i < _index) _index--;
        if (playing)
        {
            if (_queue.Count == 0) { Stop(); _index = -1; QueueChanged(); return; }
            PlayAt(Math.Min(_index, _queue.Count - 1));
            return;
        }
        QueueChanged();
    }

    public static void MoveInQueue(int from, int to)
    {
        if (Remote.Active) { Remote.Send(new LinkCommand { Do = "move", Value = Remote.QueueStart + from, To = Remote.QueueStart + to }); return; }
        if (from < 0 || from >= _queue.Count || to < 0 || to >= _queue.Count || from == to) return;
        var s = _queue[from];
        _queue.RemoveAt(from);
        _queue.Insert(to, s);
        if (_index == from) _index = to;
        else if (from < _index && to >= _index) _index--;
        else if (from > _index && to <= _index) _index++;
        QueueChanged();
    }

    /// <summary>Empties the queue except the song playing.</summary>
    public static void ClearQueue()
    {
        if (Remote.Active) { Remote.Send(new LinkCommand { Do = "clear" }); return; }
        if (LocalCurrent is { } c)
        {
            _queue = [c];
            _index = 0;
        }
        else
        {
            _queue = [];
            _index = -1;
        }
        _unshuffled = null;
        QueueChanged();
    }

    private static void QueueChanged()
    {
        PrepareNext();
        Save();
        Changed?.Invoke();
    }

    /// <summary>Shuffles songs (smarter unless that's turned off in Settings: see <see cref="Shuffler"/>).</summary>
    private static void ShuffleInPlace(List<Song> list)
    {
        if (!Store.Current.SmartShuffle) { Shuffler.Plain(list); return; }
        var now = DateTime.UtcNow;
        var skips = Skips.Counts(now.AddDays(-Shuffler.SkipDays));
        Shuffler.Smart(list, s => Shuffler.Weight(Playlists.IsFavorite(s), Stats.Of(s).LastUtc, now, skips.GetValueOrDefault(s.NameKey)), s => s.Artist);
    }

    /// <summary>After the playing song was put first: its artist doesn't play again straight after it either.</summary>
    private static void SpreadAfterFirst(List<Song> queue)
    {
        if (Store.Current.SmartShuffle) Shuffler.SpreadArtists(queue, s => s.Artist, keepFirst: true);
    }

    public static void ToggleShuffle()
    {
        if (Remote.Active) { Remote.Send(new LinkCommand { Do = "shuffle" }); return; }
        var on = !Store.Current.Shuffle;
        Store.Update(s => s.Shuffle = on);
        var current = LocalCurrent;
        if (on)
        {
            _unshuffled = [.. _queue];
            if (current is not null)
            {
                var rest = _queue.Where((_, i) => i != _index).ToList();
                ShuffleInPlace(rest);
                _queue = [current, .. rest];
                SpreadAfterFirst(_queue);
                _index = 0;
            }
            else ShuffleInPlace(_queue);
        }
        else if (_unshuffled is not null)
        {
            _queue = _unshuffled;
            _unshuffled = null;
            _index = current is null ? -1 : Math.Max(0, _queue.IndexOf(current));
        }
        QueueChanged();
    }

    public static void CycleRepeat()
    {
        if (Remote.Active) { Remote.Send(new LinkCommand { Do = "repeat" }); return; }
        var next = Store.Current.Repeat switch { "off" => "all", "all" => "one", _ => "off" };
        Store.Update(s => s.Repeat = next);
        PrepareNext();
        Changed?.Invoke();
    }

    // ---------- playing ----------

    /// <summary>Plays the queue's song at <paramref name="i"/> from the start (or from <paramref name="from"/>).</summary>
    public static void PlayAt(int i, TimeSpan? from = null)
    {
        if (Remote.Active) { Remote.Send(new LinkCommand { Do = "playAt", To = Remote.QueueStart + i }); return; }
        if (i < 0 || i >= _queue.Count) return;
        _index = i;
        _counted = false;
        _resumeAt = from ?? TimeSpan.Zero;
        var song = _queue[i];
        // (counts for the prepared song too: a song still opening from before that fails must not stop this one)
        var ticket = Interlocked.Increment(ref _opening);
        // the prepared next song is this one: use it
        if (_preparedFor == song.Id && TheFeed.Next is { } ready && ready.Song.Id == song.Id && from is null)
        {
            TheFeed.TakeNext();
            _preparedFor = null;
            Started(ready);
            return;
        }
        _state = PlayState.Loading;
        TheFeed.Play(null);
        Changed?.Invoke();
        Task.Run(async () =>
        {
            try
            {
                var track = await OpenInTime(song);
                if (from is { } at && at > TimeSpan.Zero) track.Seek(at);
                await _ui.InvokeAsync(() =>
                {
                    if (ticket != _opening || LocalCurrent?.Id != song.Id) { track.Dispose(); return; }
                    Started(track);
                });
            }
            catch (Exception e)
            {
                Log.Write($"Couldn't play {song.Id}: {e.Message}");
                await _ui.InvokeAsync(() =>
                {
                    if (ticket != _opening) return;
                    Failed(song, e);
                });
            }
        });
    }

    private static void Started(OpenTrack track)
    {
        _fade = 1;
        ApplySettings();
        _leveler?.Reset();
        TheFeed.Play(track);
        try
        {
            EnsureOutput();
            _out!.Play();
        }
        catch (Exception e)
        {
            // the song is fine: there's nowhere to play it
            Log.Write(e, "Sound output");
            try { _out?.Dispose(); } catch { }
            _out = null;
            _state = PlayState.Paused;
            Problem?.Invoke("Windows has no sound output MusicDeck can use: check the speakers in Windows' sound settings, then press play.");
            Changed?.Invoke();
            return;
        }
        _state = PlayState.Playing;
        _failuresInARow = 0;
        Save();
        Changed?.Invoke();
        PrepareNext();
        ExtendRadio();
    }

    private static int _failuresInARow;

    private static void Failed(Song song, Exception e)
    {
        var why = e switch
        {
            System.Runtime.InteropServices.COMException when !song.IsStream && !File.Exists(song.Id) => "the file isn't on this PC (not synced yet?)",
            System.Runtime.InteropServices.COMException => "Windows can't play this kind of file" + (Path.GetExtension(song.Id) is { Length: > 0 } ext && !song.IsStream ? $" ({ext})" : ""),
            _ => e.Message
        };
        Problem?.Invoke($"Couldn't play {song.Title}: {why}.");
        _state = PlayState.Stopped;
        Changed?.Invoke();
        // go on to the next one, unless everything fails (no internet, say)
        if (++_failuresInARow < 5 && NextIndex(manual: false) is { } n && n != _index) PlayAt(n);
        else _failuresInARow = 0;
    }

    /// <summary>How long a stream may take to start before it's given up and the next song plays.</summary>
    private static readonly TimeSpan OpenLimit = TimeSpan.FromSeconds(25);

    /// <summary>
    /// <see cref="OpenAsync"/>, given up after <see cref="OpenLimit"/>: YouTube now and then refuses a song's pieces, and the
    /// retries (other reader, own downloader, a new address) could leave it loading for minutes. A song that still opens
    /// after that is closed.
    /// </summary>
    private static async Task<OpenTrack> OpenInTime(Song song)
    {
        // on its own task: opening blocks inside Windows' reader before it first waits, and the limit has to be counting
        var opening = Task.Run(() => OpenAsync(song));
        try { return await opening.WaitAsync(OpenLimit); }
        catch (TimeoutException)
        {
            _ = opening.ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result.Dispose(); }, TaskScheduler.Default);
            throw new TimeoutException($"{(song.IsStream ? song.SourceName : "the file")} didn't send it in time");
        }
    }

    /// <summary>Opens a song: a file directly, a stream through its address (asked for again once if the old one expired).</summary>
    private static async Task<OpenTrack> OpenAsync(Song song)
    {
        var track = await OpenSource(song);
        // a file measured before plays at its level from the start
        if (track.Path is { } path) track.Gain = Loudness.GainFor(path);
        // a trimmed song starts and stops where it was trimmed
        if (Trims.For(song) is { } trim)
        {
            track.End = trim.End;
            track.SetSpeed(trim.Speed, trim.KeepPitch);
            if (trim.Start > TimeSpan.Zero) track.Seek(trim.Start);
        }
        return track;
    }

    /// <summary>The speed window's slider: the playing song plays at this speed until it's saved or put back.</summary>
    public static void PreviewSpeed(double speed, bool keepPitch) => TheFeed.Current?.SetSpeed(speed, keepPitch);

    /// <summary>A song's trim changed: the playing one stops at its new end (and skips to its new start if it's before it).</summary>
    public static void TrimChanged(Song song)
    {
        if (TheFeed.Current is not { } track || track.Song.Id != song.Id) return;
        var trim = Trims.For(song);
        track.End = trim?.End;
        track.SetSpeed(trim?.Speed ?? 1, trim?.KeepPitch ?? true);
        if (trim is { Start: var start } && track.Position < start) SeekHere(start);
        Changed?.Invoke();
    }

    private static async Task<OpenTrack> OpenSource(Song song)
    {
        if (!song.IsStream) return OpenTrack.Open(song, song.Id);
        // saved already: the file (no internet needed)
        if (Downloads.FileFor(song) is { } saved && File.Exists(saved))
        {
            try { return OpenTrack.Open(song, saved); }
            catch (Exception e) { Log.Write($"Couldn't open the saved {song.Title} ({e.Message}); streaming it"); }
        }
        // a Spotify song plays from its match (your own copy, or the song on YouTube/SoundCloud)
        var source = song;
        if (song.Id.StartsWith(Streaming.SpotifyPrefix, StringComparison.Ordinal))
        {
            source = await Spotify.Match(song);
            if (!source.IsStream) return OpenTrack.Open(song, source.Id);
            if (Downloads.FileFor(source) is { } savedMatch && File.Exists(savedMatch)) return OpenTrack.Open(song, savedMatch);
            // a match that doesn't play is forgotten (matched again next time), like the phone does
            try { return await OpenStream(song, source); }
            catch (Exception e) when (e is not OutOfMemoryException) { Spotify.ForgetMatch(song.Id); throw; }
        }
        return await OpenStream(song, source);
    }

    private static async Task<OpenTrack> OpenStream(Song song, Song source)
    {
        var streamId = source.StreamId;
        var url = await Streaming.AudioUrl(streamId);
        // SoundCloud sends songs in pieces: fetched whole (a few MB), then played from memory
        if (Hls.IsHls(url))
        {
            try { return OpenTrack.OpenBytes(song, await Hls.Fetch(url)); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Log.Write($"Couldn't get {song.Title} from {source.SourceName} ({e.Message}); asking for a new address");
                Streaming.Forget(streamId);
                return OpenTrack.OpenBytes(song, await Hls.Fetch(await Streaming.AudioUrl(streamId)));
            }
        }
        // Windows' web reader first (it buffers by itself); it refuses some of YouTube's addresses ("access denied",
        // and not every time), so then the app's own downloader, and last a new address from YouTube
        try { return OpenTrack.Open(song, url); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Write($"Windows couldn't open {song.Title} ({e.Message}); downloading it instead");
        }
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try { return OpenTrack.OpenDownloaded(song, url); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // Windows' decoder now and then gives up opening a stream that's fine ("catastrophic failure"): once more
                Log.Write($"Couldn't download {song.Title} ({e.Message}); {(attempt == 0 ? "trying again" : "asking YouTube for a new address")}");
            }
        }
        Streaming.Forget(streamId);
        return OpenTrack.OpenDownloaded(song, await Streaming.AudioUrl(streamId));
    }

    /// <summary>Opens the next song ahead of time, so it can follow without a gap.</summary>
    private static void PrepareNext(bool again = false)
    {
        var n = NextIndex(manual: false);
        var song = n is { } i ? _queue[i] : null;
        if (song is null || _state is PlayState.Stopped || LocalCurrent is null)
        {
            _preparedFor = null;
            TheFeed.SetNext(null);
            return;
        }
        if (_preparedFor == song.Id && TheFeed.Next?.Song.Id == song.Id) return;
        _preparedFor = song.Id;
        TheFeed.SetNext(null);
        var current = LocalCurrent;
        Task.Run(async () =>
        {
            try
            {
                var track = await OpenAsync(song);
                await _ui.InvokeAsync(() =>
                {
                    if (_preparedFor == song.Id && LocalCurrent == current) TheFeed.SetNext(track);
                    else track.Dispose();
                });
            }
            catch (Exception e)
            {
                Log.Write($"Couldn't get {song.Title} ready{(again ? " (second try)" : "")}: {e.Message}");
                await _ui.InvokeAsync(() => { if (_preparedFor == song.Id) _preparedFor = null; });
                // YouTube sometimes refuses one request: try once more a little later (if it's still the next song)
                if (!again)
                {
                    await Task.Delay(TimeSpan.FromSeconds(20));
                    await _ui.InvokeAsync(() =>
                    {
                        if (LocalCurrent == current && _preparedFor is null && NextIndex(manual: false) is { } k && _queue[k].Id == song.Id) PrepareNext(again: true);
                    });
                }
            }
        });
    }

    /// <summary>Which song comes next (repeat one/all count when the song ends by itself; Next always moves on).</summary>
    private static int? NextIndex(bool manual)
    {
        if (_queue.Count == 0) return null;
        var repeat = Store.Current.Repeat;
        if (!manual && repeat == "one" && _index >= 0) return _index;
        if (_index + 1 < _queue.Count) return _index + 1;
        return repeat is "all" or "one" ? 0 : null;
    }

    /// <summary>A song finished. With a song joined on (gapless) the queue just moves along; otherwise the next one starts.</summary>
    private static void Ended(OpenTrack finished, OpenTrack? joined)
    {
        _failuresInARow = 0;
        CountPlay(finished.Song, finished.Duration, force: true);
        finished.Dispose();
        if (joined is not null)
        {
            var n = NextIndex(manual: false);
            if (n is { } i && _queue[i].Id == joined.Song.Id) _index = i;
            else
            {
                var found = _queue.FindIndex(s => s.Id == joined.Song.Id);
                if (found >= 0) _index = found;
            }
            _counted = false;
            _preparedFor = null;
            _leveler?.Reset();
            Save();
            Changed?.Invoke();
            PrepareNext();
            ExtendRadio();
            return;
        }
        if (SleepAfterSong)
        {
            CancelSleep();
            Stop(keepPlace: false);
            if (NextIndex(false) is { } after) { _index = after; Save(); Changed?.Invoke(); }
            return;
        }
        if (NextIndex(manual: false) is { } next) PlayAt(next);
        else if (Store.Current.Radio && LocalCurrent is not null && (_radioBusy || ExtendRadio(playWhenReady: true)))
        {
            // radio: more songs are on their way and play when they come
            _radioPlay = true;
            _state = PlayState.Loading;
            Changed?.Invoke();
        }
        else
        {
            // the end of the queue: back to its start, not playing
            Stop(keepPlace: false);
            _index = _queue.Count > 0 ? 0 : -1;
            Save();
            Changed?.Invoke();
        }
    }

    /// <summary>Anything about the phone's music changed (see <see cref="Remote"/>).</summary>
    internal static void Notify() => Changed?.Invoke();

    /// <summary>This PC's queue, song and second, to carry on on the phone.</summary>
    public static LinkQueue ToLink() => new()
    {
        Items = _queue.Select(LinkSong.Of).ToList(),
        Index = Math.Max(0, _index),
        Position = LocalPosition.TotalSeconds,
        Playing = _state is PlayState.Playing or PlayState.Loading
    };

    /// <summary>Pauses this PC's own player (the music went to the phone).</summary>
    public static void PauseHere()
    {
        if (_state == PlayState.Loading) Stop();
        else if (_state == PlayState.Playing) { _out?.Pause(); _state = PlayState.Paused; Save(); Changed?.Invoke(); }
    }

    /// <summary>A queue from the phone: songs found here are played from where the phone was. Returns how many were found.</summary>
    public static int Load(LinkQueue q)
    {
        var byKey = Library.ByName();
        var songs = new List<Song>();
        var index = 0;
        for (var i = 0; i < q.Items.Count; i++)
        {
            var s = q.Items[i].Resolve(byKey);
            if (s is null || (s.IsStream && !Streaming.Ready)) continue;
            if (i <= q.Index) index = songs.Count;
            songs.Add(s);
        }
        if (songs.Count == 0) return 0;
        var sameSong = q.Index < q.Items.Count && q.Items[q.Index].Resolve(byKey)?.Id == songs[index].Id;
        _queue = songs;
        _unshuffled = null;
        _radioSeed = null;
        var at = sameSong ? TimeSpan.FromSeconds(Math.Max(0, q.Position)) : TimeSpan.Zero;
        if (q.Playing) PlayAt(index, at > TimeSpan.Zero ? at : null);
        else
        {
            Stop(keepPlace: false);
            _index = index;
            _resumeAt = at;
            Save();
            Changed?.Invoke();
        }
        return songs.Count;
    }

    // ---------- radio ----------

    private static bool _radioBusy, _radioPlay;
    private static string? _radioSeed;

    /// <summary>
    /// The last song in the queue is playing and radio is on: songs like it are added (once per song). Returns whether
    /// it started looking.
    /// </summary>
    private static bool ExtendRadio(bool playWhenReady = false, bool force = false)
    {
        if ((!Store.Current.Radio && !force) || Store.Current.Repeat != "off" || _radioBusy) return false;
        if (LocalCurrent is not { } seed || _index < _queue.Count - 1) return false;
        if (_radioSeed == seed.Id && !playWhenReady) return false;
        _radioSeed = seed.Id;
        _radioBusy = true;
        _radioPlay = playWhenReady;
        var skip = _queue.TakeLast(200).Select(s => s.NameKey).ToList();
        Task.Run(async () =>
        {
            var more = await Radio.Similar(seed, skip);
            await _ui.InvokeAsync(() =>
            {
                _radioBusy = false;
                var play = _radioPlay;
                _radioPlay = false;
                if (more.Count == 0)
                {
                    if (play) { Stop(keepPlace: false); Changed?.Invoke(); }
                    return;
                }
                _queue.AddRange(more);
                _unshuffled?.AddRange(more);
                if (play && LocalCurrent?.Id == seed.Id) PlayAt(_index + 1);
                else QueueChanged();
            });
        });
        return true;
    }

    /// <summary>A queue of this song and songs like it.</summary>
    public static void StartRadio(Song seed)
    {
        if (Remote.Active) { Remote.Send(new LinkCommand { Do = "radio", Items = [LinkSong.Of(seed)] }); return; }
        if (Store.Current.Shuffle) Store.Update(s => s.Shuffle = false);
        _queue = [seed];
        _unshuffled = null;
        _radioSeed = null;
        PlayAt(0);
        // asked for: fill the queue even with the setting off
        ExtendRadio(force: true);
    }

    public static void Toggle()
    {
        if (Remote.Active) { Remote.Send(new LinkCommand { Do = State is PlayState.Playing or PlayState.Loading ? "pause" : "play" }); return; }
        switch (_state)
        {
            case PlayState.Playing: Pause(); break;
            case PlayState.Paused: Resume(); break;
            case PlayState.Stopped:
                if (LocalCurrent is not null) PlayAt(_index, _resumeAt > TimeSpan.Zero ? _resumeAt : null);
                else if (_queue.Count > 0) PlayAt(0);
                else if (Library.All().OrderBy(s => s.Artist).ThenBy(s => s.Album).ThenBy(s => s.TrackNo).ToList() is { Count: > 0 } all) PlayList(all);
                break;
        }
    }

    public static void Pause()
    {
        if (Remote.Active) { Remote.Send(new LinkCommand { Do = "pause" }); return; }
        if (_state != PlayState.Playing) return;
        _out?.Pause();
        _state = PlayState.Paused;
        Save();
        Changed?.Invoke();
    }

    public static void Resume()
    {
        if (Remote.Active) { Remote.Send(new LinkCommand { Do = "play" }); return; }
        if (_state != PlayState.Paused) return;
        _fade = 1;
        ApplySettings();
        try
        {
            EnsureOutput();
            _out!.Play();
        }
        catch (Exception e)
        {
            Log.Write(e, "Sound output");
            try { _out?.Dispose(); } catch { }
            _out = null;
            Problem?.Invoke("Windows has no sound output MusicDeck can use: check the speakers in Windows' sound settings, then press play.");
            return;
        }
        _state = PlayState.Playing;
        Changed?.Invoke();
    }

    public static void Stop(bool keepPlace = true)
    {
        _resumeAt = keepPlace ? LocalPosition : TimeSpan.Zero;
        Interlocked.Increment(ref _opening);
        _out?.Stop();
        _handed?.Reset();   // stopping empties Windows' buffer and starts its clock again
        TheFeed.Play(null);
        TheFeed.SetNext(null);
        _preparedFor = null;
        _state = PlayState.Stopped;
        Save();
        Changed?.Invoke();
    }

    public static void Next()
    {
        if (Remote.Active) { Remote.Send(new LinkCommand { Do = "next" }); return; }
        // skipped before it counted as played: remembered (Statistics, smart shuffle)
        if (LocalCurrent is { } skipped && !_counted && _state is PlayState.Playing or PlayState.Paused && TheFeed.Current?.Song == skipped) Skips.Add(skipped);
        if (NextIndex(manual: true) is { } n) PlayAt(n);
        else if (_queue.Count > 0) { Stop(keepPlace: false); _index = 0; Changed?.Invoke(); }
    }

    /// <summary>Back to the start of the song; a second press (within 3 s of its start) goes to the one before.</summary>
    public static void Previous()
    {
        if (Remote.Active) { Remote.Send(new LinkCommand { Do = "previous" }); return; }
        if (LocalCurrent is null) return;
        if (LocalPosition > TimeSpan.FromSeconds(3) || _queue.Count == 1) { Seek(TimeSpan.Zero); return; }
        var prev = _index > 0 ? _index - 1 : Store.Current.Repeat == "all" ? _queue.Count - 1 : 0;
        PlayAt(prev);
    }

    public static void Seek(TimeSpan to)
    {
        if (Remote.Active) { Remote.Send(new LinkCommand { Do = "seek", Value = Math.Max(0, to.TotalSeconds) }); return; }
        SeekHere(to);
    }

    private static void SeekHere(TimeSpan to)
    {
        if (TheFeed.Current is { } t && t.Song == LocalCurrent)
        {
            t.Seek(to);
            Changed?.Invoke();
        }
        else if (LocalCurrent is not null)
        {
            _resumeAt = to;
            Changed?.Invoke();
        }
    }

    public static void SetVolume(double v)
    {
        if (Remote.Active) { Remote.Send(new LinkCommand { Do = "volume", Value = Math.Clamp(v, 0, 1) }); return; }
        Store.Update(s => s.Volume = Math.Clamp(v, 0, 1));
    }

    // ---------- sleep timer ----------

    private static TimeSpan _sleepFade = TimeSpan.FromSeconds(10);

    /// <summary>Stops the music after [span]; the last [fade] (10 s unless given) fades out.</summary>
    public static void SleepIn(TimeSpan span, TimeSpan? fade = null)
    {
        if (Remote.Active) { Remote.Send(new LinkCommand { Do = "sleep", Value = Math.Max(1, Math.Round(span.TotalMinutes)), To = (int)(fade ?? TimeSpan.FromSeconds(10)).TotalSeconds }); return; }
        _sleepFade = fade ?? TimeSpan.FromSeconds(10);
        SleepAt = DateTime.UtcNow + span;
        SleepAfterSong = false;
        ApplySettings();
        Changed?.Invoke();
    }

    public static void SleepAtEndOfSong()
    {
        if (Remote.Active) { Remote.Send(new LinkCommand { Do = "sleep", Value = -1 }); return; }
        SleepAt = null;
        SleepAfterSong = true;
        ApplySettings();
        TheFeed.SetNext(null);
        _preparedFor = null;
        Changed?.Invoke();
    }

    public static void CancelSleep()
    {
        if (Remote.Active) { Remote.Send(new LinkCommand { Do = "sleep", Value = 0 }); return; }
        var wasAfterSong = SleepAfterSong;
        SleepAt = null;
        SleepAfterSong = false;
        _fade = 1;
        ApplySettings();
        if (wasAfterSong) PrepareNext();
        Changed?.Invoke();
    }

    private static void Tick()
    {
        if (SleepAt is { } at)
        {
            var left = at - DateTime.UtcNow;
            if (left <= TimeSpan.Zero)
            {
                SleepAt = null;
                Pause();
                _fade = 1;
                ApplySettings();
                Changed?.Invoke();
            }
            else if (left < _sleepFade && _state == PlayState.Playing)
            {
                // the last seconds fade out (a long fade falls faster at first, like hearing does)
                var f = left / _sleepFade;
                _fade = _sleepFade > TimeSpan.FromSeconds(10) ? f * f : f;
                ApplySettings();
            }
        }
        if (_state == PlayState.Playing && LocalCurrent is { } song) CountPlay(song, LocalDuration, force: false);
    }

    /// <summary>A song counts as played after half of it, or 30 seconds (once per play).</summary>
    private static void CountPlay(Song song, TimeSpan duration, bool force)
    {
        if (_counted && !force) return;
        if (force)
        {
            if (!_counted && song == LocalCurrent) { Stats.Played(song); History.Add(song); }
            return;
        }
        var need = duration > TimeSpan.Zero ? TimeSpan.FromSeconds(Math.Min(30, duration.TotalSeconds / 2)) : TimeSpan.FromSeconds(30);
        if (LocalPosition >= need)
        {
            _counted = true;
            Stats.Played(song);
            History.Add(song);
        }
    }

    // ---------- keeping the queue between starts ----------

    private static DateTime _lastSave;

    private static void Save()
    {
        _lastSave = DateTime.UtcNow;
        var (items, index, pos) = Place();
        Store.Update(s =>
        {
            s.Queue = items;
            s.QueueIndex = index;
            s.PositionSeconds = pos;
        });
    }

    /// <summary>What a restart needs: the queue, the song and the place in it.</summary>
    private static (List<string> Items, int Index, double Position) Place() => ([.. _queue.Select(Encode)], _index, LocalPosition.TotalSeconds);

    /// <summary>Saves where we are in the song now and then (so a restart picks up there); paused, there's nothing new to save.</summary>
    public static void SavePosition()
    {
        if (LocalCurrent is null || DateTime.UtcNow - _lastSave < TimeSpan.FromSeconds(15)) return;
        var (items, index, pos) = Place();
        var saved = Store.Current;
        if (pos == saved.PositionSeconds && index == saved.QueueIndex && items.SequenceEqual(saved.Queue)) { _lastSave = DateTime.UtcNow; return; }
        Save();
    }

    private static string Encode(Song s) => s.IsStream ? string.Join('\t', s.Id, s.Artist, s.Title, ((int)s.Seconds).ToString()) : s.Id;

    private static Song? Decode(string item)
    {
        var parts = item.Split('\t');
        if (Streaming.IsStreamId(parts[0]))
            return new Song { Id = parts[0], Artist = parts.ElementAtOrDefault(1) ?? "", Title = parts.ElementAtOrDefault(2) ?? parts[0], Seconds = double.TryParse(parts.ElementAtOrDefault(3), out var sec) ? sec : 0 };
        return Library.Get(item) ?? (File.Exists(item) ? Library.Read(item) : null);
    }

    private static void Restore()
    {
        var s = Store.Current;
        var all = s.Queue.Select(q => (Item: q, Song: Decode(q))).ToList();
        _queue = [.. all.Where(x => x.Song is not null).Select(x => x.Song!)];
        // songs gone since: the index moves with what's left before it
        var index = s.QueueIndex - all.Take(Math.Max(0, s.QueueIndex)).Count(x => x.Song is null);
        _index = _queue.Count == 0 ? -1 : Math.Clamp(index, 0, _queue.Count - 1);
        _resumeAt = TimeSpan.FromSeconds(Math.Max(0, s.PositionSeconds));
        Changed?.Invoke();
    }

    public static void Shutdown()
    {
        Save();
        try { _out?.Stop(); } catch { }
        _out?.Dispose();
        TheFeed.Play(null);
        TheFeed.SetNext(null);
    }
}

/// <summary>Passes sound through, counting the bytes the sound device took (for <see cref="Player.OutputLag"/>).</summary>
internal sealed class CountingWaveProvider(NAudio.Wave.IWaveProvider source) : NAudio.Wave.IWaveProvider
{
    private long _bytes;
    public long Bytes => Interlocked.Read(ref _bytes);
    public NAudio.Wave.WaveFormat WaveFormat => source.WaveFormat;

    public void Reset() => Interlocked.Exchange(ref _bytes, 0);

    public int Read(byte[] buffer, int offset, int count)
    {
        var n = source.Read(buffer, offset, count);
        Interlocked.Add(ref _bytes, n);
        return n;
    }
}
