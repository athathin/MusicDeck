using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MusicDeck.Services;

/// <summary>
/// SoundCloud: found and played through yt-dlp, like YouTube. Songs whose owner allows only a 30-second preview (many
/// major-label songs) are left out of searches and lists. SoundCloud sends songs in ten-second pieces (HLS): see <see cref="Hls"/>.
/// </summary>
internal static class SoundCloud
{
    /// <summary>A song SoundCloud plays only as a preview: exactly 30 seconds (or shorter, for the song's first half minute).</summary>
    internal static bool IsPreview(Song s) => s.Seconds is > 0 and <= 30.05;

    public static async Task<List<Song>> Search(string query, int count, CancellationToken cancel)
    {
        var json = await Streaming.RunTool(["--flat-playlist", "--dump-single-json", "--no-warnings", $"scsearch{count + 10}:{query}"], TimeSpan.FromSeconds(60), cancel);
        return [.. Entries(json).Where(s => !IsPreview(s)).Take(count)];
    }

    /// <summary>A track or a set (playlist/album) link: its title and songs. Sets take about half a second a song.</summary>
    public static async Task<(string Title, List<Song> Songs)> Open(string link, int max, CancellationToken cancel)
    {
        var json = await Streaming.RunTool(["--dump-single-json", "--no-warnings", "--ignore-no-formats-error", "--ignore-errors",
            "--extractor-args", "soundcloud:formats=hls_aac", "--playlist-end", max.ToString(), link.Trim()], TimeSpan.FromMinutes(5), cancel);
        using var doc = JsonDocument.Parse(json);
        var title = doc.RootElement.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
        return (title, [.. Streaming.Entries(doc.RootElement, distinct: true).Where(s => !IsPreview(s))]);
    }

    private static List<Song> Entries(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return Streaming.Entries(doc.RootElement, distinct: true);
    }

    /// <summary>yt-dlp formats: AAC in pieces, 160 kbps (96 for data saver); the old MP3 address where a song still has it.</summary>
    public static string Format(bool download) =>
        !download && Store.Current.StreamQuality == "saver" ? "hls_aac_96k/hls_aac_160k/http_mp3_128/bestaudio" : "hls_aac_160k/hls_aac_96k/http_mp3_128/bestaudio";
}

/// <summary>
/// Bandcamp: read straight from its pages (the album and track pages carry their songs, with the MP3's address) and its
/// public search. No account; most albums stream in full, some only a few songs.
/// </summary>
internal static partial class Bandcamp
{
    private static readonly HttpClient Http = MakeHttp();

