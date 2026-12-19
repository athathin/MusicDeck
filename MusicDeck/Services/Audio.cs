using NAudio.Dsp;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace MusicDeck.Services;

/// <summary>Ten bands, presets, and the filters that do it (one peaking filter per band and channel).</summary>
internal static class Equalizer
{
    public static readonly double[] Bands = [31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];
    public static string BandName(int i) => Bands[i] >= 1000 ? $"{Bands[i] / 1000:0.#}k" : $"{Bands[i]:0}";
    public const double MaxDb = 12;

    public static readonly Dictionary<string, double[]> Presets = new()
    {
        ["Flat"] = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
        ["Bass boost"] = [6, 5, 4, 2, 0, 0, 0, 0, 0, 0],
        ["Bass reducer"] = [-6, -5, -4, -2, 0, 0, 0, 0, 0, 0],
        ["Treble boost"] = [0, 0, 0, 0, 0, 1, 2, 4, 5, 6],
        ["Vocal"] = [-2, -2, -1, 1, 3, 4, 3, 1, 0, -1],
        ["Rock"] = [4, 3, 2, 0, -1, -1, 1, 2, 3, 4],
        ["Pop"] = [-1, 1, 3, 4, 3, 0, -1, -1, 1, 1],
        ["Electronic"] = [5, 4, 1, 0, -2, 1, 0, 1, 4, 5],
        ["Hip-hop"] = [5, 4, 1, 2, -1, -1, 1, -1, 2, 3],
        ["Jazz"] = [3, 2, 1, 2, -1, -1, 0, 1, 2, 3],
        ["Classical"] = [4, 3, 2, 1, -1, -1, 0, 2, 3, 4],
        ["Acoustic"] = [4, 4, 3, 1, 2, 2, 3, 3, 2, 1],
        ["Laptop speakers"] = [-4, -2, 0, 2, 3, 3, 3, 2, 1, 0],
        ["Headphones"] = [3, 2, 0, -1, -1, 0, 1, 2, 3, 3],
        ["Late night (quiet)"] = [-3, -2, 0, 1, 2, 2, 1, 0, -2, -3],
    };
}

/// <summary>The equalizer as a step in the sound's path; changes take effect at once.</summary>
internal sealed class EqualizerProvider(ISampleProvider source) : ISampleProvider
{
    private readonly object _gate = new();
    private BiQuadFilter[,]? _filters;
    private float _preamp = 1f;

    public WaveFormat WaveFormat => source.WaveFormat;

    /// <summary>Sets the bands (dB); null or all zero turns it off.</summary>
    public void Set(double[]? gains)
    {
        lock (_gate)
        {
            if (gains is null || gains.All(g => Math.Abs(g) < 0.05))
            {
                _filters = null;
                _preamp = 1f;
                return;
            }
            var ch = WaveFormat.Channels;
            var rate = WaveFormat.SampleRate;
            var f = new BiQuadFilter[ch, Equalizer.Bands.Length];
            for (var c = 0; c < ch; c++)
                for (var b = 0; b < Equalizer.Bands.Length; b++)
                    f[c, b] = BiQuadFilter.PeakingEQ(rate, (float)Math.Min(Equalizer.Bands[b], rate * 0.45), 1.1f, (float)gains[b]);
            _filters = f;
            // boosts would clip loud songs: lower the whole sound by the biggest boost's worth (part of it)
            var boost = Math.Max(0, gains.Max());
            _preamp = (float)Math.Pow(10, -boost * 0.6 / 20);
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        var n = source.Read(buffer, offset, count);
        lock (_gate)
        {
            if (_filters is null) return n;
            var ch = WaveFormat.Channels;
            var bands = _filters.GetLength(1);
            for (var i = 0; i < n; i++)
            {
                var c = i % ch;
                var x = buffer[offset + i] * _preamp;
                for (var b = 0; b < bands; b++) x = _filters[c, b].Transform(x);
                buffer[offset + i] = x > 1f ? 1f : x < -1f ? -1f : x;
            }
        }
        return n;
    }
}

/// <summary>One song opened for playing: Media Foundation decodes it (a file, or a stream's address), turned into the player's format.</summary>
internal sealed class OpenTrack : IDisposable
{
    public const int Rate = 48000;
    public static readonly WaveFormat Format = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);

