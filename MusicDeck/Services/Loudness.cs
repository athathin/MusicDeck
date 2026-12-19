using System.IO;
using System.Text;

namespace MusicDeck.Services;

/// <summary>
/// Every song's loudness, measured once (EBU R128 / ReplayGain style: K-weighted, gated), in the background and one song at
/// a time. With volume levelling on, a measured song plays at the right volume from its first second; streams and songs
/// not measured yet keep the live levelling. Kept in &lt;music&gt;/.musicdeck/loudness.tsv (relative path, size, LUFS, peak), so
/// SyncDeck brings it to the phone, which uses it too.
/// </summary>
internal static class Loudness
{
    public const double TargetLufs = -14;   // Spotify's default ("Normal") level
    private const double MaxUpDb = 9, MaxDownDb = -12, PeakRoom = 0.98;
    private const string Header = "# MusicDeck loudness: path\tsize\tLUFS\tpeak";

    private static readonly object Gate = new();
    private static Dictionary<string, Entry>? _entries;
    private static string? _loadedFrom;
    private static int _running;
    private static readonly HashSet<string> Failed = new(StringComparer.OrdinalIgnoreCase);

    internal readonly record struct Entry(long Size, double Lufs, double Peak);

    /// <summary>Measuring moved on (any thread).</summary>
    public static event Action? Changed;

    public static string FileFor(string music) => Path.Combine(music, ".musicdeck", "loudness.tsv");

    /// <summary>(measured, songs in the library).</summary>
    public static (int Done, int Total) Status
    {
        get
        {
            var songs = Library.All();
            lock (Gate) return (songs.Count(s => Known(s) is not null), songs.Count);
        }
    }

    /// <summary>The gain for a file (1 = as it is), or null when it hasn't been measured.</summary>
    public static float? GainFor(string path)
    {
        Entry? e;
        lock (Gate) e = Lookup(path);
        if (e is not { } m) return null;
        return (float)Gain(m.Lufs, m.Peak);
    }

    /// <summary>Gain to bring a song to the target, never more than +9 / -12 dB, and never raising peaks above 0.98.</summary>
    internal static double Gain(double lufs, double peak)
    {
        if (double.IsNaN(lufs) || double.IsInfinity(lufs)) return 1;
        var db = Math.Clamp(TargetLufs - lufs, MaxDownDb, MaxUpDb);
        var g = Math.Pow(10, db / 20);
        if (g > 1 && peak > 0) g = Math.Max(1, Math.Min(g, PeakRoom / peak));
        return g;
    }

    private static Entry? Known(Song s) => s.IsStream ? null : Lookup(s.Id);

    private static Entry? Lookup(string path)
    {
        var music = Store.Current.MusicPath;
        Load(music);
        var rel = Relative(music, path);
        if (rel is null || !_entries!.TryGetValue(rel, out var e)) return null;
        try { return new FileInfo(path).Length == e.Size ? e : null; }
        catch { return null; }
    }

    private static string? Relative(string music, string path)
    {
        var r = Path.GetRelativePath(music, path);
        return r.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(r) ? null : r.Replace('\\', '/');
    }

