using System.IO;
using System.Text.RegularExpressions;

namespace MusicDeck.Services;

/// <summary>A song's lyrics: timed lines (from LRC "[mm:ss.xx]" stamps) scroll along with the song; untimed ones are just shown.</summary>
internal sealed record LyricsText(bool Timed, List<(TimeSpan At, string Text)> Lines, string Source)
{
    /// <summary>The line being sung at <paramref name="position"/> (timed lyrics), or -1.</summary>
    public int LineAt(TimeSpan position)
    {
        if (!Timed) return -1;
        var found = -1;
        for (var i = 0; i < Lines.Count; i++)
        {
            if (Lines[i].At <= position) found = i;
            else break;
        }
        return found;
    }
}

/// <summary>
/// Lyrics from a .lrc file next to the song, or stored in its tags; with "Look up lyrics online" on, from LRCLIB
/// (lrclib.net, free, no account): only the artist, title and length are sent, and answers are kept (one look-up a song).
/// </summary>
internal static partial class Lyrics
{
    [GeneratedRegex(@"\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]")]
    private static partial Regex Stamp();

    [GeneratedRegex(@"^\[(ar|ti|al|by|offset|length|re|ve|au|#):[^\]]*\]$", RegexOptions.IgnoreCase)]
    private static partial Regex Header();

