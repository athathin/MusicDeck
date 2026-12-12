using System.Globalization;
using System.IO;
using System.Text;

namespace MusicDeck.Services;

/// <summary>One play: when, which song, how long it is.</summary>
internal sealed record Play(DateTime Utc, double Seconds, string Artist, string Title, string Album, string Id, string Device = "")
{
    public bool OnPc => Device.StartsWith("pc-", StringComparison.Ordinal);

    public string Key => (Artist.Length > 0 ? Artist : "Unknown artist").ToLowerInvariant() + "|" + Title.ToLowerInvariant();
}

/// <summary>
/// Every play, for the listening roundup: tab-separated lines in &lt;music&gt;/.musicdeck/history/&lt;device&gt;-&lt;yyyy-MM&gt;.tsv. Each
/// device writes only its own files and SyncDeck carries them over, so the roundup counts the PC and the phone together.
/// </summary>
internal static class History
{
    private static readonly object Gate = new();

    public static string Folder => Path.Combine(Store.Current.MusicPath, ".musicdeck", "history");

    /// <summary>This device's name in the file names ("pc-" and the computer's name).</summary>
    public static string Device { get; set; } = "pc-" + Clean(Environment.MachineName);

    private static string Clean(string s) => string.Concat(s.Where(char.IsLetterOrDigit)).ToLowerInvariant() is { Length: > 0 } c ? c : "pc";

    private static string Field(string s) => s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

    public static void Add(Song song, DateTime? when = null)
    {
        var at = when ?? DateTime.UtcNow;
        var line = string.Join('\t', at.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ((int)Math.Round(song.Seconds)).ToString(CultureInfo.InvariantCulture),
            Field(song.Artist), Field(song.Title), Field(song.Album), Field(song.IsStream ? Streaming.Link(song.StreamId) : Path.GetFileName(song.Id))) + "\n";
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                File.AppendAllText(Path.Combine(Folder, $"{Device}-{at:yyyy-MM}.tsv"), line, new UTF8Encoding(false));
            }
        }
        catch (Exception e) { Log.Write(e, "History"); }
    }

    /// <summary>All plays from every device in a year (or all years: null).</summary>
    public static List<Play> Read(int? year = null)
    {
        var plays = new List<Play>();
        if (!Directory.Exists(Folder)) return plays;
        foreach (var file in Directory.EnumerateFiles(Folder, "*.tsv"))
        {
            // a year's plays are in its months' files (and, in local time, maybe the next January's first hours)
            var name = Path.GetFileNameWithoutExtension(file);
            if (year is { } y && name.Length >= 7 && int.TryParse(name[^7..^3], out var fileYear) && fileYear != y && !(fileYear == y + 1 && name.EndsWith("-01", StringComparison.Ordinal)) && !(fileYear == y - 1 && name.EndsWith("-12", StringComparison.Ordinal))) continue;
            try
            {
                foreach (var line in File.ReadLines(file))
                {
                    var p = line.Split('\t');
                    if (p.Length < 6 || !DateTime.TryParse(p[0], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at)) continue;
                    if (year is { } yy && at.ToLocalTime().Year != yy) continue;
                    double.TryParse(p[1], CultureInfo.InvariantCulture, out var sec);
                    plays.Add(new Play(at, sec, p[2], p[3], p[4], p[5]));
                }
            }
            catch (IOException) { }
        }
        return plays;
    }

    /// <summary>Every play since [fromUtc] (null: all), from every device.</summary>
    public static List<Play> Since(DateTime? fromUtc)
    {
        var plays = new List<Play>();
        if (!Directory.Exists(Folder)) return plays;
        var firstMonth = fromUtc?.AddDays(-1).ToString("yyyy-MM", CultureInfo.InvariantCulture);
        foreach (var file in Directory.EnumerateFiles(Folder, "*.tsv"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (name.Length < 9 || (firstMonth is not null && string.CompareOrdinal(name[^7..], firstMonth) < 0)) continue;
            var device = name[..^8];
            try
            {
                foreach (var line in File.ReadLines(file))
                {
                    var p = line.Split('	');
                    if (p.Length < 6 || !DateTime.TryParse(p[0], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at)) continue;
                    if (fromUtc is { } f && at < f) continue;
                    double.TryParse(p[1], CultureInfo.InvariantCulture, out var sec);
                    plays.Add(new Play(at, sec, p[2], p[3], p[4], p[5], device));
                }
            }
            catch (IOException) { }
        }
        return plays;
    }

    /// <summary>The years with plays, newest first.</summary>
    public static List<int> Years()
    {
        if (!Directory.Exists(Folder)) return [];
        return Directory.EnumerateFiles(Folder, "*.tsv")
            .Select(f => Path.GetFileNameWithoutExtension(f))
            .Select(n => n.Length >= 7 && int.TryParse(n[^7..^3], out var y) ? y : 0)
            .Where(y => y > 2000).Distinct().OrderDescending().ToList();
    }
}

