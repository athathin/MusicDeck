using System.IO;
using System.Text.Json;

namespace MusicDeck.Services;

/// <summary>
/// A song: a file in the music folder, or a stream (Id "yt:&lt;video id&gt;", "sc:", "bc:" or "sp:", played from YouTube, SoundCloud, Bandcamp or a Spotify match without being saved).
/// </summary>
internal sealed record Song
{
    /// <summary>The file's full path, or "yt:&lt;id&gt;".</summary>
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string Album { get; init; } = "";
    public int TrackNo { get; init; }
    public int Year { get; init; }
    public string Genre { get; init; } = "";
    public double Seconds { get; init; }
    public DateTime AddedUtc { get; init; }
    public long Size { get; init; }
    public long Mtime { get; init; }

    public bool IsStream => Streaming.IsStreamId(Id);
    /// <summary>A YouTube song's video id; the whole id ("sc:…", "bc:…", "sp:…") for the other sources; "" for files.</summary>
    public string StreamId => Id.StartsWith(Streaming.Prefix, StringComparison.Ordinal) ? Id[Streaming.Prefix.Length..] : IsStream ? Id : "";
    public bool IsYouTube => Id.StartsWith(Streaming.Prefix, StringComparison.Ordinal);
    /// <summary>"YouTube", "SoundCloud", "Bandcamp" or "Spotify" (streams only).</summary>
    public string SourceName => Streaming.SourceName(Id);

    /// <summary>The same song whichever device or folder it's in: plays and favorites are kept under this.</summary>
    public string Key => IsStream ? Id : NameKey;

    /// <summary>Artist and title, for a stream too: finds your own copy of a YouTube song.</summary>
    public string NameKey => KeyOf(Artist, Title);

    /// <summary>The <see cref="NameKey"/> of a song known by its artist and title (history, skips).</summary>
    public static string KeyOf(string artist, string title) => (artist + "|" + title).ToLowerInvariant();

    public string ArtistOrUnknown => Artist.Length > 0 ? Artist : "Unknown artist";
    public string AlbumOrUnknown => Album.Length > 0 ? Album : "Unknown album";
}

/// <summary>The songs in the music folder: read once with their tags, kept in library.json, and read again only when a file changes.</summary>
internal static class Library
{
    public static readonly string[] Extensions = [".mp3", ".flac", ".m4a", ".aac", ".wav", ".wma", ".ogg", ".opus", ".aiff", ".aif", ".mp4"];

    private static readonly object Gate = new();
    private static Dictionary<string, Song>? _songs;
    private static FileSystemWatcher? _watcher;
    private static System.Threading.Timer? _settle;
    private static int _scanning;

    /// <summary>Songs were added, changed or removed (any thread).</summary>
    public static event Action? Changed;

    public static bool Scanning => _scanning > 0;

    public static List<Song> All()
    {
        lock (Gate) return [.. Load().Values];
    }

    public static int Count
    {
        get { lock (Gate) return Load().Count; }
    }

    /// <summary>Your songs by artist and title (the first of each), to find a song another device or a stream names.</summary>
    public static Dictionary<string, Song> ByName()
    {
        lock (Gate)
        {
            var byName = new Dictionary<string, Song>();
            foreach (var s in Load().Values) byName.TryAdd(s.NameKey, s);
            return byName;
        }
    }

    public static Song? Get(string path)
    {
        lock (Gate) return Load().TryGetValue(path, out var s) ? s : null;
    }

