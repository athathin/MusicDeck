using System.Globalization;
using System.IO;

namespace MusicDeck.Services;

/// <summary>A smart playlist's rules; null / 0 / "" leaves a rule out.</summary>
internal sealed record SmartRules
{
    public bool Favorites { get; init; }
    /// <summary>Played in the last N days (on any device).</summary>
    public int? PlayedWithinDays { get; init; }
    /// <summary>Not played in the last N days (never played counts).</summary>
    public int? NotPlayedDays { get; init; }
    public int? AddedWithinDays { get; init; }
    public int? MinPlays { get; init; }
    public int? MaxPlays { get; init; }
    public int? MinSeconds { get; init; }
    public int? MaxSeconds { get; init; }
    /// <summary>Artists (any of them, comma-separated, part of the name is enough).</summary>
    public string Artist { get; init; } = "";
    public int? YearFrom { get; init; }
    public int? YearTo { get; init; }
    /// <summary>random (new each day), most, least, recent (played), added, artist, title.</summary>
    public string Order { get; init; } = "random";
    /// <summary>At most this many songs (0: all).</summary>
    public int Limit { get; init; }
}

/// <summary>
/// Your own smart playlists: rules in &lt;music&gt;/.musicdeck/smart/&lt;name&gt;.txt ("key=value" lines; the phone reads and
/// writes the same files, SyncDeck carries them). They fill themselves from your songs whenever they're shown. Plays come
/// from the listening history, so plays on the phone count too.
/// </summary>
internal static class SmartLists
{
    public static string Folder => Path.Combine(Store.Current.MusicPath, ".musicdeck", "smart");

    public static readonly (string Key, string Label)[] Orders =
        [("random", "Random (new each day)"), ("most", "Most played first"), ("least", "Least played first"), ("recent", "Recently played first"),
         ("added", "Recently added first"), ("artist", "By artist"), ("title", "By title")];

