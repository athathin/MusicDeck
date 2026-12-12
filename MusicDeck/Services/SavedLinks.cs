using System.IO;
using System.Text;

namespace MusicDeck.Services;

/// <summary>
/// Which saved file came from which stream, so a playlist doesn't lose a song when its saved copy is deleted: the entry
/// plays the stream again (and the phone's "Keep on this phone" saves it again). Tab-separated lines (path relative to the
/// music folder with forward slashes, song id, Unix ms) in &lt;music&gt;/.musicdeck/saved/&lt;device&gt;.tsv; each device
/// writes only its own file (no sync conflicts) and reads all of them. Same files as the phone's <c>data/SavedLinks.kt</c>.
/// </summary>
internal static class SavedLinks
{
    private static readonly object Gate = new();
    private static string? _readFrom;
    private static DateTime _readStamp;
    private static Dictionary<string, (string Id, long At)> _map = new(StringComparer.OrdinalIgnoreCase);

    public static string FolderFor(string music) => Path.Combine(music, ".musicdeck", "saved");

    /// <summary>Remembers that <paramref name="path"/> (a file in the music folder) is the saved copy of <paramref name="songId"/>.</summary>
    public static void Add(string path, string songId) => Add(Store.Current.MusicPath, path, songId);

    public static void Add(string music, string path, string songId)
    {
        if (Relative(music, path) is not { } rel) return;
        lock (Gate)
        {
            try
            {
                var folder = FolderFor(music);
                Directory.CreateDirectory(folder);
                var at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                File.AppendAllText(Path.Combine(folder, History.Device + ".tsv"), $"{rel}\t{songId}\t{at}\n", new UTF8Encoding(false));
                _readFrom = null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write(e, "Saved"); }
        }
    }

    /// <summary>The stream a missing saved file came from, or null.</summary>
    public static string? StreamFor(string path) => StreamFor(Store.Current.MusicPath, path);

    public static string? StreamFor(string music, string path)
    {
        if (Relative(music, path) is not { } rel) return null;
        lock (Gate) return Load(music).TryGetValue(rel, out var e) && Streaming.IsStreamId(e.Id) ? e.Id : null;
    }

    private static Dictionary<string, (string Id, long At)> Load(string music)
    {
        var folder = FolderFor(music);
        var stamp = Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*.tsv").Select(File.GetLastWriteTimeUtc).DefaultIfEmpty().Max()
            : DateTime.MinValue;
        if (_readFrom == music && stamp == _readStamp) return _map;
        var map = new Dictionary<string, (string Id, long At)>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(folder))
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.tsv"))
            {
                try
                {
                    foreach (var line in File.ReadLines(file))
                    {
                        var parts = line.Split('\t');
                        if (parts.Length < 3 || !long.TryParse(parts[2], out var at)) continue;
                        // the newest saving of a path wins, whichever device made it
                        if (!map.TryGetValue(parts[0], out var old) || old.At < at) map[parts[0]] = (parts[1], at);
                    }
                }
                catch (IOException) { }
            }
        }
        (_readFrom, _readStamp, _map) = (music, stamp, map);
        return map;
    }

    internal static string? Relative(string music, string path)
    {
        try
        {
            var rel = Path.GetRelativePath(music, path);
            return rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel) ? null : rel.Replace('\\', '/');
        }
        catch (ArgumentException) { return null; }
    }
}
