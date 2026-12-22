using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MusicDeck.Services;

/// <summary>
/// Streaming the way Discord music bots do it: search YouTube (or paste a link) and play the audio straight from there, without
/// saving it. yt-dlp (free, open source) finds the songs and the audio's address; it's downloaded once, when the user turns
/// streaming on, and kept up to date.
/// </summary>
internal static partial class Streaming
{
    /// <summary>Song id prefixes: YouTube ("yt:" + video id), SoundCloud ("sc:" + user/track), Bandcamp ("bc:" + host/track/slug), Spotify ("sp:" + track id, played from a match).</summary>
    public const string Prefix = "yt:", SoundCloudPrefix = "sc:", BandcampPrefix = "bc:", SpotifyPrefix = "sp:";

    public static bool IsStreamId(string id) =>
        id.Length > 3 && id[2] == ':' && (id.StartsWith(Prefix, StringComparison.Ordinal) || id.StartsWith(SoundCloudPrefix, StringComparison.Ordinal)
            || id.StartsWith(BandcampPrefix, StringComparison.Ordinal) || id.StartsWith(SpotifyPrefix, StringComparison.Ordinal));

    /// <summary>"YouTube", "SoundCloud", "Bandcamp" or "Spotify" for a song id or stream id.</summary>
    public static string SourceName(string id) => id.StartsWith(SoundCloudPrefix, StringComparison.Ordinal) ? "SoundCloud"
        : id.StartsWith(BandcampPrefix, StringComparison.Ordinal) ? "Bandcamp"
        : id.StartsWith(SpotifyPrefix, StringComparison.Ordinal) ? "Spotify" : "YouTube";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private static readonly Dictionary<string, (string Url, DateTime Until)> Resolved = [];
    private static readonly SemaphoreSlim Updating = new(1, 1);

    static Streaming() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("MusicDeck/" + App.VersionText);

    /// <summary>yt-dlp's folder build (starts faster than the one-file .exe), or the one-file .exe.</summary>
    public static string? Exe
    {
        get
        {
            var folder = Path.Combine(Paths.Tools, "yt-dlp", "yt-dlp.exe");
            if (File.Exists(folder)) return folder;
            var single = Path.Combine(Paths.Tools, "yt-dlp.exe");
            return File.Exists(single) ? single : null;
        }
    }

    public static bool Ready => Exe is not null;

    /// <summary>The web page of a stream id (<see cref="Song.StreamId"/>: a bare YouTube id, or the whole id for other sources).</summary>
    public static string Link(string id) =>
        id.StartsWith(SoundCloudPrefix, StringComparison.Ordinal) ? "https://soundcloud.com/" + id[3..]
        : id.StartsWith(BandcampPrefix, StringComparison.Ordinal) ? "https://" + id[3..]
        : id.StartsWith(SpotifyPrefix, StringComparison.Ordinal) ? "https://open.spotify.com/track/" + id[3..]
        : "https://www.youtube.com/watch?v=" + (id.StartsWith(Prefix, StringComparison.Ordinal) ? id[3..] : id);

    /// <summary>The song id behind a link to one song on any source ("yt:…", "sc:…", "bc:…", "sp:…"), or null.</summary>
    public static string? SongIdFromLink(string text)
    {
        text = text.Trim();
        if (IdFromLink(text) is { } yt) return Prefix + yt;
        if (!Uri.TryCreate(text.Contains("://") ? text : "https://" + text, UriKind.Absolute, out var u)) return null;
        var host = u.Host.ToLowerInvariant();
        var parts = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (host is "soundcloud.com" or "www.soundcloud.com" or "m.soundcloud.com")
            return parts.Length == 2 && !NotTracks.Contains(parts[1]) && !NotUsers.Contains(parts[0]) ? SoundCloudPrefix + parts[0] + "/" + parts[1] : null;
        if (host.EndsWith(".bandcamp.com") && parts.Length == 2 && parts[0] == "track") return BandcampPrefix + host + "/track/" + parts[1];
        if (host == "open.spotify.com")
        {
            var i = Array.IndexOf(parts, "track");
            if (i >= 0 && i + 1 < parts.Length && SpotifyId().IsMatch(parts[i + 1])) return SpotifyPrefix + parts[i + 1];
        }
        return null;
    }