    public static List<(string Name, SmartRules Rules)> All()
    {
        var all = new List<(string, SmartRules)>();
        try
        {
            if (Directory.Exists(Folder))
                foreach (var file in Directory.EnumerateFiles(Folder, "*.txt"))
                    all.Add((Path.GetFileNameWithoutExtension(file), Parse(File.ReadAllText(file))));
        }
        catch (IOException e) { Log.Write($"Smart lists: {e.Message}"); }
        return [.. all.OrderBy(x => x.Item1, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>Saves a list's rules (under a new name: the old file goes).</summary>
    public static void Save(string name, SmartRules rules, string? oldName = null)
    {
        Directory.CreateDirectory(Folder);
        Paths.WriteAtomic(Path.Combine(Folder, name + ".txt"), Format(rules));
        if (oldName is not null && oldName != name) Delete(oldName);
    }

    public static void Delete(string name)
    {
        var file = Path.Combine(Folder, name + ".txt");
        if (File.Exists(file)) File.Delete(file);
    }

    public static string Format(SmartRules r)
    {
        var lines = new List<string>();
        void Add(string key, int? v) { if (v is { } x) lines.Add($"{key}={x.ToString(CultureInfo.InvariantCulture)}"); }
        if (r.Favorites) lines.Add("favorites=1");
        Add("playedWithinDays", r.PlayedWithinDays);
        Add("notPlayedDays", r.NotPlayedDays);
        Add("addedWithinDays", r.AddedWithinDays);
        Add("minPlays", r.MinPlays);
        Add("maxPlays", r.MaxPlays);
        Add("minSeconds", r.MinSeconds);
        Add("maxSeconds", r.MaxSeconds);
        if (r.Artist.Trim().Length > 0) lines.Add("artist=" + r.Artist.Trim().Replace('\n', ' '));
        Add("yearFrom", r.YearFrom);
        Add("yearTo", r.YearTo);
        lines.Add("order=" + r.Order);
        if (r.Limit > 0) lines.Add("limit=" + r.Limit.ToString(CultureInfo.InvariantCulture));
        return string.Join("\n", lines) + "\n";
    }

    public static SmartRules Parse(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in text.Split('\n'))
        {
            var eq = line.IndexOf('=');
            if (eq > 0) map[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        int? Int(string key) => map.TryGetValue(key, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var x) && x >= 0 ? x : null;
        var order = map.GetValueOrDefault("order") ?? "random";
        return new SmartRules
        {
            Favorites = map.GetValueOrDefault("favorites") == "1",
            PlayedWithinDays = Int("playedWithinDays"), NotPlayedDays = Int("notPlayedDays"), AddedWithinDays = Int("addedWithinDays"),
            MinPlays = Int("minPlays"), MaxPlays = Int("maxPlays"), MinSeconds = Int("minSeconds"), MaxSeconds = Int("maxSeconds"),
            Artist = map.GetValueOrDefault("artist") ?? "", YearFrom = Int("yearFrom"), YearTo = Int("yearTo"),
            Order = Orders.Any(o => o.Key == order) ? order : "random", Limit = Int("limit") ?? 0,
        };
    }

    /// <summary>"Favourites · not played in 30 days · 50 songs at most" (shown under the list's name).</summary>
    public static string Describe(SmartRules r)
    {
        var parts = new List<string>();
        if (r.Favorites) parts.Add("favourites");
        if (r.Artist.Trim().Length > 0) parts.Add("by " + r.Artist.Trim());
        if (r.PlayedWithinDays is { } p) parts.Add($"played in the last {Days(p)}");
        if (r.NotPlayedDays is { } n) parts.Add($"not played in {Days(n)}");
        if (r.AddedWithinDays is { } a) parts.Add($"added in the last {Days(a)}");
        if (r.MinPlays is { } mi && r.MaxPlays is { } ma) parts.Add($"{mi}–{ma} plays");
        else if (r.MinPlays is { } mi2) parts.Add($"{mi2}+ plays");
        else if (r.MaxPlays is { } ma2) parts.Add(ma2 == 0 ? "never played" : $"at most {ma2} plays");
        if (r.MinSeconds is { } ls) parts.Add("over " + Text.Time(ls));
        if (r.MaxSeconds is { } ms) parts.Add("under " + Text.Time(ms));
        if (r.YearFrom is { } yf && r.YearTo is { } yt) parts.Add(yf == yt ? $"from {yf}" : $"{yf}–{yt}");
        else if (r.YearFrom is { } yf2) parts.Add($"from {yf2} on");
        else if (r.YearTo is { } yt2) parts.Add($"up to {yt2}");
        if (r.Limit > 0) parts.Add($"{r.Limit} songs at most");
        if (parts.Count == 0) parts.Add("all your songs");
        var text = string.Join(" · ", parts);
        return char.ToUpper(text[0]) + text[1..];
    }

    private static string Days(int d) => d == 1 ? "day" : d % 365 == 0 ? (d == 365 ? "year" : $"{d / 365} years") : d % 7 == 0 && d < 70 ? (d == 7 ? "week" : $"{d / 7} weeks") : $"{d} days";

    /// <summary>Plays of each song (<see cref="Song.NameKey"/>) on every device, and when it was last played.</summary>
    public static Dictionary<string, (int Plays, DateTime Last)> PlayCounts(IEnumerable<Play> plays)
    {
        var map = new Dictionary<string, (int Plays, DateTime Last)>();
        foreach (var p in plays)
        {
            var key = Song.KeyOf(p.Artist, p.Title);
            var old = map.GetValueOrDefault(key);
            map[key] = (old.Plays + 1, p.Utc > old.Last ? p.Utc : old.Last);
        }
        return map;
    }

    private static readonly object PlaysGate = new();
    private static ((DateTime, int) Stamp, Dictionary<string, (int Plays, DateTime Last)> Counts)? _plays;

    /// <summary>Every device's plays, read again only when a history file changes (the Playlists page asks on each redraw).</summary>
    public static Dictionary<string, (int Plays, DateTime Last)> PlayCounts()
    {
        lock (PlaysGate)
        {
            var stamp = Paths.Stamp(History.Folder, "*.tsv");
            if (_plays is { } p && p.Stamp == stamp) return p.Counts;
            var counts = PlayCounts(History.Read());
            _plays = (stamp, counts);
            return counts;
        }
    }

    /// <summary>The songs a list's rules pick, in its order.</summary>
    public static List<Song> Apply(string name, SmartRules r, IEnumerable<Song> songs, IReadOnlyDictionary<string, (int Plays, DateTime Last)> plays,
        Func<Song, bool> favorite, DateTime nowUtc)
    {
        var artists = r.Artist.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        (int Plays, DateTime Last) Of(Song s) => plays.GetValueOrDefault(s.NameKey);
        var picked = songs.Where(s =>
        {
            var p = Of(s);
            if (r.Favorites && !favorite(s)) return false;
            if (artists.Length > 0 && !artists.Any(a => s.Artist.Contains(a, StringComparison.CurrentCultureIgnoreCase))) return false;
            if (r.PlayedWithinDays is { } pw && (p.Plays == 0 || p.Last < nowUtc.AddDays(-pw))) return false;
            if (r.NotPlayedDays is { } np && p.Plays > 0 && p.Last >= nowUtc.AddDays(-np)) return false;
            if (r.AddedWithinDays is { } aw && s.AddedUtc < nowUtc.AddDays(-aw)) return false;
            if (r.MinPlays is { } mi && p.Plays < mi) return false;
            if (r.MaxPlays is { } ma && p.Plays > ma) return false;
            if (r.MinSeconds is { } ls && s.Seconds < ls) return false;
            if (r.MaxSeconds is { } ms && (s.Seconds <= 0 || s.Seconds > ms)) return false;
            if (r.YearFrom is { } yf && (s.Year == 0 || s.Year < yf)) return false;
            if (r.YearTo is { } yt && (s.Year == 0 || s.Year > yt)) return false;
            return true;
        }).ToList();
        IEnumerable<Song> ordered = r.Order switch
        {
            "most" => picked.OrderByDescending(s => Of(s).Plays).ThenByDescending(s => Of(s).Last),
            "least" => picked.OrderBy(s => Of(s).Plays).ThenBy(s => Of(s).Last),
            "recent" => picked.OrderByDescending(s => Of(s).Last),
            "added" => picked.OrderByDescending(s => s.AddedUtc),
            "artist" => picked.OrderBy(s => s.ArtistOrUnknown, StringComparer.CurrentCultureIgnoreCase).ThenBy(s => s.Album).ThenBy(s => s.TrackNo).ThenBy(s => s.Title),
            "title" => picked.OrderBy(s => s.Title, StringComparer.CurrentCultureIgnoreCase),
            _ => Daily(picked, name, nowUtc),
        };
        return r.Limit > 0 ? [.. ordered.Take(r.Limit)] : [.. ordered];
    }

    /// <summary>A random order that stays the same all day (the list doesn't change each time it's shown).</summary>
    private static List<Song> Daily(List<Song> songs, string name, DateTime nowUtc)
    {
        var seed = (int)(nowUtc.ToLocalTime().Date.Ticks / TimeSpan.TicksPerDay);
        foreach (var c in name) seed = seed * 31 + c;
        var rng = new Random(seed);
        var list = songs.OrderBy(s => s.Id, StringComparer.Ordinal).ToList();
        Shuffler.Plain(list, rng);
        return list;
    }
}
