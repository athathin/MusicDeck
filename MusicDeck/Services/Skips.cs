using System.Globalization;
using System.IO;
using System.Text;

namespace MusicDeck.Services;

/// <summary>
/// Songs skipped early: Next pressed before the song counted as played (half of it, or 30 seconds). Each device writes its
/// own &lt;music&gt;/.musicdeck/skips/&lt;device&gt;.tsv (time, artist, title, id; the phone writes the same), SyncDeck carries
/// them over. Statistics lists the most skipped; smart shuffle plays them later.
/// </summary>
internal static class Skips
{
    private static readonly object Gate = new();
    private static ((DateTime, int) Stamp, List<(DateTime Utc, string Key, string Artist, string Title)> All)? _read;

    public static string Folder => Path.Combine(Store.Current.MusicPath, ".musicdeck", "skips");

    private static string Field(string s) => s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

    public static void Add(Song song, DateTime? when = null)
    {
        var line = string.Join('\t', (when ?? DateTime.UtcNow).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            Field(song.Artist), Field(song.Title), Field(song.IsStream ? song.Id : Path.GetFileName(song.Id))) + "\n";
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                File.AppendAllText(Path.Combine(Folder, History.Device + ".tsv"), line, new UTF8Encoding(false));
                _read = null;
            }
        }
        catch (Exception e) { Log.Write(e, "Skips"); }
    }

    /// <summary>Every skip from every device (read again when a file changes).</summary>
    public static List<(DateTime Utc, string Key, string Artist, string Title)> All()
    {
        lock (Gate)
        {
            var folder = Folder;
            var stamp = Paths.Stamp(folder, "*.tsv");
            if (_read is { } r && r.Stamp == stamp) return r.All;
            var all = new List<(DateTime, string, string, string)>();
            if (Directory.Exists(folder))
                foreach (var file in Directory.EnumerateFiles(folder, "*.tsv"))
                    try
                    {
                        foreach (var line in File.ReadLines(file))
                        {
                            var p = line.Split('\t');
                            if (p.Length < 3 || !DateTime.TryParse(p[0], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at)) continue;
                            all.Add((at, Song.KeyOf(p[1], p[2]), p[1], p[2]));
                        }
                    }
                    catch (IOException) { }
            _read = (stamp, all);
            return all;
        }
    }

    /// <summary>How often each song (<see cref="Song.NameKey"/>) was skipped since then.</summary>
    public static Dictionary<string, int> Counts(DateTime sinceUtc)
    {
        var counts = new Dictionary<string, int>();
        foreach (var s in All())
            if (s.Utc >= sinceUtc) counts[s.Key] = counts.GetValueOrDefault(s.Key) + 1;
        return counts;
    }

    /// <summary>The most skipped songs since then (or ever: null), most first.</summary>
    public static List<(string Artist, string Title, int Skips)> Top(DateTime? sinceUtc, int count = 10) =>
        [.. All().Where(s => sinceUtc is null || s.Utc >= sinceUtc).GroupBy(s => s.Key)
            .Select(g => (g.Last().Artist, g.Last().Title, g.Count()))
            .OrderByDescending(x => x.Item3).ThenBy(x => x.Artist).Take(count)];
}