/// <summary>Listening over a stretch of time (the statistics page); the same as the phone's <c>Listening</c>.</summary>
internal sealed record Listening(int Plays, double Minutes, int Songs, int Artists,
    List<(string Title, string Artist, int Plays)> TopSongs, List<(string Artist, int Plays, double Minutes)> TopArtists,
    List<(DateTime Monday, double Minutes)> Weeks, double PhoneMinutes, double PcMinutes, int Streak)
{
    public const int WeekCount = 12;

    private static DateTime Monday(DateTime d) => d.Date.AddDays(-(((int)d.DayOfWeek + 6) % 7));

    /// <summary>Where the last 12 weeks start (a Monday, local time), in UTC.</summary>
    public static DateTime WeeksFrom(DateTime today) => Monday(today).AddDays(-7 * (WeekCount - 1)).ToUniversalTime();

    /// <summary>[all] holds every play since the earlier of [fromUtc] and <see cref="WeeksFrom"/>; the totals count those since [fromUtc] (null: all).</summary>
    public static Listening Of(List<Play> all, DateTime? fromUtc, DateTime today)
    {
        var plays = fromUtc is { } f ? all.Where(p => p.Utc >= f).ToList() : all;
        var songs = plays.GroupBy(p => p.Key)
            .Select(g => (Title: g.Last().Title, Artist: g.Last().Artist.Length > 0 ? g.Last().Artist : "Unknown artist", Plays: g.Count()))
            .OrderByDescending(x => x.Plays).ThenBy(x => x.Title.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        var artists = plays.GroupBy(p => (p.Artist.Length > 0 ? p.Artist : "Unknown artist").ToLowerInvariant())
            .Select(g => (Artist: g.First().Artist.Length > 0 ? g.First().Artist : "Unknown artist", Plays: g.Count(), Minutes: g.Sum(p => p.Seconds) / 60))
            .OrderByDescending(x => x.Plays).ThenBy(x => x.Artist.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        var first = Monday(today).AddDays(-7 * (WeekCount - 1));
        var weeks = new double[WeekCount];
        var days = new HashSet<DateTime>();
        foreach (var p in all)
        {
            var d = p.Utc.ToLocalTime().Date;
            days.Add(d);
            var w = (int)((Monday(d) - first).TotalDays / 7);
            if (w is >= 0 and < WeekCount) weeks[w] += p.Seconds / 60;
        }
        var streak = 0;
        for (var day = days.Contains(today.Date) ? today.Date : today.Date.AddDays(-1); days.Contains(day); day = day.AddDays(-1)) streak++;
        return new Listening(plays.Count, plays.Sum(p => p.Seconds) / 60, songs.Count, artists.Count(a => a.Artist != "Unknown artist"),
            songs.Take(10).ToList(), artists.Take(10).ToList(), Enumerable.Range(0, WeekCount).Select(i => (first.AddDays(7 * i), weeks[i])).ToList(),
            plays.Where(p => !p.OnPc).Sum(p => p.Seconds) / 60, plays.Where(p => p.OnPc).Sum(p => p.Seconds) / 60, streak);
    }
}

/// <summary>A year in numbers.</summary>
internal sealed record Roundup(int Year, int Plays, double Minutes, int Songs, int Artists,
    List<(string Title, string Artist, int Plays)> TopSongs, List<(string Artist, int Plays, double Minutes)> TopArtists,
    double[] MinutesByMonth, int BusiestHour, (DateTime Day, int Plays) BusiestDay)
{
    public static Roundup For(int year, List<Play> plays)
    {
        var songs = plays.GroupBy(p => p.Key)
            .Select(g => (Title: g.Last().Title, Artist: g.Last().Artist.Length > 0 ? g.Last().Artist : "Unknown artist", Plays: g.Count()))
            .OrderByDescending(x => x.Plays).ThenBy(x => x.Title).ToList();
        var artists = plays.GroupBy(p => (p.Artist.Length > 0 ? p.Artist : "Unknown artist").ToLowerInvariant())
            .Select(g => (Artist: g.First().Artist.Length > 0 ? g.First().Artist : "Unknown artist", Plays: g.Count(), Minutes: g.Sum(p => p.Seconds) / 60))
            .OrderByDescending(x => x.Plays).ToList();
        var months = new double[12];
        var hours = new int[24];
        foreach (var p in plays)
        {
            var local = p.Utc.ToLocalTime();
            months[local.Month - 1] += p.Seconds / 60;
            hours[local.Hour]++;
        }
        var day = plays.GroupBy(p => p.Utc.ToLocalTime().Date).Select(g => (Day: g.Key, Plays: g.Count())).OrderByDescending(x => x.Plays).FirstOrDefault();
        return new Roundup(year, plays.Count, plays.Sum(p => p.Seconds) / 60, songs.Count, artists.Count(a => a.Artist != "Unknown artist"),
            songs.Take(10).ToList(), artists.Take(5).ToList(), months, plays.Count == 0 ? -1 : Array.IndexOf(hours, hours.Max()), day);
    }
}