    public static bool IsAudio(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, Song> Load()
    {
        if (_songs is not null) return _songs;
        _songs = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(Paths.Library))
                foreach (var s in DeckUpdates.SafeFile.Load(Paths.Library, f => JsonSerializer.Deserialize<List<Song>>(File.ReadAllText(f))) ?? [])
                    _songs[s.Id] = s;
        }
        catch (Exception e) { Log.Write(e, "Library"); }
        return _songs;
    }

    /// <summary>Forgets what was read (tests switch the data folder).</summary>
    internal static void Reset()
    {
        lock (Gate) _songs = null;
    }

    /// <summary>
    /// Looks through the music folder: new and changed files are read, gone ones dropped. Runs on the calling thread
    /// (call it from a background one); a second call while one runs does nothing.
    /// </summary>
    public static void Scan()
    {
        if (Interlocked.Increment(ref _scanning) > 1) { Interlocked.Decrement(ref _scanning); return; }
        try
        {
            Changed?.Invoke();
            var root = Store.Current.MusicPath;
            Dictionary<string, Song> known;
            lock (Gate) known = new(Load(), StringComparer.OrdinalIgnoreCase);
            var found = new Dictionary<string, Song>(StringComparer.OrdinalIgnoreCase);
            var changed = false;
            if (Directory.Exists(root))
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
                foreach (var path in Directory.EnumerateFiles(root, "*", options))
                {
                    // dot names: downloads on their way (".pending-"), MusicDeck's own .musicdeck folder, other apps' bookkeeping
                    if (!IsAudio(path) || Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar).Any(p => p.StartsWith('.'))) continue;
                    try
                    {
                        var info = new FileInfo(path);
                        var mtime = new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds();
                        if (known.TryGetValue(path, out var old) && old.Size == info.Length && old.Mtime == mtime)
                        {
                            found[path] = old;
                            continue;
                        }
                        found[path] = Read(path, info, mtime, old?.AddedUtc);
                        changed = true;
                    }
                    catch (Exception e) { Log.Write($"Library: {path}: {e.Message}"); }
                }
            }
            if (found.Count != known.Count) changed = true;
            if (!changed) return;
            lock (Gate)
            {
                _songs = found;
                try { Paths.WriteAtomic(Paths.Library, JsonSerializer.Serialize(found.Values.ToList())); }
                catch (Exception e) { Log.Write(e, "Library save"); }
            }
        }
        finally
        {
            Interlocked.Decrement(ref _scanning);
            Changed?.Invoke();
        }
    }

    /// <summary>A song's tags (title from the file name when it has none, "Artist - Title" names split).</summary>
    public static Song Read(string path, FileInfo? info = null, long? mtime = null, DateTime? added = null)
    {
        info ??= new FileInfo(path);
        mtime ??= new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds();
        string title = "", artist = "", album = "", genre = "";
        int track = 0, year = 0;
        double seconds = 0;
        try
        {
            using var file = TagLib.File.Create(path);
            var t = file.Tag;
            title = t.Title?.Trim() ?? "";
            artist = (t.FirstPerformer ?? t.FirstAlbumArtist ?? "").Trim();
            album = t.Album?.Trim() ?? "";
            genre = t.FirstGenre?.Trim() ?? "";
            track = (int)t.Track;
            year = (int)t.Year;
            seconds = file.Properties?.Duration.TotalSeconds ?? 0;
        }
        catch (Exception e) when (e is TagLib.CorruptFileException or TagLib.UnsupportedFormatException or IOException) { }
        // downloaders often put the page's address in the album or the comment fields: that's no album
        if (album.Contains("://", StringComparison.Ordinal) || album.StartsWith("www.", StringComparison.OrdinalIgnoreCase) || album.Contains("youtube.com", StringComparison.OrdinalIgnoreCase)) album = "";
        if (title.Length == 0)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            var dash = name.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0 && artist.Length == 0)
            {
                artist = name[..dash].Trim();
                title = name[(dash + 3)..].Trim();
            }
            else title = name;
        }
        return new Song
        {
            Id = path, Title = title, Artist = artist, Album = album, Genre = genre, TrackNo = track, Year = year, Seconds = seconds,
            Size = info.Length, Mtime = mtime.Value, AddedUtc = added ?? (info.CreationTimeUtc < info.LastWriteTimeUtc ? info.CreationTimeUtc : info.LastWriteTimeUtc)
        };
    }

    /// <summary>The cover picture stored in the song, if it has one.</summary>
    public static byte[]? Cover(Song song)
    {
        if (song.IsStream) return null;
        try
        {
            using var file = TagLib.File.Create(song.Id);
            var pic = file.Tag.Pictures?.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover) ?? file.Tag.Pictures?.FirstOrDefault();
            if (pic?.Data?.Data is { Length: > 0 } data) return data;
        }
        catch { }
        // a cover.jpg / folder.jpg next to it
        var dir = Path.GetDirectoryName(song.Id);
        if (dir is null) return null;
        foreach (var name in new[] { "cover.jpg", "folder.jpg", "cover.png", "front.jpg", "album.jpg" })
        {
            var p = Path.Combine(dir, name);
            try { if (File.Exists(p)) return File.ReadAllBytes(p); }
            catch { }
        }
        return null;
    }

    /// <summary>
    /// Who made the song, from its tags: songwriter, lyricist, producer, remixer, conductor, label, copyright (ID3 frames,
    /// Vorbis comments and iTunes atoms; the phone's <c>data/Credits.kt</c> reads the same). Empty for streams.
    /// </summary>
    public static List<(string Role, string Names)> Credits(Song song)
    {
        if (song.IsStream || !File.Exists(song.Id)) return [];
        // the Now playing column asks again whenever it's drawn: the last song's answer is kept until its file changes
        var key = song.Id + "|" + File.GetLastWriteTimeUtc(song.Id).Ticks;
        if (_lastCredits is { } last && last.Key == key) return last.Credits;
        var list = ReadCredits(song.Id);
        _lastCredits = (key, list);
        return list;
    }

    private static (string Key, List<(string Role, string Names)> Credits)? _lastCredits;

    private static List<(string Role, string Names)> ReadCredits(string path)
    {
        var list = new List<(string, string)>();
        try
        {
            using var file = TagLib.File.Create(path);
            var id3 = file.GetTag(TagLib.TagTypes.Id3v2) as TagLib.Id3v2.Tag;
            var xiph = file.GetTag(TagLib.TagTypes.Xiph) as TagLib.Ogg.XiphComment;
            var apple = file.GetTag(TagLib.TagTypes.Apple) as TagLib.Mpeg4.AppleTag;
            string? Named(string? frame, string field)
            {
                string? v = null;
                if (id3 is not null && frame is not null)
                    v = TagLib.Id3v2.TextInformationFrame.Get(id3, TagLib.ByteVector.FromString(frame, TagLib.StringType.Latin1), false)?.Text is { Length: > 0 } t ? string.Join(", ", t) : null;
                if (v is null && id3 is not null) v = TagLib.Id3v2.UserTextInformationFrame.Get(id3, field, false)?.Text is { Length: > 0 } u ? string.Join(", ", u) : null;
                v ??= xiph?.GetField(field) is { Length: > 0 } x ? string.Join(", ", x) : null;
                v ??= apple?.GetDashBox("com.apple.iTunes", field) is { Length: > 0 } a ? a : null;
                return string.IsNullOrWhiteSpace(v) ? null : v.Trim();
            }
            // ID3's "involved people" list: role, name, role, name…
            string? Involved(string role)
            {
                if (id3 is null) return null;
                foreach (var key in new[] { "TIPL", "IPLS" })
                    if (TagLib.Id3v2.TextInformationFrame.Get(id3, TagLib.ByteVector.FromString(key, TagLib.StringType.Latin1), false)?.Text is { Length: > 1 } p)
                    {
                        var names = Enumerable.Range(0, p.Length / 2).Where(i => p[i * 2].Equals(role, StringComparison.OrdinalIgnoreCase)).Select(i => p[i * 2 + 1]).ToList();
                        if (names.Count > 0) return string.Join(", ", names);
                    }
                return null;
            }
            void Add(string role, string? names) { if (!string.IsNullOrWhiteSpace(names)) list.Add((role, names.Trim())); }
            var tag = file.Tag;
            Add("Written by", tag.Composers is { Length: > 0 } c ? string.Join(", ", c) : null);
            Add("Lyrics by", Named("TEXT", "LYRICIST"));
            Add("Produced by", Involved("producer") ?? Named(null, "PRODUCER"));
            Add("Remixed by", tag.RemixedBy ?? Named("TPE4", "REMIXER"));
            Add("Conductor", tag.Conductor);
            Add("Label", tag.Publisher ?? Named("TPUB", "LABEL") ?? xiph?.GetFirstField("ORGANIZATION"));
            Add("Copyright", tag.Copyright);
        }
        catch (Exception e) when (e is IOException or TagLib.CorruptFileException or TagLib.UnsupportedFormatException or UnauthorizedAccessException) { }
        return list;
    }

    /// <summary>Watches the music folder: changes (SyncDeck bringing songs from the phone, say) are read in after a quiet moment.</summary>
    public static void Watch()
    {
        StopWatching();
        var root = Store.Current.MusicPath;
        if (!Directory.Exists(root)) return;
        try
        {
            _settle = new System.Threading.Timer(_ => Task.Run(Scan), null, Timeout.Infinite, Timeout.Infinite);
            _watcher = new FileSystemWatcher(root) { IncludeSubdirectories = true, InternalBufferSize = 64 * 1024 };
            void Poke(object? _, FileSystemEventArgs e)
            {
                if (Directory.Exists(e.FullPath) || IsAudio(e.FullPath) || e is RenamedEventArgs) _settle?.Change(2500, Timeout.Infinite);
            }
            _watcher.Created += Poke;
            _watcher.Changed += Poke;
            _watcher.Deleted += Poke;
            _watcher.Renamed += (s, e) => Poke(s, e);
            _watcher.Error += (_, _) => _settle?.Change(2500, Timeout.Infinite);
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception e) { Log.Write(e, "Library watcher"); }
    }

    public static void StopWatching()
    {
        _watcher?.Dispose();
        _watcher = null;
        _settle?.Dispose();
        _settle = null;
    }
}