    private static HttpClient MakeHttp()
    {
        var h = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(20) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) MusicDeck/" + App.VersionText);
        return h;
    }

    public static async Task<List<Song>> Search(string query, int count, CancellationToken cancel)
    {
        var body = JsonSerializer.Serialize(new { search_text = query, search_filter = "t", full_page = false, fan_id = (string?)null });
        using var resp = await Http.PostAsync("https://bandcamp.com/api/bcsearch_public_api/1/autocomplete_elastic",
            new StringContent(body, Encoding.UTF8, "application/json"), cancel);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cancel));
        var songs = new List<Song>();
        if (doc.RootElement.TryGetProperty("auto", out var auto) && auto.TryGetProperty("results", out var results))
            foreach (var r in results.EnumerateArray())
            {
                if (Str(r, "type") != "t" || Str(r, "item_url_path") is not { } url || Streaming.SongIdFromLink(url) is not { } id) continue;
                songs.Add(new Song { Id = id, Title = Str(r, "name") ?? "", Artist = Str(r, "band_name") ?? "", Album = Str(r, "album_name") ?? "", AddedUtc = DateTime.UtcNow });
                if (songs.Count >= count) break;
            }
        return songs;
    }

    /// <summary>A track or album page: (album or track title, artist, songs that can be streamed, cover address).</summary>
    public static async Task<(string Title, List<Song> Songs, string? Cover)> Open(string link, CancellationToken cancel)
    {
        var url = link.Trim();
        if (!url.Contains("://")) url = "https://" + url;
        var html = await Http.GetStringAsync(url, cancel);
        var host = new Uri(url).Host.ToLowerInvariant();
        var m = TralbumData().Match(html);
        if (!m.Success) throw new IOException("Bandcamp's page didn't have its songs (is it an album or a track page?).");
        using var doc = JsonDocument.Parse(WebUtility.HtmlDecode(m.Groups[1].Value));
        var root = doc.RootElement;
        var artist = Str(root, "artist") ?? "";
        var album = root.TryGetProperty("current", out var cur) ? Str(cur, "title") ?? "" : "";
        var isAlbum = Str(root, "item_type") == "album";
        var songs = new List<Song>();
        if (root.TryGetProperty("trackinfo", out var tracks) && tracks.ValueKind == JsonValueKind.Array)
            foreach (var t in tracks.EnumerateArray())
            {
                // songs without an MP3 can't be streamed (bought only)
                if (!t.TryGetProperty("file", out var file) || file.ValueKind != JsonValueKind.Object) continue;
                var path = Str(t, "title_link") ?? (isAlbum ? null : new Uri(url).AbsolutePath);
                if (path is null) continue;
                var title = Str(t, "title") ?? "";
                var a = Str(t, "artist") is { Length: > 0 } ta ? ta : artist;
                songs.Add(new Song
                {
                    Id = Streaming.BandcampPrefix + host + path, Title = title, Artist = a, Album = isAlbum ? album : "",
                    TrackNo = t.TryGetProperty("track_num", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : 0,
                    Seconds = t.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : 0,
                    AddedUtc = DateTime.UtcNow
                });
                if (file.TryGetProperty("mp3-128", out var mp3) && mp3.GetString() is { } address) Streaming.Remember(Streaming.BandcampPrefix + host + path, "mp3", address, TimeSpan.FromMinutes(50));
            }
        var cover = OgImage().Match(html) is { Success: true } c ? c.Groups[1].Value : null;
        return (isAlbum ? album : songs.FirstOrDefault()?.Title ?? album, songs, cover);
    }

    /// <summary>The MP3 (128 kbps, all Bandcamp streams) of a track.</summary>
    public static async Task<string> AudioUrl(string id, CancellationToken cancel)
    {
        var (_, songs, _) = await Open(Streaming.Link(id), cancel);
        return Streaming.Recall(id, "mp3") ?? throw new IOException(songs.Count == 0 ? "This song can't be streamed on Bandcamp (it's for buyers only)." : "Bandcamp didn't give an address for this song.");
    }

    public static async Task<string?> CoverUrl(string id) => (await Open(Streaming.Link(id), default)).Cover;

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    [GeneratedRegex("data-tralbum=\"([^\"]*)\"")]
    private static partial Regex TralbumData();

    [GeneratedRegex("<meta property=\"og:image\" content=\"([^\"]+)\"")]
    private static partial Regex OgImage();
}

/// <summary>
/// Spotify playlists and albums, played in MusicDeck: the song list comes from Spotify's public player page (no account,
/// up to 100 songs), and each song plays from your own copy, else from its match on YouTube (or SoundCloud), found when
/// it's first played and remembered.
/// </summary>
internal static partial class Spotify
{
    private static readonly HttpClient Http = MakeHttp();
    private static readonly SemaphoreSlim MatchGate = new(3, 3);

