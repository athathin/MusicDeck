using System.Globalization;
using System.Text;

namespace MusicDeck.Services;

/// <summary>
/// Finds songs by a line of their lyrics: the .lrc files, lyrics in tags, your own written lyrics and the ones looked up
/// online before (nothing is asked online). Read once in the background, again after songs or lyrics change.
/// </summary>
internal static class LyricsIndex
{
    private sealed record Entry(Song Song, string[] Lines, string[] Plain);

    private static readonly object Gate = new();
    private static List<Entry>? _entries;
    private static int _version, _builtFor = -1;
    private static Task<List<Entry>>? _building;

    static LyricsIndex() => Library.Changed += Forget;

    public static void Forget() { lock (Gate) _version++; }

    /// <summary>Lower case, accents and punctuation gone, single spaces: "Το Μέγεθος!" → "το μεγεθος".</summary>
    public static string Plain(string s)
    {
        var sb = new StringBuilder(s.Length);
        var space = true;
        foreach (var c in s.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) { sb.Append(char.ToLowerInvariant(c)); space = false; }
            else if (!space) { sb.Append(' '); space = true; }
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>Songs with a line holding the words (at least 4 letters), and that line; at most <paramref name="max"/>.</summary>
    public static async Task<List<(Song Song, string Line)>> Search(string query, int max = 50)
    {
        var q = Plain(query);
        if (q.Length < 4) return [];
        var entries = await Entries();
        return Match(entries.Select(e => (e.Song, e.Lines, e.Plain)), q, max);
    }

    internal static List<(Song Song, string Line)> Match(IEnumerable<(Song Song, string[] Lines, string[] Plain)> entries, string q, int max)
    {
        var found = new List<(Song, string)>();
        foreach (var (song, lines, plain) in entries)
        {
            var hit = Array.FindIndex(plain, l => l.Contains(q, StringComparison.Ordinal));
            // or across two lines ("…the end of one / the start of the next"): only words with a space between can be
            if (hit < 0 && q.Contains(' '))
                for (var i = 0; i + 1 < plain.Length && hit < 0; i++)
                    if ((plain[i] + " " + plain[i + 1]).Contains(q, StringComparison.Ordinal)) hit = i;
            if (hit < 0) continue;
            found.Add((song, lines[hit]));
            if (found.Count >= max) break;
        }
        return found;
    }

    private static Task<List<Entry>> Entries()
    {
        lock (Gate)
        {
            if (_entries is not null && _builtFor == _version) return Task.FromResult(_entries);
            if (_building is not null) return _building;
            var version = _version;
            return _building = Task.Run(() =>
            {
                var list = new List<Entry>();
                foreach (var song in Library.All())
                {
                    var text = Lyrics.For(song) ?? Lyrics.Cached(song);
                    if (text is null || text.Lines.Count == 0) continue;
                    var lines = text.Lines.Select(l => l.Text).Where(l => l.Trim().Length > 0).ToArray();
                    list.Add(new Entry(song, lines, [.. lines.Select(Plain)]));
                }
                lock (Gate)
                {
                    (_entries, _builtFor, _building) = (list, version, null);
                }
                return list;
            });
        }
    }
}