    private static void Load(string music)
    {
        if (_entries is not null && _loadedFrom == music) return;
        _loadedFrom = music;
        _entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var file = FileFor(music);
            if (!File.Exists(file)) return;
            foreach (var line in File.ReadAllLines(file, Encoding.UTF8))
            {
                if (line.StartsWith('#')) continue;
                var p = line.Split('\t');
                if (p.Length >= 4 && long.TryParse(p[1], out var size)
                    && double.TryParse(p[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lufs)
                    && double.TryParse(p[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var peak))
                    _entries[p[0]] = new Entry(size, lufs, peak);
            }
        }
        catch (Exception e) { Log.Write(e, "Loudness file"); }
    }

    /// <summary>Reads the file again next time (the phone or another PC may have added songs; tests switch folders).</summary>
    internal static void Reset() { lock (Gate) _entries = null; }

    private static void Save(string music)
    {
        var sb = new StringBuilder(Header).Append('\n');
        lock (Gate)
        {
            foreach (var (path, e) in _entries!.OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
                sb.Append(path).Append('\t').Append(e.Size).Append('\t')
                  .Append(e.Lufs.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)).Append('\t')
                  .Append(e.Peak.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture)).Append('\n');
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FileFor(music))!);
            Paths.WriteAtomic(FileFor(music), sb.ToString());
        }
        catch (Exception e) { Log.Write(e, "Loudness file"); }
    }

    /// <summary>Starts measuring in the background (again when songs are added). Gentle: one song at a time, low priority.</summary>
    public static void Start()
    {
        Library.Changed += Wake;
        Wake();
    }

    private static void Wake()
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) return;
        var thread = new Thread(Work) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "Loudness" };
        thread.Start();
    }

    private static void Work()
    {
        try
        {
            // after starting up (and after a batch of new songs settles)
            Thread.Sleep(TimeSpan.FromSeconds(15));
            {
                var music = Store.Current.MusicPath;
                Reset();
                List<Song> todo;
                lock (Gate) todo = [.. Library.All().Where(s => !s.IsStream && File.Exists(s.Id) && Known(s) is null && !Failed.Contains(s.Id))];
                if (todo.Count == 0) return;
                int since = 0, measured = 0;
                foreach (var song in todo)
                {
                    try
                    {
                        var (lufs, peak) = Measure(song.Id);
                        var rel = Relative(music, song.Id);
                        if (rel is null) continue;
                        lock (Gate) _entries![rel] = new Entry(new FileInfo(song.Id).Length, lufs, peak);
                        measured++;
                        if (++since >= 10) { Save(music); since = 0; }
                        Changed?.Invoke();
                    }
                    catch (Exception e)
                    {
                        // tried once while MusicDeck runs (saving the file wakes the measuring again: it mustn't loop)
                        Failed.Add(song.Id);
                        Log.Write($"Couldn't measure {Path.GetFileName(song.Id)}: {e.Message}");
                    }
                    if (Store.Current.MusicPath != music) break;
                }
                // songs measured elsewhere (another PC) stay in the file; a song that fails is tried again next start
                if (since > 0 || measured > 0) Save(music);
                Changed?.Invoke();
            }
        }
        catch (Exception e) { Log.Write(e, "Loudness"); }
        finally { Interlocked.Exchange(ref _running, 0); }
    }

    // ---------- measuring (ITU-R BS.1770 / EBU R128) ----------

    /// <summary>A file's integrated loudness (LUFS) and sample peak. Decodes the whole song (well under a second for most).</summary>
    public static (double Lufs, double Peak) Measure(string path)
    {
        using var track = OpenTrack.Open(new Song { Id = path }, path);
        var read = 0L;
        return MeasureSamples((buf, offset, count) =>
        {
            try
            {
                var n = track.Read(buf, offset, count);
                read += n;
                return n;
            }
            // some files make Windows' decoder stop with "no more samples" near their end: what was read counts
            catch (System.Runtime.InteropServices.COMException) when (read > OpenTrack.Rate * 2 * 3) { return 0; }
        });
    }

    /// <summary>Loudness of 48 kHz stereo float sound (what <see cref="OpenTrack"/> gives).</summary>
    internal static (double Lufs, double Peak) MeasureSamples(Func<float[], int, int, int> read)
    {
        // K-weighting at 48 kHz: a high shelf, then a high pass
        var shelf = new[] { new Biquad(1.53512485958697, -2.69169618940638, 1.19839281085285, -1.69065929318241, 0.73248077421585), new Biquad(1.53512485958697, -2.69169618940638, 1.19839281085285, -1.69065929318241, 0.73248077421585) };
        var high = new[] { new Biquad(1, -2, 1, -1.99004745483398, 0.99007225036621), new Biquad(1, -2, 1, -1.99004745483398, 0.99007225036621) };
        const int segment = OpenTrack.Rate / 10;   // 100 ms
        var segments = new List<double>();
        var buf = new float[segment * 2];
        double sum = 0, peak = 0;
        var inSegment = 0;
        int n;
        while ((n = read(buf, 0, buf.Length)) > 0)
        {
            for (var i = 0; i + 1 < n; i += 2)
            {
                for (var c = 0; c < 2; c++)
                {
                    double x = buf[i + c];
                    if (Math.Abs(x) > peak) peak = Math.Abs(x);
                    x = high[c].Step(shelf[c].Step(x));
                    sum += x * x;
                }
                if (++inSegment == segment)
                {
                    segments.Add(sum / segment);
                    sum = 0;
                    inSegment = 0;
                }
            }
        }
        // 400 ms blocks every 100 ms
        var blocks = new List<double>();
        for (var i = 0; i + 4 <= segments.Count; i++) blocks.Add((segments[i] + segments[i + 1] + segments[i + 2] + segments[i + 3]) / 4);
        if (blocks.Count == 0 && segments.Count > 0) blocks.Add(segments.Average());
        static double Lufs(double power) => -0.691 + 10 * Math.Log10(power);
        var loud = blocks.Where(p => p > 0 && Lufs(p) > -70).ToList();
        if (loud.Count == 0) return (-70, peak);
        var relative = Lufs(loud.Average()) - 10;
        var gated = loud.Where(p => Lufs(p) > relative).ToList();
        return (Lufs((gated.Count > 0 ? gated : loud).Average()), peak);
    }

    private sealed class Biquad(double b0, double b1, double b2, double a1, double a2)
    {
        private double _x1, _x2, _y1, _y2;

        public double Step(double x)
        {
            var y = b0 * x + b1 * _x1 + b2 * _x2 - a1 * _y1 - a2 * _y2;
            _x2 = _x1; _x1 = x; _y2 = _y1; _y1 = y;
            return y;
        }
    }
}