    private static HttpClient MakeHttp()
    {
        var h = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(20) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) MusicDeck/" + App.VersionText);
        return h;
    }

    /// <summary>("playlist" | "album" | "track", id) of a Spotify link, or null.</summary>
    internal static (string Kind, string Id)? Parse(string link)
    {
        var m = SpotifyLink().Match(link.Trim());
        return m.Success ? (m.Groups[1].Value, m.Groups[2].Value) : null;
    }

    /// <summary>A playlist, album or track link: its name and songs ("sp:" ids, played from matches).</summary>
    public static async Task<(string Title, List<Song> Songs)> Open(string link, CancellationToken cancel)
    {
        link = link.Trim();
        if (link.Contains("spotify.link/", StringComparison.OrdinalIgnoreCase))
        {
            // short share links lead to the real one
            using var resp = await Http.GetAsync(link.Contains("://") ? link : "https://" + link, HttpCompletionOption.ResponseHeadersRead, cancel);
            link = resp.RequestMessage?.RequestUri?.ToString() ?? link;
        }
        var (kind, id) = Parse(link) ?? throw new ArgumentException("That isn't a Spotify playlist, album or song link.");
        var html = await Http.GetStringAsync($"https://open.spotify.com/embed/{kind}/{id}", cancel);
        return Read(html);
    }

    /// <summary>Reads the player page's data (tests feed it saved pages).</summary>
    internal static (string Title, List<Song> Songs) Read(string html)
    {
        var m = NextData().Match(html);
        if (!m.Success) throw new IOException("Spotify's page has changed: MusicDeck couldn't read it.");
        using var doc = JsonDocument.Parse(m.Groups[1].Value);
        var entity = doc.RootElement.GetProperty("props").GetProperty("pageProps").GetProperty("state").GetProperty("data").GetProperty("entity");
        var title = Str(entity, "name") ?? Str(entity, "title") ?? "";
        var songs = new List<Song>();
        if (entity.TryGetProperty("trackList", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var t in list.EnumerateArray())
                if (Track(t, Str(entity, "type") == "album" ? title : "") is { } s && songs.All(x => x.Id != s.Id)) songs.Add(s);
        }
        else if (Track(entity, "") is { } one) songs.Add(one);
        return (title, songs);
    }

    private static Song? Track(JsonElement t, string album)
    {
        var uri = Str(t, "uri") ?? "";
        if (!uri.StartsWith("spotify:track:", StringComparison.Ordinal)) return null;
        var artists = (Str(t, "subtitle") ?? "").Replace(' ', ' ');
        if (artists.Length == 0 && t.TryGetProperty("artists", out var arr) && arr.ValueKind == JsonValueKind.Array)
            artists = string.Join(", ", arr.EnumerateArray().Select(a => Str(a, "name")).Where(n => n is not null));
        var first = artists.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        var ms = t.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : 0;
        return new Song { Id = Streaming.SpotifyPrefix + uri[14..], Title = Str(t, "title") ?? Str(t, "name") ?? "", Artist = first, Album = album, Seconds = ms / 1000, AddedUtc = DateTime.UtcNow };
    }

    // ---------- playing a Spotify song from its match ----------

    private static Dictionary<string, Song>? _matches;
    private static readonly object MatchesLock = new();
    private static string MatchFile => Path.Combine(Paths.Data, "spotify-matches.json");

    /// <summary>
    /// What plays for a Spotify song: your own copy (same artist and title), else its match on YouTube, or SoundCloud
    /// when that's the source you search on. Found once, then remembered.
    /// </summary>
    public static async Task<Song> Match(Song song, CancellationToken cancel = default)
    {
        if (!song.Id.StartsWith(Streaming.SpotifyPrefix, StringComparison.Ordinal)) return song;
        var mine = Library.All().FirstOrDefault(s => s.NameKey == song.NameKey);
        if (mine is not null) return mine;
        lock (MatchesLock)
        {
            _matches ??= LoadMatches();
            if (_matches.TryGetValue(song.Id, out var known)) return known;
        }
        await MatchGate.WaitAsync(cancel);
        try
        {
            var query = $"{song.Artist} - {Bare(song.Title)}";
            var onSoundCloud = Store.Current.SearchSource == "soundcloud";
            var found = onSoundCloud ? await SoundCloud.Search(query, 6, cancel) : await Streaming.Search(query, 6, "youtube", cancel);
            if (found.Count == 0 && onSoundCloud) found = await Streaming.Search(query, 6, "youtube", cancel);
            var best = Best(song, found) ?? throw new IOException($"Couldn't find \"{song.Artist} - {song.Title}\" to play.");
            lock (MatchesLock)
            {
                _matches![song.Id] = best;
                try { Paths.WriteAtomic(MatchFile, JsonSerializer.Serialize(_matches, Paths.Json)); } catch (Exception e) { Log.Write(e, "Spotify matches"); }
            }
            return best;
        }
        finally { MatchGate.Release(); }
    }

    /// <summary>The result most like the Spotify song: the same length (give or take), the title in its name, no live/cover/remix unless asked for.</summary>
    internal static Song? Best(Song wanted, IReadOnlyList<Song> found)
    {
        Song? best = null;
        var bestScore = double.MaxValue;
        var title = Words(Bare(wanted.Title));
        var want = (wanted.Title + " " + wanted.Artist).ToLowerInvariant();
        for (var i = 0; i < found.Count; i++)
        {
            var s = found[i];
            var name = (s.Title + " " + s.Artist).ToLowerInvariant();
            double score = i * 4;   // the search's own order counts a little
            if (wanted.Seconds > 0 && s.Seconds > 0) score += Math.Min(120, Math.Abs(wanted.Seconds - s.Seconds));
            else score += 20;
            var have = Words(name);
            score += title.Count(w => !have.Contains(w)) * 25;
            foreach (var bad in new[] { "live", "cover", "remix", "karaoke", "instrumental", "sped up", "slowed", "nightcore", "8d" })
                if (name.Contains(bad) && !want.Contains(bad)) score += 40;
            if (score < bestScore) (best, bestScore) = (s, score);
        }
        return best;
    }

    /// <summary>"Song (feat. X) - Remastered 2011" → "Song".</summary>
    internal static string Bare(string title)
    {
        var t = Regex.Replace(title, @"\s*[\(\[](feat\.?|ft\.?|with)\s[^\)\]]*[\)\]]", "", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"\s+-\s+(\d{4}\s+)?(remaster(ed)?|single version|radio edit|mono|stereo)(\s+\d{4})?(\s+version)?\s*$", "", RegexOptions.IgnoreCase);
        return t.Trim().Length > 0 ? t.Trim() : title;
    }

    private static HashSet<string> Words(string s) =>
        [.. Regex.Split(s.ToLowerInvariant(), @"[^\p{L}\p{N}]+").Where(w => w.Length > 1)];

    private static Dictionary<string, Song> LoadMatches()
    {
        try
        {
            if (File.Exists(MatchFile)) return DeckUpdates.SafeFile.Load(MatchFile, f => JsonSerializer.Deserialize<Dictionary<string, Song>>(File.ReadAllText(f))) ?? [];
        }
        catch (Exception e) { Log.Write(e, "Spotify matches"); }
        return [];
    }

    /// <summary>Forgets a match that doesn't play (found again next time).</summary>
    public static void ForgetMatch(string spotifyId)
    {
        lock (MatchesLock)
        {
            _matches ??= LoadMatches();
            if (_matches.Remove(spotifyId))
                try { Paths.WriteAtomic(MatchFile, JsonSerializer.Serialize(_matches, Paths.Json)); } catch { }
        }
    }

    internal static void ResetMatches() { lock (MatchesLock) _matches = null; }

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    [GeneratedRegex(@"open\.spotify\.com/(?:intl-[a-z-]+/)?(?:embed/)?(playlist|album|track)/([A-Za-z0-9]{22})", RegexOptions.IgnoreCase)]
    private static partial Regex SpotifyLink();

    [GeneratedRegex("<script id=\"__NEXT_DATA__\" type=\"application/json\">(.*?)</script>", RegexOptions.Singleline)]
    private static partial Regex NextData();
}