    private static readonly HashSet<string> NotTracks = ["sets", "likes", "tracks", "albums", "reposts", "followers", "following", "popular-tracks", "comments", "spotlight"];
    private static readonly HashSet<string> NotUsers = ["discover", "search", "stream", "you", "charts", "upload", "settings", "pages", "tags"];

    [GeneratedRegex("^[A-Za-z0-9]{22}$")]
    private static partial Regex SpotifyId();

    [GeneratedRegex(@"^(?:https?://)?(?:www\.|m\.|music\.)?(?:youtube\.com/(?:watch\?(?:.*&)?v=|shorts/|embed/|live/)|youtu\.be/)([A-Za-z0-9_-]{11})")]
    private static partial Regex VideoLink();

    [GeneratedRegex(@"[?&]list=([A-Za-z0-9_-]+)")]
    private static partial Regex ListLink();

    /// <summary>The video id in a YouTube link, or null.</summary>
    public static string? IdFromLink(string text)
    {
        var m = VideoLink().Match(text.Trim());
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>A YouTube, SoundCloud, Bandcamp or Spotify link (a song, a playlist or an album).</summary>
    public static bool IsLink(string text) => LinkSource(text) is not null;

    /// <summary>"youtube", "soundcloud", "bandcamp" or "spotify" for a link to one of them, else null.</summary>
    public static string? LinkSource(string text)
    {
        text = text.Trim();
        if (!Uri.TryCreate(text, UriKind.Absolute, out var u) && !Uri.TryCreate("https://" + text, UriKind.Absolute, out u)) return null;
        if (!text.Contains("://") && !text.Contains('/')) return null;
        var h = u.Host.ToLowerInvariant();
        if (h.EndsWith("youtube.com") || h == "youtu.be") return "youtube";
        if (h.EndsWith("soundcloud.com") || h == "on.soundcloud.com") return "soundcloud";
        if (h.EndsWith(".bandcamp.com") || h == "bandcamp.com") return "bandcamp";
        if (h == "open.spotify.com" || h == "spotify.link") return "spotify";
        return null;
    }

    // ---------- getting yt-dlp ----------

    /// <summary>Downloads yt-dlp from its GitHub releases (the folder build; the one-file .exe if that's missing).</summary>
    public static async Task Install(IProgress<string>? progress = null, CancellationToken cancel = default)
    {
        var tools = Paths.Tools;
        try
        {
            progress?.Report("Downloading yt-dlp…");
            var zip = Path.Combine(tools, "yt-dlp_win.zip.part");
            await Download("https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp_win.zip", zip, progress, cancel);
            var dest = Path.Combine(tools, "yt-dlp");
            var temp = dest + ".new";
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
            ZipFile.ExtractToDirectory(zip, temp);
            File.Delete(zip);
            // the zip may hold the files in a folder of their own
            var exe = Directory.EnumerateFiles(temp, "yt-dlp.exe", SearchOption.AllDirectories).FirstOrDefault()
                      ?? throw new IOException("yt-dlp.exe wasn't in the download.");
            var root = Path.GetDirectoryName(exe)!;
            if (Directory.Exists(dest)) Directory.Delete(dest, true);
            Directory.Move(root, dest);
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
        }
        catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            await Download("https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe", Path.Combine(tools, "yt-dlp.exe"), progress, cancel);
        }
        progress?.Report("yt-dlp is ready.");
    }

