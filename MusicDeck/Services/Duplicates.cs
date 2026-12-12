using System.IO;

namespace MusicDeck.Services;

/// <summary>
/// The same song saved more than once (a YouTube save and a Bandcamp one, a copy in two folders): own files with the same
/// artist and title and about the same length. Keeping one sends the others to the Recycle Bin and points playlists at it.
/// The phone's <c>data/Duplicates.kt</c> finds the same groups.
/// </summary>
internal static class Duplicates
{
    /// <summary>How far apart in length two copies of one song may be (a different length is another version).</summary>
    public const double SameLengthSeconds = 10;

    public static List<List<Song>> Find(IEnumerable<Song> songs)
    {
        var groups = new List<List<Song>>();
        foreach (var byName in songs.Where(s => !s.IsStream && s.Title.Length > 0).GroupBy(s => Clean(s.Artist) + "|" + Clean(s.Title)))
        {
            // copies of about the same length belong together; a live or extended version of the same name doesn't
            var left = byName.OrderBy(s => s.Seconds).ToList();
            while (left.Count > 1)
            {
                var first = left[0];
                var same = left.Where(s => first.Seconds <= 0 || s.Seconds <= 0 || Math.Abs(s.Seconds - first.Seconds) <= SameLengthSeconds).ToList();
                if (same.Count > 1) groups.Add([.. same.OrderByDescending(Quality)]);
                left.RemoveAll(same.Contains);
            }
        }
        return [.. groups.OrderBy(g => g[0].ArtistOrUnknown, StringComparer.CurrentCultureIgnoreCase).ThenBy(g => g[0].Title, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Artist or title without case, spaces or punctuation, so "Red Lips" and "red lips." match.</summary>
    private static string Clean(string s) => new([.. s.ToLowerInvariant().Where(char.IsLetterOrDigit)]);

    /// <summary>Better copies first: a lossless file, then the higher bit rate.</summary>
    public static double Quality(Song s)
    {
        var lossless = Path.GetExtension(s.Id).ToLowerInvariant() is ".flac" or ".wav" or ".aiff" or ".aif" ? 1e6 : 0;
        return lossless + Kbps(s);
    }

    public static int Kbps(Song s) => s.Seconds > 0 && s.Size > 0 ? (int)Math.Round(s.Size * 8 / s.Seconds / 1000) : 0;

    /// <summary>
    /// Keeps <paramref name="keep"/>: playlists naming the others name it instead, a lyrics file next to another copy comes
    /// along when it has none, and the others go to the Recycle Bin. Returns how many files went.
    /// </summary>
    public static int Keep(Song keep, IEnumerable<Song> others)
    {
        var drop = others.Where(s => s.Id != keep.Id && !s.IsStream).ToList();
        var ids = drop.Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var list in Playlists.All().Where(p => p.Songs.Any(s => ids.Contains(s.Id))))
            Playlists.Write(list.Name, list.Songs.Select(s => ids.Contains(s.Id) ? keep : s));
        var keptLrc = Path.ChangeExtension(keep.Id, ".lrc");
        var gone = 0;
        foreach (var s in drop)
        {
            var lrc = Path.ChangeExtension(s.Id, ".lrc");
            try { if (File.Exists(lrc) && !File.Exists(keptLrc)) File.Copy(lrc, keptLrc); } catch (IOException) { }
            foreach (var path in new[] { s.Id, lrc })
            {
                if (!File.Exists(path)) continue;
                try { Paths.Recycle(path); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException) { Log.Write($"Duplicate {path}: {e.Message}"); continue; }
                if (path == s.Id) gone++;
            }
        }
        return gone;
    }
}