/// <summary>
/// Songs sent in pieces (HLS, SoundCloud): the list of pieces is read and every piece fetched (a few at a time), joined
/// into one MP4 that Windows plays and that can be saved as an .m4a.
/// </summary>
internal static class Hls
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    public static bool IsHls(string url) => url.Contains(".m3u8", StringComparison.OrdinalIgnoreCase);

    /// <summary>The pieces' addresses, the start piece ("map") first when there is one.</summary>
    internal static List<string> Pieces(string playlist, Uri baseUri)
    {
        var list = new List<string>();
        foreach (var raw in playlist.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("#EXT-X-MAP:", StringComparison.Ordinal))
            {
                var m = Regex.Match(line, "URI=\"([^\"]+)\"");
                if (m.Success) list.Insert(0, new Uri(baseUri, m.Groups[1].Value).ToString());
            }
            else if (line.StartsWith("#EXT-X-KEY:", StringComparison.Ordinal) && !line.Contains("METHOD=NONE"))
                throw new IOException("This song is locked (encrypted) and can't be played.");
            else if (line.Length > 0 && !line.StartsWith('#')) list.Add(new Uri(baseUri, line).ToString());
        }
        return list;
    }

    /// <summary>The whole song (a few MB). <paramref name="progress"/> gets 0-100.</summary>
    public static async Task<byte[]> Fetch(string url, Action<int>? progress = null, CancellationToken cancel = default)
    {
        var text = await Http.GetStringAsync(url, cancel);
        // a master list points at the real one
        if (!text.Contains("#EXTINF") && text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith('#')) is { } inner)
        {
            url = new Uri(new Uri(url), inner).ToString();
            text = await Http.GetStringAsync(url, cancel);
        }
        var pieces = Pieces(text, new Uri(url));
        if (pieces.Count == 0) throw new IOException("The song's list of pieces was empty.");
        var parts = new byte[pieces.Count][];
        var done = 0;
        using var gate = new SemaphoreSlim(6);
        await Task.WhenAll(pieces.Select(async (p, i) =>
        {
            await gate.WaitAsync(cancel);
            try
            {
                for (var attempt = 0; ; attempt++)
                {
                    try { parts[i] = await Http.GetByteArrayAsync(p, cancel); break; }
                    catch (Exception e) when (attempt < 3 && e is HttpRequestException or TaskCanceledException && !cancel.IsCancellationRequested)
                    {
                        await Task.Delay(700 * (attempt + 1), cancel);
                    }
                }
                progress?.Invoke(Interlocked.Increment(ref done) * 100 / pieces.Count);
            }
            finally { gate.Release(); }
        }));
        var all = new byte[parts.Sum(p => (long)p.Length)];
        var at = 0;
        foreach (var p in parts) { Buffer.BlockCopy(p, 0, all, at, p.Length); at += p.Length; }
        // one index and the length for the whole song (each piece only knows its own ten seconds)
        return Fmp4.Whole(all);
    }
}