    private static async Task Download(string url, string path, IProgress<string>? progress, CancellationToken cancel)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        var part = path.EndsWith(".part") ? path : path + ".part";
        await using (var from = await response.Content.ReadAsStreamAsync(cancel))
        await using (var to = File.Create(part))
        {
            var buffer = new byte[81920];
            long done = 0;
            var lastReport = DateTime.MinValue;
            int n;
            while ((n = await from.ReadAsync(buffer, cancel)) > 0)
            {
                await to.WriteAsync(buffer.AsMemory(0, n), cancel);
                done += n;
                if (total > 0 && DateTime.UtcNow - lastReport > TimeSpan.FromMilliseconds(250))
                {
                    lastReport = DateTime.UtcNow;
                    progress?.Report($"Downloading yt-dlp… {done * 100 / total}%");
                }
            }
        }
        if (part != path) File.Move(part, path, overwrite: true);
    }

    /// <summary>YouTube changes often and yt-dlp follows: a newer version is fetched at most once a day, in the background.</summary>
    public static async Task UpdateIfOld()
    {
        if (Exe is not { } exe) return;
        var stamp = Path.Combine(Paths.Tools, "updated.txt");
        try
        {
            if (File.Exists(stamp) && DateTime.UtcNow - File.GetLastWriteTimeUtc(stamp) < TimeSpan.FromDays(1)) return;
        }
        catch { }
        if (!await Updating.WaitAsync(0)) return;
        try
        {
            File.WriteAllText(stamp, DateTime.UtcNow.ToString("O"));
            if (exe.Contains(Path.DirectorySeparatorChar + "yt-dlp" + Path.DirectorySeparatorChar))
            {
                // the folder build can't update itself: compare versions and fetch the new one
                var mine = (await Run(["--version"], TimeSpan.FromSeconds(30))).Trim();
                using var req = new HttpRequestMessage(HttpMethod.Head, "https://github.com/yt-dlp/yt-dlp/releases/latest");
                using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
                using var resp = await http.SendAsync(req);
                var latest = resp.Headers.Location?.ToString().Split('/').LastOrDefault();
                if (latest is { Length: > 0 } && latest != mine) await Install();
            }
            else await Run(["-U"], TimeSpan.FromMinutes(3));
        }
        catch (Exception e) { Log.Write(e, "yt-dlp update"); }
        finally { Updating.Release(); }
    }

    // ---------- searching and playing ----------

    /// <summary>
    /// Songs for a search on <paramref name="source"/> ("youtube", "soundcloud", "bandcamp" or "all"; null: the one in
    /// Settings), or the songs behind a pasted link (a song, playlist or album on any of them, or a Spotify link).
    /// </summary>
    public static async Task<List<Song>> Search(string query, int count = 20, string? source = null, CancellationToken cancel = default)
    {
        query = query.Trim();
        if (query.Length == 0) return [];
        switch (LinkSource(query))
        {
            case "soundcloud": return (await SoundCloud.Open(query, 200, cancel)).Songs;
            case "bandcamp": return (await Bandcamp.Open(query, cancel)).Songs;
            case "spotify": return (await Spotify.Open(query, cancel)).Songs;
            case "youtube":
            {
                // a video inside a playlist link plays that one video; a playlist page gives the playlist
                var target = ListLink().Match(query) is { Success: true } list && IdFromLink(query) is null
                    ? "https://www.youtube.com/playlist?list=" + list.Groups[1].Value
                    : query;
                return YouTubeEntries(await Run(["--flat-playlist", "--dump-single-json", "--no-warnings", "--playlist-end", "200", target], TimeSpan.FromSeconds(60), cancel));
            }
        }
        switch (source ?? Store.Current.SearchSource)
        {
            case "soundcloud": return await SoundCloud.Search(query, count, cancel);
            case "bandcamp": return await Bandcamp.Search(query, count, cancel);
            case "all":
            {
                // all three at once, mixed: the best of each first
                var each = count / 2 + 2;
                var tasks = new[] { Search(query, each, "youtube", cancel), SoundCloud.Search(query, each, cancel), Bandcamp.Search(query, Math.Min(each, 10), cancel) };
                try { await Task.WhenAll(tasks); } catch when (tasks.Any(t => t.IsCompletedSuccessfully)) { }
                var lists = tasks.Where(t => t.IsCompletedSuccessfully).Select(t => t.Result).ToList();
                var mixed = new List<Song>();
                for (var i = 0; mixed.Count < count && lists.Any(l => i < l.Count); i++)
                    foreach (var l in lists) if (i < l.Count && mixed.Count < count) mixed.Add(l[i]);
                return mixed;
            }
            default:
                return YouTubeEntries(await Run(["--flat-playlist", "--dump-single-json", "--no-warnings", "--playlist-end", "200", $"ytsearch{count}:{query}"], TimeSpan.FromSeconds(60), cancel));
        }
    }

    private static List<Song> YouTubeEntries(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return Entries(doc.RootElement);
    }

    /// <summary>The songs in yt-dlp's answer: a list's entries (each once with <paramref name="distinct"/>), or the one song.</summary>
    internal static List<Song> Entries(JsonElement root, bool distinct = false)
    {
        var songs = new List<Song>();
        var ids = distinct ? new HashSet<string>() : null;
        if (root.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in entries.EnumerateArray())
                if (e.ValueKind == JsonValueKind.Object && FromJson(e) is { } s && (ids is null || ids.Add(s.Id))) songs.Add(s);
        }
        else if (FromJson(root) is { } one) songs.Add(one);
        return songs;
    }

    /// <summary>
    /// A playlist or album link's own address (a YouTube playlist, SoundCloud set, Bandcamp album, Spotify playlist or
    /// album), or null when it's not one.
    /// </summary>
    public static string? ListUrl(string text)
    {
        text = text.Trim();
        switch (LinkSource(text))
        {
            case "youtube":
                return ListLink().Match(text) is { Success: true } m && !m.Groups[1].Value.StartsWith("RD", StringComparison.Ordinal)
                    ? "https://www.youtube.com/playlist?list=" + m.Groups[1].Value : null;
            case "soundcloud":
            {
                var u = new Uri(text.Contains("://") ? text : "https://" + text);
                var parts = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
                return parts.Length == 3 && parts[1] == "sets" ? $"https://soundcloud.com/{parts[0]}/sets/{parts[2]}" : null;
            }
            case "bandcamp":
            {
                var u = new Uri(text.Contains("://") ? text : "https://" + text);
                var parts = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
                return parts.Length == 2 && parts[0] == "album" ? $"https://{u.Host.ToLowerInvariant()}/album/{parts[1]}" : null;
            }
            case "spotify":
                return Spotify.Parse(text) is { Kind: "playlist" or "album" } sp ? $"https://open.spotify.com/{sp.Kind}/{sp.Id}" : null;
        }
        return null;
    }

    /// <summary>A playlist or album on any source: its title and songs (up to 1000).</summary>
    public static async Task<(string Title, List<Song> Songs)> List(string link, CancellationToken cancel = default)
    {
        var url = ListUrl(link) ?? throw new ArgumentException("That isn't a playlist or album link.");
        switch (LinkSource(url))
        {
            case "soundcloud": return await SoundCloud.Open(url, 1000, cancel);
            case "bandcamp": { var (t, songs, _) = await Bandcamp.Open(url, cancel); return (t, songs); }
            case "spotify": return await Spotify.Open(url, cancel);
        }
        var json = await Run(["--flat-playlist", "--dump-single-json", "--no-warnings", "--playlist-end", "1000", url], TimeSpan.FromSeconds(120), cancel);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var list = new List<Song>();
        if (root.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
            foreach (var e in entries.EnumerateArray())
                if (FromJson(e) is { } s && list.All(x => x.Id != s.Id)) list.Add(s);
        var title = root.TryGetProperty("title", out var tt) ? tt.GetString() ?? "" : "";
        return (title, list);
    }

    /// <summary>YouTube's mix (radio) for a video: songs like it, the video itself left out.</summary>
    public static async Task<List<Song>> Mix(string id, CancellationToken cancel = default)
    {
        var json = await Run(["--flat-playlist", "--dump-single-json", "--no-warnings", "--playlist-end", "40", $"https://www.youtube.com/watch?v={id}&list=RD{id}"], TimeSpan.FromSeconds(60), cancel);
        using var doc = JsonDocument.Parse(json);
        var songs = new List<Song>();
        if (doc.RootElement.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
            foreach (var e in entries.EnumerateArray())
                if (FromJson(e) is { } s && s.StreamId != id) songs.Add(s);
        return songs;
    }

    /// <summary>A search result: "Artist - Title" names are split; otherwise the channel is the artist.</summary>
    internal static Song? FromJson(JsonElement e)
    {
        string? songId = null;
        foreach (var key in new[] { "webpage_url", "url" })
            if (e.TryGetProperty(key, out var u) && u.ValueKind == JsonValueKind.String && SongIdFromLink(u.GetString()!) is { } found) { songId = found; break; }
        var id = e.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() : null;
        if (songId is null && id is { Length: 11 }) songId = Prefix + id;
        if (songId is null) return null;
        var rawTitle = e.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
        if (rawTitle is "[Private video]" or "[Deleted video]") return null;
        var channel = "";
        foreach (var key in new[] { "artist", "creator", "channel", "uploader" })
            if (e.TryGetProperty(key, out var c) && c.ValueKind == JsonValueKind.String && c.GetString() is { Length: > 0 } v) { channel = v; break; }
        channel = channel.EndsWith(" - Topic", StringComparison.Ordinal) ? channel[..^8] : channel;
        var seconds = e.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : 0;
        var (artist, title) = Playlists.SplitName(rawTitle);
        if (artist.Length == 0) artist = channel;
        var album = e.TryGetProperty("album", out var al) && al.ValueKind == JsonValueKind.String ? al.GetString() ?? "" : "";
        return new Song { Id = songId, Title = CleanTitle(title), Artist = artist, Album = songId.StartsWith(Prefix, StringComparison.Ordinal) ? "" : album, Seconds = seconds, AddedUtc = DateTime.UtcNow };
    }

    /// <summary>"(Official Music Video)" and the like are dropped from titles.</summary>
    internal static string CleanTitle(string title)
    {
        var cleaned = Regex.Replace(title, @"\s*[\(\[](official\s*)?(music\s*|lyric\s*|lyrics\s*|audio\s*|video\s*|visualizer\s*|hd\s*|4k\s*|hq\s*)+[\)\]]", "", RegexOptions.IgnoreCase).Trim();
        return cleaned.Length > 0 ? cleaned : title;
    }

    /// <summary>yt-dlp formats for the streaming quality: Windows plays YouTube's Opus (.webm) and AAC (.m4a) itself.</summary>
    public static string StreamFormat => Store.Current.StreamQuality switch
    {
        "saver" => "250/249/139/bestaudio[ext=m4a]/bestaudio",
        "best" => "251/bestaudio[ext=m4a]/bestaudio[acodec^=mp4a]/bestaudio",
        _ => "bestaudio[ext=m4a]/bestaudio[acodec^=mp4a]/best[ext=mp4][acodec^=mp4a]"
    };

    /// <summary>
    /// Downloads: best = YouTube's Opus (saved as .opus, see <see cref="OggOpus"/>), normal = AAC .m4a, small = AAC about
    /// 50 kbps. Best falls back to AAC when a video has no Opus.
    /// </summary>
    public static string DownloadFormat => Store.Current.DownloadQuality switch
    {
        "small" => "139/bestaudio[ext=m4a][abr<80]/bestaudio[ext=m4a]/bestaudio[acodec^=mp4a]",
        "normal" => AacDownloadFormat,
        _ => "251/bestaudio[ext=webm][acodec=opus]/" + AacDownloadFormat
    };

    public const string AacDownloadFormat = "140/bestaudio[ext=m4a]/bestaudio[acodec^=mp4a]";

    /// <summary>
    /// The audio's address for a video, in the streaming quality (or [format]). Addresses last about six hours: they're kept
    /// for four.
    /// </summary>
    public static async Task<string> AudioUrl(string id, string? format = null, CancellationToken cancel = default)
    {
        if (id.StartsWith(SpotifyPrefix, StringComparison.Ordinal)) throw new InvalidOperationException("A Spotify song plays from its match (Spotify.Match).");
        if (id.StartsWith(BandcampPrefix, StringComparison.Ordinal)) return Recall(id, "mp3") ?? await Bandcamp.AudioUrl(id, cancel);
        if (id.StartsWith(SoundCloudPrefix, StringComparison.Ordinal))
        {
            format ??= SoundCloud.Format(download: false);
            if (Recall(id, format) is { } known) return known;
            var got = (await Run(["-f", format, "-g", "--no-playlist", "--no-warnings", Link(id)], TimeSpan.FromSeconds(60), cancel))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault(l => l.StartsWith("http", StringComparison.Ordinal))
                ?? throw new IOException("SoundCloud didn't give an address for this song.");
            Remember(id, format, got, TimeSpan.FromMinutes(50));
            return got;
        }
        format ??= StreamFormat;
        var key = id + "|" + format;
        Task<string> asking;
        lock (Resolved)
        {
            if (Resolved.TryGetValue(key, out var r) && r.Until > DateTime.UtcNow) return r.Url;
            // already being asked (looked up ahead, see Warm): wait for that answer instead of asking yt-dlp twice
            if (!Asking.TryGetValue(key, out asking!)) Asking[key] = asking = Ask(id, format, key);
        }
        return await asking.WaitAsync(cancel);
    }

    private static readonly Dictionary<string, Task<string>> Asking = [];

    private static async Task<string> Ask(string id, string format, string key)
    {
        try
        {
            var output = await Run(["-f", format, "-g", "--no-playlist", "--no-warnings", Link(id)], TimeSpan.FromSeconds(60), CancellationToken.None);
            var url = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault(l => l.StartsWith("http", StringComparison.Ordinal))
                      ?? throw new IOException("YouTube didn't give an address for this song.");
            url = await Reachable(url, CancellationToken.None);
            lock (Resolved) Resolved[key] = (url, DateTime.UtcNow.AddHours(4));
            return url;
        }
        finally
        {
            lock (Resolved) Asking.Remove(key);
        }
    }

    private static readonly SemaphoreSlim Warming = new(3, 3);

    /// <summary>
    /// Looks up a streamed song's address ahead (a search's first results, a song the pointer rests on): yt-dlp takes a few
    /// seconds, so the song starts that much sooner when it's played. Three at a time, and more are dropped, not queued (a pointer
    /// moving down a long list would line up a yt-dlp run per song); failures are left for the real play.
    /// </summary>
    public static void Warm(Song song)
    {
        if (!Ready || !song.IsYouTube || Downloads.FileFor(song) is { } saved && File.Exists(saved)) return;
        var key = song.StreamId + "|" + StreamFormat;
        lock (Resolved)
            if (Asking.ContainsKey(key) || Resolved.TryGetValue(key, out var r) && r.Until > DateTime.UtcNow) return;
        if (!Warming.Wait(0)) return;
        _ = Task.Run(async () =>
        {
            try { await AudioUrl(song.StreamId); }
            catch { }
            finally { Warming.Release(); }
        });
    }

    private static readonly HttpClient Probe = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(4) }) { Timeout = TimeSpan.FromSeconds(8) };

    /// <summary>
    /// The servers that can give a song: the one in its address, then the backups YouTube lists in it ("mn"). The first is
    /// often a cache server at the internet provider, and one that's down never answers.
    /// </summary>
    internal static List<string> Servers(string url)
    {
        var list = new List<string> { url };
        var m = Regex.Match(url, @"^https://rr(\d+)---([a-z0-9-]+)\.googlevideo\.com/");
        var mn = Regex.Match(url, @"[?&]mn=([^&]+)");
        if (!m.Success || !mn.Success) return list;
        foreach (var name in Uri.UnescapeDataString(mn.Groups[1].Value).Split(','))
            if (name.Length > 0 && name != m.Groups[2].Value)
                list.Add($"https://rr{m.Groups[1].Value}---{name}.googlevideo.com/" + url[m.Length..]);
        return list;
    }

    /// <summary>The song's address on a server that answers (the first one when none does: the error then says why).</summary>
    private static async Task<string> Reachable(string url, CancellationToken cancel)
    {
        foreach (var candidate in Servers(url))
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, candidate);
                req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 0);
                using var res = await Probe.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancel);
                if (res.IsSuccessStatusCode)
                {
                    if (candidate != url) Log.Write($"YouTube's server for this song didn't answer; using its backup {new Uri(candidate).Host}");
                    return candidate;
                }
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !cancel.IsCancellationRequested) { }
        }
        return url;
    }

    /// <summary>Keeps an audio address for a while (<see cref="Recall"/> gives it back).</summary>
    internal static void Remember(string id, string format, string url, TimeSpan time)
    {
        lock (Resolved) Resolved[id + "|" + format] = (url, DateTime.UtcNow + time);
    }

    internal static string? Recall(string id, string format)
    {
        lock (Resolved) return Resolved.TryGetValue(id + "|" + format, out var r) && r.Until > DateTime.UtcNow ? r.Url : null;
    }

    /// <summary>yt-dlp for the other sources.</summary>
    internal static Task<string> RunTool(string[] args, TimeSpan timeout, CancellationToken cancel) => Run(args, timeout, cancel);

    private static readonly HttpClient Pages = new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>
    /// A streamed song's picture: (bytes, whether it's a video frame to crop to its middle square). YouTube's thumbnail;
    /// SoundCloud's and Spotify's from their public link previews (oEmbed); Bandcamp's from the song's page.
    /// </summary>
    public static async Task<(byte[] Bytes, bool Crop)?> Cover(Song song)
    {
        try
        {
            var id = song.StreamId;
            string? url = id.StartsWith(SoundCloudPrefix, StringComparison.Ordinal) ? await OEmbed("https://soundcloud.com/oembed?format=json&url=" + Uri.EscapeDataString(Link(id)))
                : id.StartsWith(SpotifyPrefix, StringComparison.Ordinal) ? await OEmbed("https://open.spotify.com/oembed?url=" + Uri.EscapeDataString(Link(id)))
                : id.StartsWith(BandcampPrefix, StringComparison.Ordinal) ? await Bandcamp.CoverUrl(id)
                : null;
            if (url is not null) return (await Pages.GetByteArrayAsync(url), false);
            if (id.StartsWith(SoundCloudPrefix, StringComparison.Ordinal) || id.StartsWith(SpotifyPrefix, StringComparison.Ordinal) || id.StartsWith(BandcampPrefix, StringComparison.Ordinal)) return null;
            return (await Pages.GetByteArrayAsync($"https://i.ytimg.com/vi/{id}/hqdefault.jpg"), true);
        }
        catch { return null; }
    }

    private static async Task<string?> OEmbed(string url)
    {
        using var doc = JsonDocument.Parse(await Pages.GetStringAsync(url));
        return doc.RootElement.TryGetProperty("thumbnail_url", out var t) ? t.GetString() : null;
    }

    /// <summary>Forgets an address that stopped working (it's asked for again next time).</summary>
    public static void Forget(string id)
    {
        lock (Resolved)
            foreach (var key in Resolved.Keys.Where(k => k.StartsWith(id + "|", StringComparison.Ordinal)).ToList()) Resolved.Remove(key);
    }

    /// <summary>Runs yt-dlp and returns what it printed; its error message when it fails.</summary>
    private static async Task<string> Run(string[] args, TimeSpan timeout, CancellationToken cancel = default)
    {
        var exe = Exe ?? throw new InvalidOperationException("Streaming isn't turned on yet (Stream page).");
        var info = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Paths.Tools
        };
        info.ArgumentList.Add("--encoding");
        info.ArgumentList.Add("utf-8");
        info.ArgumentList.Add("--no-config");
        foreach (var a in args) info.ArgumentList.Add(a);
        info.Environment["PYTHONUTF8"] = "1";
        using var p = Process.Start(info) ?? throw new IOException("yt-dlp didn't start.");
        var stdout = p.StandardOutput.ReadToEndAsync(cancel);
        var stderr = p.StandardError.ReadToEndAsync(cancel);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(timeout);
        try { await p.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            if (cancel.IsCancellationRequested) throw;
            throw new TimeoutException("The site took too long to answer.");
        }
        var output = await stdout;
        if (p.ExitCode != 0 && output.Trim().Length == 0)
        {
            var err = (await stderr).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .LastOrDefault(l => l.StartsWith("ERROR", StringComparison.Ordinal)) ?? "yt-dlp stopped with code " + p.ExitCode;
            throw new IOException(err.Replace("ERROR: ", "").Replace("[youtube] ", ""));
        }
        return output;
    }
}