    public Song Song { get; }
    private readonly WaveStream _reader;
    private readonly IDisposable? _source;
    private ISampleProvider _samples, _played;
    private readonly object _gate = new();
    private double _framesOut;   // the song's own frames played (more than handed on when it plays faster)
    private TimeSpan _start;
    private double _speed = 1;
    private bool _keepPitch = true;

    private OpenTrack(Song song, WaveStream reader, IDisposable? source = null)
    {
        Song = song;
        _reader = reader;
        _source = source;
        _samples = _played = Convert(reader);
    }

    /// <summary>Opens a file or an address (blocks while Media Foundation reads its start: call it off the UI thread).</summary>
    public static OpenTrack Open(Song song, string source)
    {
        var file = !source.Contains("://");
        // .opus: Windows can't decode Ogg Opus, MusicDeck does it itself (OpusFileReader)
        WaveStream reader = file && OpusFileReader.Is(source)
            ? new OpusFileReader(source)
            : new ExactFileReader(source, new MediaFoundationReader.MediaFoundationReaderSettings { RequestFloatOutput = true, SingleReaderObject = false });
        return new OpenTrack(song, reader) { Path = file ? source : null };
    }

    /// <summary>The file it plays (null for streams).</summary>
    public string? Path { get; private init; }

    /// <summary>Opens a stream's address with the app's own downloader (Windows' web reader sometimes refuses YouTube's addresses).</summary>
    public static OpenTrack OpenDownloaded(Song song, string url)
    {
        var stream = new HttpRangeStream(url);
        try
        {
            var reader = new ExactStreamReader(stream, new MediaFoundationReader.MediaFoundationReaderSettings { RequestFloatOutput = true, SingleReaderObject = false });
            return new OpenTrack(song, reader, stream);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>Opens a whole song held in memory (SoundCloud's pieces joined).</summary>
    public static OpenTrack OpenBytes(Song song, byte[] bytes)
    {
        var stream = new System.IO.MemoryStream(bytes, writable: false);
        try
        {
            var reader = new ExactStreamReader(stream, new MediaFoundationReader.MediaFoundationReaderSettings { RequestFloatOutput = true, SingleReaderObject = false });
            return new OpenTrack(song, reader, stream);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static ISampleProvider Convert(WaveStream reader)
    {
        ISampleProvider s = reader.ToSampleProvider();
        if (s.WaveFormat.Channels == 1) s = new MonoToStereoSampleProvider(s);
        else if (s.WaveFormat.Channels > 2) s = new FirstTwoChannels(s);
        if (s.WaveFormat.SampleRate != Rate) s = new WdlResamplingSampleProvider(s, Rate);
        return s;
    }

    public TimeSpan Duration
    {
        get
        {
            try { return _reader.TotalTime > TimeSpan.Zero ? _reader.TotalTime : TimeSpan.FromSeconds(Song.Seconds); }
            catch { return TimeSpan.FromSeconds(Song.Seconds); }
        }
    }

    /// <summary>Where playing is, counted from what was handed to the speakers.</summary>
    public TimeSpan Position
    {
        get { lock (_gate) return _start + TimeSpan.FromSeconds(_framesOut / Rate); }
    }

    public void Seek(TimeSpan to)
    {
        lock (_gate)
        {
            if (to < TimeSpan.Zero) to = TimeSpan.Zero;
            var d = Duration;
            if (d > TimeSpan.Zero && to > d) to = d - TimeSpan.FromMilliseconds(200);
            _reader.CurrentTime = to;
            // the resampler holds a little sound from before: a new one starts clean
            _samples = Convert(_reader);
            _played = Math.Abs(_speed - 1) > 0.001 ? new TempoProvider(_samples, _speed, _keepPitch) : _samples;
            _start = to;
            _framesOut = 0;
            _exactTo = to;
        }
    }

    // where the last seek asked to be: the sound is skipped up to it on the next read (on the playing thread, where the
    // decoder is used), since Media Foundation can start up to seconds before it
    private TimeSpan? _exactTo;

    private void SkipToExact(TimeSpan to)
    {
        if (_reader is not IExactSeek exact) return;
        var at = _reader.CurrentTime;
        _ = _reader.Read([], 0, 0);   // the decoder NAudio reads with exists (it makes its own on the first read)
        var found = exact.Landing(at);
        _reader.CurrentTime = at;   // asking moved the decoder: NAudio seeks there again on its next read
        if (found is not { } landing) return;
        var gap = to - landing;
        if (gap <= TimeSpan.FromMilliseconds(5) || gap > TimeSpan.FromSeconds(30)) return;
        var left = (long)(gap.TotalSeconds * Rate) * 2;
        var skip = new float[Math.Min(left, 8192)];   // (small: a buffer of a second went on the large object heap at every seek)
        while (left > 0)
        {
            var n = _samples.Read(skip, 0, (int)Math.Min(left, skip.Length));
            if (n <= 0) break;
            left -= n;
        }
    }

    public double Speed { get { lock (_gate) return _speed; } }

    /// <summary>Plays faster or slower from here on (<see cref="Trims"/>): 1 is as it is.</summary>
    public void SetSpeed(double speed, bool keepPitch)
    {
        lock (_gate)
        {
            if (Math.Abs(speed - _speed) < 0.001 && (keepPitch == _keepPitch || Math.Abs(speed - 1) < 0.001)) return;
            (_speed, _keepPitch) = (speed, keepPitch);
            if (_framesOut == 0 && _start == TimeSpan.Zero && _reader.CurrentTime == TimeSpan.Zero)
                _played = Math.Abs(_speed - 1) > 0.001 ? new TempoProvider(_samples, _speed, _keepPitch) : _samples;
            else Seek(Position);
        }
    }

    /// <summary>Where a trimmed song stops (<see cref="Trims"/>), or null: its end.</summary>
    public TimeSpan? End
    {
        get { lock (_gate) return _end; }
        set { lock (_gate) _end = value; }
    }
    private TimeSpan? _end;

    /// <summary>Where it stops playing: the trim's end, else the song's.</summary>
    public TimeSpan Stop => End is { } e && (Duration <= TimeSpan.Zero || e < Duration) ? e : Duration;

    /// <summary>The song's measured levelling gain (<see cref="Loudness"/>), or null: then the live levelling follows it.</summary>
    public float? Gain { get; set; }

    /// <summary>Measured gains are used (volume levelling is on).</summary>
    public static volatile bool UseGain = true;

    public bool Measured => Gain is not null && UseGain;

    public int Read(float[] buffer, int offset, int count)
    {
        lock (_gate)
        {
            if (End is { } end)
            {
                // a trimmed song ends at its trim: nothing past it is handed on
                var left = (long)((end - Position).TotalSeconds * Rate / _speed) * 2;
                if (left <= 0) return 0;
                if (left < count) count = (int)left;
            }
            if (_exactTo is { } exactTo)
            {
                _exactTo = null;
                SkipToExact(exactTo);
            }
            var n = _played.Read(buffer, offset, count);
            _framesOut += n / 2 * _speed;
            if (Gain is { } g && UseGain && g != 1f)
                for (var i = 0; i < n; i++) buffer[offset + i] *= g;
            return n;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            try { _reader.Dispose(); } catch { }
            try { _source?.Dispose(); } catch { }
        }
    }

    private sealed class FirstTwoChannels(ISampleProvider source) : ISampleProvider
    {
        private float[] _buf = [];
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);

        public int Read(float[] buffer, int offset, int count)
        {
            var ch = source.WaveFormat.Channels;
            var frames = count / 2;
            if (_buf.Length < frames * ch) _buf = new float[frames * ch];
            var n = source.Read(_buf, 0, frames * ch) / ch;
            for (var i = 0; i < n; i++)
            {
                buffer[offset + i * 2] = _buf[i * ch];
                buffer[offset + i * 2 + 1] = _buf[i * ch + 1];
            }
            return n * 2;
        }
    }
}

/// <summary>
/// What the speakers play: the current song, then, the moment it ends, the next one already opened (no gap between songs).
/// Silence when there's nothing, so the sound device stays open.
/// </summary>
internal sealed class Feed : ISampleProvider
{
    private readonly object _gate = new();
    private OpenTrack? _current, _next;
    private bool _endedSignalled;

    public WaveFormat WaveFormat => OpenTrack.Format;

    /// <summary>The song ended. <c>next</c> is the song that took over without a gap, or null (nothing was ready: the player decides).</summary>
    public event Action<OpenTrack, OpenTrack?>? Ended;

    /// <summary>Joins the next song on without a gap (off: the player starts it after the end, with the usual short pause).</summary>
    public bool Gapless { get; set; } = true;

    /// <summary>Seconds the end of a song and the start of the next play together (0: off). Not between an album's tracks in order.</summary>
    public double Crossfade { get; set; }

    private long _xfadeTotal, _xfadeDone = -1;
    private float[] _mix = [];

    /// <summary>The next song follows the current one on its album (crossfading would spoil a live album or a DJ mix).</summary>
    private static bool SameAlbumInOrder(Song a, Song b) =>
        a.Album.Length > 0 && a.Album == b.Album && a.ArtistOrUnknown == b.ArtistOrUnknown && b.TrackNo == a.TrackNo + 1;

    public OpenTrack? Current { get { lock (_gate) return _current; } }
    public OpenTrack? Next { get { lock (_gate) return _next; } }

    /// <summary>Starts a song now; the one playing (and any prepared next) are closed.</summary>
    public void Play(OpenTrack? track)
    {
        OpenTrack? oldCurrent, oldNext;
        lock (_gate)
        {
            oldCurrent = _current;
            oldNext = _next;
            _current = track;
            _next = null;
            _endedSignalled = false;
            _xfadeDone = -1;
        }
        oldCurrent?.Dispose();
        if (!ReferenceEquals(oldNext, track)) oldNext?.Dispose();
    }

    /// <summary>The song to join on when this one ends (replaces one prepared before).</summary>
    public void SetNext(OpenTrack? track)
    {
        OpenTrack? old;
        lock (_gate)
        {
            old = _next;
            _next = track;
            _xfadeDone = -1;
        }
        if (!ReferenceEquals(old, track)) old?.Dispose();
    }

    /// <summary>Takes the prepared next song out (the player starts it itself).</summary>
    public OpenTrack? TakeNext()
    {
        lock (_gate)
        {
            var n = _next;
            _next = null;
            return n;
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        OpenTrack? finished = null, joined = null;
        var filled = 0;
        lock (_gate)
        {
            while (filled < count)
            {
                if (_current is null) break;
                // crossfading: the last seconds of this song with the start of the next
                if (_next is not null && Crossfade > 0 && Gapless && !SameAlbumInOrder(_current.Song, _next.Song))
                {
                    if (_xfadeDone < 0)
                    {
                        var left = _current.Stop - _current.Position;
                        if (_current.Stop > TimeSpan.FromSeconds(Crossfade * 3) && left <= TimeSpan.FromSeconds(Crossfade))
                        {
                            _xfadeTotal = Math.Max(1, (long)(left.TotalSeconds * OpenTrack.Rate));
                            _xfadeDone = 0;
                        }
                    }
                    if (_xfadeDone >= 0)
                    {
                        var frames = (int)Math.Min((count - filled) / 2, Math.Max(1, _xfadeTotal - _xfadeDone));
                        var a = 0;
                        try { a = _current.Read(buffer, offset + filled, frames * 2); } catch (Exception e) { Log.Write(e, "Playing " + _current.Song.Title); }
                        if (a < frames * 2) Array.Clear(buffer, offset + filled + a, frames * 2 - a);
                        if (_mix.Length < frames * 2) _mix = new float[frames * 2];
                        var b = 0;
                        try { b = _next.Read(_mix, 0, frames * 2); } catch (Exception e) { Log.Write(e, "Playing " + _next.Song.Title); }
                        if (b < frames * 2) Array.Clear(_mix, b, frames * 2 - b);
                        for (var i = 0; i < frames; i++)
                        {
                            // equal power: the sum stays as loud as either song alone
                            var t = Math.Min(1.0, (double)(_xfadeDone + i) / _xfadeTotal);
                            var gOut = (float)Math.Cos(t * Math.PI / 2);
                            var gIn = (float)Math.Sin(t * Math.PI / 2);
                            buffer[offset + filled + i * 2] = buffer[offset + filled + i * 2] * gOut + _mix[i * 2] * gIn;
                            buffer[offset + filled + i * 2 + 1] = buffer[offset + filled + i * 2 + 1] * gOut + _mix[i * 2 + 1] * gIn;
                        }
                        filled += frames * 2;
                        _xfadeDone += frames;
                        if (_xfadeDone >= _xfadeTotal || a == 0)
                        {
                            // the next song has taken over
                            finished = _current;
                            joined = _next;
                            _current = _next;
                            _next = null;
                            _xfadeDone = -1;
                            _endedSignalled = false;
                        }
                        continue;
                    }
                }
                var n = 0;
                try { n = _current.Read(buffer, offset + filled, count - filled); }
                catch (Exception e)
                {
                    Log.Write(e, "Playing " + _current.Song.Title);
                    n = 0;
                }
                filled += n;
                if (n > 0) continue;
                // the song is over
                if (Gapless && _next is not null)
                {
                    finished = _current;
                    joined = _next;
                    _current = _next;
                    _next = null;
                    _endedSignalled = false;
                    continue;
                }
                if (!_endedSignalled)
                {
                    _endedSignalled = true;
                    finished ??= _current;
                }
                break;
            }
        }
        if (filled < count) Array.Clear(buffer, offset + filled, count - filled);
        if (finished is not null)
        {
            var f = finished;
            var j = joined;
            // not on the sound thread: closing readers and starting work there would make it stutter
            ThreadPool.QueueUserWorkItem(_ => Ended?.Invoke(f, j));
        }
        return count;
    }
}

/// <summary>
/// Volume levelling: quiet songs are brought up and loud ones down towards the same loudness, slowly (no pumping), with a
/// soft limit so a raised song never clips. Starts each song quickly from its first second, then follows it gently.
/// </summary>
internal sealed class Leveler(ISampleProvider source) : ISampleProvider
{
    private const double Target = 0.17;          // about -15.4 dBFS RMS: songs come out near -14 LUFS, Spotify's default level
    private const double MaxUp = 2.8, MaxDown = 0.25;   // +9 dB, -12 dB
    private const double PeakRoom = 0.92;        // raised peaks stay under the soft limit (it would sound crackly)
    private double _level = -1, _gain = 1, _peak;
    private long _framesSinceReset;

    public WaveFormat WaveFormat => source.WaveFormat;
    public bool On { get; set; } = true;

    /// <summary>A new song: measure it afresh (it starts at its own volume).</summary>
    public void Reset()
    {
        _level = -1;
        _peak = 0;
        _framesSinceReset = 0;
        _gain = Math.Min(_gain, 1);
    }

    public int Read(float[] buffer, int offset, int count)
    {
        var n = source.Read(buffer, offset, count);
        if (!On || n == 0) return n;
        // a measured song is at its level already (its gain was applied as it was read): only the soft limit
        if ((source as Feed)?.Current is { Measured: true })
        {
            _gain = 1;
            for (var i = 0; i < n; i++)
            {
                double x = buffer[offset + i];
                if (x > 0.9) x = 0.9 + 0.1 * Math.Tanh((x - 0.9) / 0.1);
                else if (x < -0.9) x = -0.9 + 0.1 * Math.Tanh((x + 0.9) / 0.1);
                buffer[offset + i] = (float)x;
            }
            return n;
        }
        double sum = 0, peak = 0;
        for (var i = 0; i < n; i++)
        {
            var v = buffer[offset + i];
            sum += v * v;
            if (Math.Abs(v) > peak) peak = Math.Abs(v);
        }
        var rms = Math.Sqrt(sum / n);
        var seconds = n / 2.0 / OpenTrack.Rate;
        _framesSinceReset += n / 2;
        var settling = _framesSinceReset < OpenTrack.Rate * 2;
        // the loudest recent peak, slowly forgotten (about half in ten seconds)
        _peak = Math.Max(peak, _peak * Math.Exp(-seconds / 14));
        if (rms > 0.003)   // silence doesn't count
        {
            if (_level < 0) _level = rms;
            else
            {
                // measuring: the first two seconds follow fast; afterwards about ten seconds to follow a change
                var tau = settling ? 0.5 : rms > _level ? 4.0 : 12.0;
                _level += (rms - _level) * (1 - Math.Exp(-seconds / tau));
            }
        }
        var want = _level > 0 ? Math.Clamp(Target / _level, MaxDown, MaxUp) : 1;
        if (_peak > 0) want = Math.Min(want, Math.Max(1, PeakRoom / _peak));   // never raise peaks into the limit
        // while a song's first seconds are measured it can only come down: guessing up from a quiet first moment
        // overshot (loud, clipped crackle until it settled)
        if (settling) want = Math.Min(want, 1);
        var from = _gain;
        var speed = want < _gain ? 0.3 : 2.0;   // down quickly, up gently
        _gain += (want - _gain) * (1 - Math.Exp(-seconds / speed));
        for (var i = 0; i < n; i++)
        {
            var g = from + (_gain - from) * i / n;
            var x = buffer[offset + i] * g;
            // soft limit above 0.9 (only the odd sudden peak gets here now)
            if (x > 0.9) x = 0.9 + 0.1 * Math.Tanh((x - 0.9) / 0.1);
            else if (x < -0.9) x = -0.9 + 0.1 * Math.Tanh((x + 0.9) / 0.1);
            buffer[offset + i] = (float)x;
        }
        return n;
    }
}
