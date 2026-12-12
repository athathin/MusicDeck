using System.Net.Http;
using System.Text.Json;

namespace MusicDeck.Services;

/// <summary>One album a cover search found: its name, artist, year, a small picture to show and the big one to save.</summary>
internal sealed record CoverCandidate(string Album, string Artist, int Year, string Thumb, string Image, string Source);

/// <summary>
/// Finds album covers (and the album a song is on) in two public catalogues that need no account or key: iTunes and
/// Deezer. Only the artist and album, or artist and title, are sent.
/// </summary>
internal static class CoverFinder
{
    private static readonly HttpClient Http = MakeHttp();

    private static HttpClient MakeHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("MusicDeck/" + (typeof(CoverFinder).Assembly.GetName().Version?.ToString(3) ?? "1.0"));
        return h;
    }

    /// <summary>Albums matching the song: by album when it has one, otherwise by its title. Both catalogues, mixed, no repeats.</summary>
    public static async Task<List<CoverCandidate>> Find(string artist, string album, string title, CancellationToken cancel = default)
    {
        artist = artist.Trim();
        album = album.Trim();
        title = title.Trim();
        if (artist.Length + album.Length + title.Length == 0) return [];
        var itunes = Safe(ITunes(artist, album, title, cancel));
        var deezer = Safe(Deezer(artist, album, title, cancel));
        await Task.WhenAll(itunes, deezer);
        return Merge(itunes.Result, deezer.Result);
    }

    /// <summary>Takes turns between the two lists, dropping an album already found (same name and artist).</summary>
    internal static List<CoverCandidate> Merge(List<CoverCandidate> a, List<CoverCandidate> b)
    {
        var all = new List<CoverCandidate>();
        var seen = new HashSet<string>();
        for (var i = 0; i < Math.Max(a.Count, b.Count); i++)
            foreach (var list in new[] { a, b })
                if (i < list.Count && seen.Add(Key(list[i]))) all.Add(list[i]);
        return all.Take(12).ToList();
    }

    private static string Key(CoverCandidate c) => Simple(c.Album) + "|" + Simple(c.Artist);

    private static string Simple(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static async Task<List<CoverCandidate>> Safe(Task<List<CoverCandidate>> t)
    {
        try { return await t; }
        catch (Exception e) when (e is not OperationCanceledException) { Log.Write("Cover search: " + e.Message); return []; }
    }

    private static async Task<List<CoverCandidate>> ITunes(string artist, string album, string title, CancellationToken cancel)
    {
        var byAlbum = album.Length > 0;
        var term = Uri.EscapeDataString((artist + " " + (byAlbum ? album : title)).Trim());
        var url = $"https://itunes.apple.com/search?term={term}&media=music&entity={(byAlbum ? "album" : "song")}&limit=10";
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url, cancel));
        return ReadITunes(doc.RootElement);
    }

    internal static List<CoverCandidate> ReadITunes(JsonElement root)
    {
        var list = new List<CoverCandidate>();
        if (!root.TryGetProperty("results", out var results)) return list;
        foreach (var r in results.EnumerateArray())
        {
            var art = Str(r, "artworkUrl100");
            var name = Str(r, "collectionName");
            if (art.Length == 0 || name.Length == 0) continue;
            var year = Str(r, "releaseDate") is { Length: >= 4 } d && int.TryParse(d[..4], out var y) ? y : 0;
            list.Add(new CoverCandidate(name, Str(r, "artistName"), year, art, art.Replace("100x100bb", "1000x1000bb"), "iTunes"));
        }
        return list;
    }

    private static async Task<List<CoverCandidate>> Deezer(string artist, string album, string title, CancellationToken cancel)
    {
        var byAlbum = album.Length > 0;
        var q = (artist.Length > 0 ? $"artist:\"{artist}\" " : "") + (byAlbum ? $"album:\"{album}\"" : $"track:\"{title}\"");
        var url = $"https://api.deezer.com/search{(byAlbum ? "/album" : "")}?limit=10&q=" + Uri.EscapeDataString(q.Trim());
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url, cancel));
        return ReadDeezer(doc.RootElement, byAlbum);
    }

    internal static List<CoverCandidate> ReadDeezer(JsonElement root, bool albums)
    {
        var list = new List<CoverCandidate>();
        if (!root.TryGetProperty("data", out var data)) return list;
        foreach (var r in data.EnumerateArray())
        {
            // an album search gives albums; a song search gives songs, each with its album
            var a = albums ? r : r.TryGetProperty("album", out var al) ? al : default;
            if (a.ValueKind != JsonValueKind.Object) continue;
            var big = Str(a, "cover_xl");
            var name = Str(a, "title");
            if (big.Length == 0 || name.Length == 0) continue;
            var artist = r.TryGetProperty("artist", out var ar) ? Str(ar, "name") : "";
            list.Add(new CoverCandidate(name, artist, 0, Str(a, "cover_medium") is { Length: > 0 } m ? m : big, big, "Deezer"));
        }
        return list;
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>Downloads a found cover (JPEG or PNG bytes).</summary>
    public static Task<byte[]> Download(CoverCandidate c, CancellationToken cancel = default) => Http.GetByteArrayAsync(c.Image, cancel);
}