    public static LyricsText? For(Song song)
    {
        try
        {
            if (!song.IsStream)
            {
                var lrc = Path.ChangeExtension(song.Id, ".lrc");
                if (File.Exists(lrc)) return Parse(File.ReadAllText(lrc), "the .lrc file next to the song");
            }
            // written in MusicDeck for a streamed song (on this PC or the phone: the folder is synced)
            var shared = SharedFile(song);
            if (File.Exists(shared)) return Parse(File.ReadAllText(shared), "your own lyrics");
            if (song.IsStream) return null;
            using var file = TagLib.File.Create(song.Id);
            if (file.Tag.Lyrics is { Length: > 0 } text) return Parse(text, "the song's tags");
        }
        catch (Exception e) when (e is IOException or TagLib.CorruptFileException or TagLib.UnsupportedFormatException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>The same name for a song on the PC and the phone: its artist and title, hashed.</summary>
    internal static string NameHash(Song song)
    {
        var key = $"{song.ArtistOrUnknown.ToLowerInvariant()}|{song.Title.ToLowerInvariant()}";
        return Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..16];
    }

    /// <summary>Lyrics written for a streamed song: &lt;music&gt;/.musicdeck/lyrics (SyncDeck carries them to the phone).</summary>
    public static string SharedFile(Song song) => Path.Combine(Store.Current.MusicPath, ".musicdeck", "lyrics", NameHash(song) + ".lrc");

    /// <summary>Where lyrics written for this song go: an .lrc next to your own song (every player reads those), else the shared folder.</summary>
    public static string SaveFile(Song song) => song.IsStream ? SharedFile(song) : Path.ChangeExtension(song.Id, ".lrc");

    /// <summary>Saves lyrics written (and maybe timed) in MusicDeck.</summary>
    public static void Save(Song song, string lrc)
    {
        var path = SaveFile(song);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Paths.WriteAtomic(path, lrc);
        LyricsIndex.Forget();
    }

    /// <summary>LRC text: "[mm:ss.xx]line" for timed lines, the lines alone otherwise.</summary>
    public static string ToLrc(Song song, IReadOnlyList<(TimeSpan? At, string Text)> lines)
    {
        var sb = new System.Text.StringBuilder();
        if (song.Artist.Length > 0) sb.Append("[ar:").Append(song.Artist).Append("]\n");
        sb.Append("[ti:").Append(song.Title).Append("]\n[re:MusicDeck]\n");
        foreach (var (at, text) in lines)
        {
            if (at is { } t) sb.Append($"[{(int)t.TotalMinutes:00}:{t.Seconds:00}.{t.Milliseconds / 10:00}]");
            sb.Append(text).Append('\n');
        }
        return sb.ToString();
    }

    private static readonly System.Net.Http.HttpClient Web = new() { Timeout = TimeSpan.FromSeconds(15) };

    static Lyrics() => Web.DefaultRequestHeaders.UserAgent.ParseAdd("MusicDeck/1.0 (offline music player)");

    private static bool _oldCacheGone;

    // "lyrics3": answers kept before versions were told apart are asked again (the old folders go, once a run)
    private static string CacheFile(Song song)
    {
        if (!_oldCacheGone)
        {
            _oldCacheGone = true;
            foreach (var name in new[] { "lyrics", "lyrics2" })
                try { if (Directory.Exists(Path.Combine(Paths.Data, name))) Directory.Delete(Path.Combine(Paths.Data, name), true); }
                catch (IOException) { }
        }
        return Path.Combine(Paths.Data, "lyrics3", NameHash(song) + ".lrc");
    }

    /// <summary>Forgets a song's online answer (its tags changed: it's asked again by its new name).</summary>
    public static void ForgetOnline(Song song)
    {
        try { File.Delete(CacheFile(song)); } catch (IOException) { }
        LyricsIndex.Forget();
    }

    /// <summary>The online lyrics kept for a song, if it was looked up before (no asking).</summary>
    public static LyricsText? Cached(Song song)
    {
        try { return File.Exists(CacheFile(song)) && File.ReadAllText(CacheFile(song)) is { Length: > 0 } t ? Parse(t, "LRCLIB") : null; }
        catch (IOException) { return null; }
    }

    /// <summary>One LRCLIB answer: its song name, timed and plain lyrics, length in seconds.</summary>
    internal sealed record Found(string Name, string? Synced, string? Plain, double Duration);

    private static async Task<List<Found>> Search(string artist, string title, CancellationToken cancel)
    {
        var q = $"https://lrclib.net/api/search?artist_name={Uri.EscapeDataString(artist)}&track_name={Uri.EscapeDataString(title)}";
        using var doc = System.Text.Json.JsonDocument.Parse(await Web.GetStringAsync(q, cancel));
        static string? Str(System.Text.Json.JsonElement e, string k) =>
            e.TryGetProperty(k, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
        return [.. doc.RootElement.EnumerateArray().Select(e => new Found(Str(e, "trackName") ?? "", Str(e, "syncedLyrics"), Str(e, "plainLyrics"),
            e.TryGetProperty("duration", out var d) && d.ValueKind == System.Text.Json.JsonValueKind.Number ? d.GetDouble() : 0))];
    }

    [GeneratedRegex(@"\s*[(\[][^)\]]*\b(official|lyrics?|video|audio|visuali[sz]er|hd|4k|hq|feat\.?|ft\.|featuring)(?![\p{L}])[^)\]]*[)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex NoisePart();

    [GeneratedRegex(@"\s+(feat\.?|ft\.|featuring)\s+[^(\[]*?(?=\s+-\s+|\s*[(\[]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex FeatTail();

    [GeneratedRegex(@"\b(remix|mix|edit|version|live|acoustic|remaster(ed)?|instrumental|cover|vip|bootleg|flip|rework|demo|unplugged|extended)\b", RegexOptions.IgnoreCase)]
    private static partial Regex VersionWords();

    [GeneratedRegex(@"[(\[]([^)\]]*)[)\]]")]
    private static partial Regex Bracketed();

    /// <summary>The titles to look a song up by: its own file's name first when that names it differently, then its tag title. Same as the phone.</summary>
    public static List<string> TitlesFor(Song song)
    {
        var fromTag = SearchTitle(song.Title);
        if (song.IsStream) return [fromTag];
        // "Artist - Title.mp3" → the title part
        var fromName = SearchTitle(Playlists.SplitName(Path.GetFileNameWithoutExtension(song.Id)).Title);
        return fromName.Length > 1 && !fromName.Equals(fromTag, StringComparison.OrdinalIgnoreCase) ? [fromName, fromTag] : [fromTag];
    }

    /// <summary>A title's version ("aero chord remix", "live", "" for the original): the bracketed or dashed parts naming one.</summary>
    public static string VersionOf(string title)
    {
        var parts = Bracketed().Matches(title).Select(m => m.Groups[1].Value).ToList();
        parts.AddRange(Bracketed().Replace(title, " ").Split(" - ").Skip(1));
        return string.Join(' ', parts.Where(p => VersionWords().IsMatch(p))
            .SelectMany(p => Regex.Split(p.ToLowerInvariant(), @"[^\p{L}\p{N}]+")).Where(w => w.Length > 0).Order(StringComparer.Ordinal));
    }

    /// <summary>The song's lyrics nudge in ms (+ later), as set under its lyrics.</summary>
    public static int DelayFor(Song song) => Store.Current.LyricsDelays.TryGetValue(NameHash(song), out var ms) ? ms : 0;

    public static void SetDelay(Song song, int ms)
    {
        var key = NameHash(song);
        Store.Update(s => { if (ms == 0) s.LyricsDelays.Remove(key); else s.LyricsDelays[key] = ms; });
    }

    [GeneratedRegex(@"slowed|sped\s*up|speed\s*up|nightcore|daycore", RegexOptions.IgnoreCase)]
    private static partial Regex VariantWords();

    [GeneratedRegex(@"\s*[(\[][^)\]]*(slowed|sped|speed|nightcore|daycore|reverb|\d+\s*hz|bass\s*boost)[^)\]]*[)\]]", RegexOptions.IgnoreCase)]
    private static partial Regex VariantPart();

    /// <summary>A slowed or sped-up version ("(slowed + reverb)", "nightcore"): the original's lyrics fit once stretched to its length.</summary>
    public static bool IsSpeedVariant(string title) => VariantWords().IsMatch(title);

    /// <summary>The title to look up: without "(slowed + reverb)", "[432Hz]" and the like. Same as the phone.</summary>
    public static string SearchTitle(string title)
    {
        var t = FeatTail().Replace(NoisePart().Replace(VariantPart().Replace(title, ""), ""), "");
        t = Regex.Replace(t, @"\s{2,}", " ").Trim().TrimEnd('-').Trim();
        return t.Length > 0 ? t : title.Trim();
    }

    /// <summary>
    /// LRCLIB's answers (synced, plain, length) → the lyrics for a song of [seconds]: the closest length wins (another
    /// length is another version: timings would be off), timed beats untimed. For a slowed / sped-up version the timed
    /// lyrics closest in speed win, stretched to its length. Same as the phone's <c>Lyrics.choose</c>.
    /// </summary>
    internal static string? Choose(IEnumerable<Found> results, double seconds, bool variant, string version = "")
    {
        string? best = null;
        var bestScore = double.MaxValue;
        var bestScale = 1.0;
        foreach (var (name, synced, plain, duration) in results)
        {
            var text = synced ?? plain;
            if (text is null) continue;
            var known = seconds > 0 && duration > 0;
            var scale = 1.0;
            double score;
            if (synced is not null && variant && known && seconds / duration is >= 0.6 and <= 1.6)
            {
                scale = seconds / duration;
                score = Math.Abs(Math.Log(scale)) * 10;
            }
            else
            {
                var diff = known ? Math.Abs(duration - seconds) : 0;
                score = diff + (synced is not null ? 0 : 30) + (synced is not null && known && diff > 20 ? 100 : 0);
            }
            // another remix / live / acoustic version: its words come at other times, even at the same length
            if (VersionOf(name) != version) score += 50;
            if (score < bestScore) { bestScore = score; best = text; bestScale = scale; }
        }
        return best is not null && Math.Abs(bestScale - 1) > 0.005 ? Stretch(best, bestScale) : best;
    }

    /// <summary>LRC with every line time multiplied by [scale].</summary>
    internal static string Stretch(string lrc, double scale) => Stamp().Replace(lrc, m =>
    {
        var frac = m.Groups[3].Success ? m.Groups[3].Value.PadRight(3, '0')[..3] : "000";
        var ms = (long.Parse(m.Groups[1].Value) * 60_000 + long.Parse(m.Groups[2].Value) * 1000 + long.Parse(frac)) * scale;
        var t = (long)Math.Round(ms);
        return $"[{t / 60_000:00}:{t / 1000 % 60:00}.{t % 1000 / 10:00}]";
    });

    /// <summary>Lyrics from LRCLIB (null: none there, or no internet). A song with none is asked again after a week.</summary>
    public static async Task<LyricsText?> Online(Song song, CancellationToken cancel = default)
    {
        if (song.Title.Length == 0 || song.Artist.Length == 0) return null;
        var cache = CacheFile(song);
        try
        {
            if (File.Exists(cache))
            {
                var kept = await File.ReadAllTextAsync(cache, cancel);
                if (kept.Length > 0) return Parse(kept, "LRCLIB");
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(cache) < TimeSpan.FromDays(7)) return null;
            }
            // a downloaded file's name can name another version than its tags (the tags were guessed): it's asked first
            var titles = TitlesFor(song);
            var found = new List<Found>();
            foreach (var t in titles) found.AddRange(await Search(song.Artist, t, cancel));
            var best = Choose(found, song.Seconds, IsSpeedVariant(song.Title), VersionOf(titles[0]));
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
            await File.WriteAllTextAsync(cache, best ?? "", cancel);
            if (best is not null) LyricsIndex.Forget();
            return best is null ? null : Parse(best, "LRCLIB");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.Write($"Lyrics for {song.Title}: {e.Message}");
            return null;
        }
    }

    /// <summary>Reads LRC (several stamps on a line are fine; lines sorted by time) or plain text.</summary>
    public static LyricsText? Parse(string text, string source)
    {
        var timed = new List<(TimeSpan, string)>();
        var plain = new List<(TimeSpan, string)>();
        var offset = TimeSpan.Zero;
        foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("[offset:", StringComparison.OrdinalIgnoreCase) && int.TryParse(line[8..^1].Trim(), out var ms))
            {
                offset = TimeSpan.FromMilliseconds(ms);
                continue;
            }
            if (Header().IsMatch(line)) continue;
            var stamps = Stamp().Matches(line);
            if (stamps.Count > 0 && stamps[0].Index == 0)
            {
                var words = Stamp().Replace(line, "").Trim();
                // word-by-word "<mm:ss.xx>" stamps (enhanced LRC) are dropped
                words = Regex.Replace(words, @"<\d{1,3}:\d{1,2}(?:[.:]\d{1,3})?>", "").Trim();
                foreach (Match m in stamps)
                {
                    var frac = m.Groups[3].Success ? m.Groups[3].Value : "0";
                    var fracMs = frac.Length switch { 1 => int.Parse(frac) * 100, 2 => int.Parse(frac) * 10, _ => int.Parse(frac[..3]) };
                    var at = new TimeSpan(0, 0, int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), fracMs);
                    // a positive offset makes lyrics come sooner
                    timed.Add((at - offset < TimeSpan.Zero ? TimeSpan.Zero : at - offset, words));
                }
            }
            else plain.Add((TimeSpan.Zero, line));
        }
        if (timed.Count > 0) return new LyricsText(true, [.. timed.OrderBy(t => t.Item1)], source);
        while (plain.Count > 0 && plain[^1].Item2.Length == 0) plain.RemoveAt(plain.Count - 1);
        while (plain.Count > 0 && plain[0].Item2.Length == 0) plain.RemoveAt(0);
        return plain.Count > 0 ? new LyricsText(false, plain, source) : null;
    }
}
