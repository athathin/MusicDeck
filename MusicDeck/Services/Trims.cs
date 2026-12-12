using System.Globalization;
using System.IO;

namespace MusicDeck.Services;

/// <summary>
/// Where a song starts and stops playing (skips a long intro or outro) and how fast it plays: <see cref="KeepPitch"/> keeps
/// its pitch, else the pitch goes with the speed (a slowed or sped-up version).
/// </summary>
internal sealed record Trim(TimeSpan Start, TimeSpan? End, double Speed = 1, bool KeepPitch = true)
{
    public bool Trimmed => Start > TimeSpan.Zero || End is not null;
    public bool Sped => Math.Abs(Speed - 1) > 0.001;
}

/// <summary>
/// Song trims in <c>&lt;music&gt;/.musicdeck/trims.tsv</c> (key, start ms, end ms or 0, and for a song played at another speed:
/// the speed and 1 = pitch kept / 0 = pitch with the speed): a stream by its id, a file by its
/// path in the music folder, so the phone (<c>data/Trims.kt</c>) reads the same file. A saved copy without a trim of its own
/// uses its stream's.
/// </summary>
internal static class Trims
{
    private static readonly object Gate = new();
    private static Dictionary<string, Trim> _map = [];
    private static string? _readFrom;
    private static DateTime _readStamp;

    public static string FileFor(string music) => Path.Combine(music, ".musicdeck", "trims.tsv");

    /// <summary>A song's key: its stream id, or its path in the music folder (forward slashes); null for files outside it.</summary>
    public static string? KeyOf(string music, Song song) => song.IsStream ? song.Id : SavedLinks.Relative(music, song.Id);

    public static Trim? For(Song song) => For(Store.Current.MusicPath, song);

    public static Trim? For(string music, Song song)
    {
        lock (Gate)
        {
            var map = Load(music);
            if (KeyOf(music, song) is { } key && map.TryGetValue(key, out var own)) return own;
            return !song.IsStream && SavedLinks.StreamFor(music, song.Id) is { } stream && map.TryGetValue(stream, out var saved) ? saved : null;
        }
    }

    public static void Set(Song song, TimeSpan start, TimeSpan? end) => Set(Store.Current.MusicPath, song, start, end);

    /// <summary>Keeps a trim (start 0 and no end removes it); the song's speed stays.</summary>
    public static void Set(string music, Song song, TimeSpan start, TimeSpan? end) =>
        Change(music, song, t => t with { Start = start < TimeSpan.Zero ? TimeSpan.Zero : start, End = end });

    public static void SetSpeed(Song song, double speed, bool keepPitch) => SetSpeed(Store.Current.MusicPath, song, speed, keepPitch);

    /// <summary>Plays the song at <paramref name="speed"/> (1: as it is); its trim stays.</summary>
    public static void SetSpeed(string music, Song song, double speed, bool keepPitch) =>
        Change(music, song, t => t with { Speed = Math.Clamp(Math.Round(speed, 2), 0.5, 2), KeepPitch = keepPitch });

    private static void Change(string music, Song song, Func<Trim, Trim> change)
    {
        if (KeyOf(music, song) is not { } key) return;
        lock (Gate)
        {
            var map = new Dictionary<string, Trim>(Load(music));
            var t = change(map.TryGetValue(key, out var old) ? old : For(music, song) ?? new Trim(TimeSpan.Zero, null));
            if (!t.Trimmed && !t.Sped) map.Remove(key);
            else map[key] = t;
            var file = FileFor(music);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            Paths.WriteAtomic(file, string.Concat(map.Select(p => Line(p.Key, p.Value))));
            _readFrom = null;
        }
    }

    private static string Line(string key, Trim t)
    {
        var line = $"{key}\t{(long)t.Start.TotalMilliseconds}\t{(long)(t.End?.TotalMilliseconds ?? 0)}";
        if (t.Sped) line += "\t" + t.Speed.ToString("0.##", CultureInfo.InvariantCulture) + "\t" + (t.KeepPitch ? "1" : "0");
        return line + "\n";
    }

    private static Dictionary<string, Trim> Load(string music)
    {
        var file = FileFor(music);
        var stamp = File.Exists(file) ? File.GetLastWriteTimeUtc(file) : DateTime.MinValue;
        if (_readFrom == music && stamp == _readStamp) return _map;
        var map = new Dictionary<string, Trim>();
        try
        {
            if (File.Exists(file))
                foreach (var line in File.ReadAllLines(file))
                {
                    var p = line.Split('\t');
                    if (p.Length < 3 || p[0].Length == 0) continue;
                    if (!long.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var start)) continue;
                    long.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var end);
                    var speed = p.Length > 3 && double.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v is >= 0.5 and <= 2 ? v : 1;
                    map[p[0]] = new Trim(TimeSpan.FromMilliseconds(Math.Max(0, start)), end > start ? TimeSpan.FromMilliseconds(end) : null, speed, p.Length <= 4 || p[4] != "0");
                }
        }
        catch (IOException e) { Log.Write($"Trims: {e.Message}"); }
        (_readFrom, _readStamp, _map) = (music, stamp, map);
        return map;
    }
}
