using System.IO;
using System.Text;
using System.Text.Json;

namespace MusicDeck.Services;

/// <summary>How often and when each song was played (this PC only), under <see cref="Song.Key"/>.</summary>
internal static class Stats
{
    internal sealed class Entry
    {
        public int Plays { get; set; }
        public DateTime LastUtc { get; set; }
    }

    private static readonly object Gate = new();
    private static Dictionary<string, Entry>? _all;

    public static event Action? Changed;

    private static Dictionary<string, Entry> Load()
    {
        if (_all is not null) return _all;
        try
        {
            _all = File.Exists(Paths.Stats)
                ? DeckUpdates.SafeFile.Load(Paths.Stats, f => JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(f))) ?? []
                : [];
        }
        catch (Exception e)
        {
            Log.Write(e, "Stats");
            _all = [];
        }
        return _all;
    }

    internal static void Reset() { lock (Gate) _all = null; }

    public static Entry Of(Song song)
    {
        lock (Gate) return Load().TryGetValue(song.Key, out var e) ? new Entry { Plays = e.Plays, LastUtc = e.LastUtc } : new Entry();
    }

    public static void Played(Song song)
    {
        lock (Gate)
        {
            var all = Load();
            if (!all.TryGetValue(song.Key, out var e)) all[song.Key] = e = new Entry();
            e.Plays++;
            e.LastUtc = DateTime.UtcNow;
            try { Paths.WriteAtomic(Paths.Stats, JsonSerializer.Serialize(all)); }
            catch (Exception ex) { Log.Write(ex, "Stats save"); }
        }
        Changed?.Invoke();
    }
}

/// <summary>A playlist: an .m3u8 file in the music folder's Playlists folder (the phone app reads and writes the same files).</summary>
internal sealed class Playlist
{
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public List<Song> Songs { get; init; } = [];
    /// <summary>Most played, recently added and the like: worked out, not saved.</summary>
    public bool Smart { get; init; }
    /// <summary>One of your own smart playlists (<see cref="SmartLists"/>): its rules; null for the others.</summary>
    public SmartRules? Rules { get; init; }
    public string Glyph { get; init; } = "";
    public string Note { get; init; } = "";
    /// <summary>The YouTube playlist this one follows (imported), or null.</summary>
    public string? Source { get; init; }
    /// <summary>The YouTube songs the followed playlist had at the last update (so removed ones aren't added again).</summary>
    public HashSet<string> Seen { get; init; } = [];
    /// <summary>The folder it's grouped under ("" for none): a <c>#MUSICDECK-FOLDER:</c> line, so the phone groups it the same.</summary>
    public string Folder { get; init; } = "";
}

internal static class Playlists
{
    public const string FavoritesName = "Favorites";
    private static readonly object Gate = new();
    private static FileSystemWatcher? _watcher;
    private static System.Threading.Timer? _settle;

    /// <summary>A playlist file changed (here, or brought by SyncDeck from the phone).</summary>
    public static event Action? Changed;

    public static string Folder => System.IO.Path.Combine(Store.Current.MusicPath, "Playlists");

    private static string FileOf(string name) => System.IO.Path.Combine(Folder, name + ".m3u8");

    /// <summary>The playlists the user made, by name (Favorites first).</summary>
    public static List<Playlist> All()
    {
        var list = new List<Playlist>();
        if (!Directory.Exists(Folder)) return list;
        foreach (var path in Directory.EnumerateFiles(Folder, "*.m3u*"))
        {
            var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            if (ext is not (".m3u8" or ".m3u")) continue;
            try { list.Add(Read(path)); }
            catch (Exception e) { Log.Write($"Playlist {path}: {e.Message}"); }
        }
        return [.. list.OrderBy(p => p.Name == FavoritesName ? 0 : 1).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public static Playlist? Get(string name) => File.Exists(FileOf(name)) ? Read(FileOf(name)) : null;

    /// <summary>
    /// Reads an .m3u8: "#EXTINF:seconds,Artist - Title" lines name the next entry; entries are paths (relative to the
    /// playlist, either slash) or YouTube, SoundCloud, Bandcamp or Spotify links for streamed songs.
    /// </summary>
    public static Playlist Read(string path)
    {
        var dir = System.IO.Path.GetDirectoryName(path)!;
        var songs = new List<Song>();
        string? extTitle = null, source = null;
        var folder = "";
        var seen = new HashSet<string>();
        double extSeconds = 0;
        var lines = File.ReadAllLines(path, System.IO.Path.GetExtension(path).Equals(".m3u", StringComparison.OrdinalIgnoreCase) ? Encoding.Latin1 : Encoding.UTF8);
        foreach (var raw in lines)
        {
            var line = raw.Trim().TrimStart('﻿');
            if (line.Length == 0) continue;
            if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                var comma = line.IndexOf(',');
                if (comma > 0)
                {
                    double.TryParse(line[8..comma], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out extSeconds);
                    extTitle = line[(comma + 1)..].Trim();
                }
                continue;
            }
            if (line.StartsWith(SourceTag, StringComparison.Ordinal)) { source = line[SourceTag.Length..].Trim(); continue; }
            if (line.StartsWith(FolderTag, StringComparison.Ordinal)) { folder = line[FolderTag.Length..].Trim(); continue; }
            if (line.StartsWith(SeenTag, StringComparison.Ordinal))
            {
                foreach (var seenId in line[SeenTag.Length..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) seen.Add(seenId);
                continue;
            }
            if (line.StartsWith('#')) continue;
            if (Streaming.SongIdFromLink(line) is { } id)
            {
                var (artist, title) = SplitName(extTitle ?? id);
                songs.Add(new Song { Id = id, Title = title, Artist = artist, Seconds = Math.Max(0, extSeconds) });
            }
            else
            {
                string full;
                try { full = System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, line.Replace('/', System.IO.Path.DirectorySeparatorChar))); }
                catch { continue; }
                var song = Library.Get(full);
                if (song is null)
                {
                    var (artist, title) = SplitName(extTitle ?? System.IO.Path.GetFileNameWithoutExtension(full));
                    // not in the library (not synced here yet, or outside the music folder): kept, shown as missing until it
                    // is; a saved copy that's gone plays its stream again
                    song = File.Exists(full) ? Library.Read(full)
                        : SavedLinks.StreamFor(full) is { } streamId ? new Song { Id = streamId, Title = title, Artist = artist, Seconds = Math.Max(0, extSeconds) }
                        : new Song { Id = full, Title = title, Artist = artist, Seconds = Math.Max(0, extSeconds) };
                }
                songs.Add(song);
            }
            extTitle = null;
            extSeconds = 0;
        }
        return new Playlist { Name = System.IO.Path.GetFileNameWithoutExtension(path), Path = path, Songs = songs, Source = source, Seen = seen, Folder = folder, Glyph = source is not null ? "\uE8EE" : System.IO.Path.GetFileNameWithoutExtension(path) == FavoritesName ? "" : "" };
    }

    /// <summary>"Artist - Title" → (artist, title); no dash → ("", name).</summary>
    public static (string Artist, string Title) SplitName(string name)
    {
        var dash = name.IndexOf(" - ", StringComparison.Ordinal);
        return dash > 0 ? (name[..dash].Trim(), name[(dash + 3)..].Trim()) : ("", name.Trim());
    }

    /// <summary>An imported playlist's YouTube link and the songs it had (lines players skip, as comments).</summary>
    public const string SourceTag = "#MUSICDECK-SOURCE:", SeenTag = "#MUSICDECK-SEEN:";

    /// <summary>The folder a playlist is grouped under (a line players skip).</summary>
    public const string FolderTag = "#MUSICDECK-FOLDER:";

    /// <summary>
    /// Writes a playlist (paths relative to the Playlists folder with forward slashes, so the phone reads the same file).
    /// An imported playlist keeps its YouTube link unless <paramref name="follow"/> gives new ones, and its folder unless
    /// <paramref name="folder"/> gives one ("" takes it out).
    /// </summary>
    public static void Write(string name, IEnumerable<Song> songs, (string Source, IEnumerable<string> Seen)? follow = null, string? folder = null)
    {
        lock (Gate) Save(name, songs, follow, folder);
        Changed?.Invoke();
    }

    /// <summary>
    /// Changes a playlist's songs, read and written in one go: a download finishing while you edit (it puts its file into the
    /// playlists, on its own thread) neither undoes the edit nor is undone by it. Null from <paramref name="change"/> = nothing to do.
    /// </summary>
    private static void Edit(string name, Func<List<Song>, IEnumerable<Song>?> change, string? folder = null)
    {
        lock (Gate)
        {
            if (change(Get(name)?.Songs ?? []) is not { } songs) return;
            Save(name, songs, null, folder);
        }
        Changed?.Invoke();
    }

    /// <summary>The work of <see cref="Write"/>, inside the lock.</summary>
    private static void Save(string name, IEnumerable<Song> songs, (string Source, IEnumerable<string> Seen)? follow, string? folder)
    {
        Directory.CreateDirectory(Folder);
        var sb = new StringBuilder("#EXTM3U\n");
        string? source;
        IEnumerable<string> seen;
        var before = (follow is null || folder is null) && File.Exists(FileOf(name)) ? Read(FileOf(name)) : null;
        if (follow is { } f) (source, seen) = (f.Source, f.Seen);
        else if (before is { Source: { } old }) (source, seen) = (old, before.Seen);
        else (source, seen) = (null, []);
        folder ??= before?.Folder ?? "";
        if (folder.Length > 0) sb.Append(FolderTag).Append(folder.Replace('\n', ' ').Trim()).Append('\n');
        if (source is { Length: > 0 })
        {
            sb.Append(SourceTag).Append(source).Append('\n');
            sb.Append(SeenTag).Append(string.Join(',', seen)).Append('\n');
        }
        foreach (var s in songs)
        {
            var label = s.Artist.Length > 0 ? s.Artist + " - " + s.Title : s.Title;
            sb.Append("#EXTINF:").Append(((int)Math.Round(s.Seconds)).ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(',').Append(label.Replace('\n', ' ')).Append('\n');
            sb.Append(s.IsStream ? Streaming.Link(s.StreamId) : System.IO.Path.GetRelativePath(Folder, s.Id).Replace('\\', '/')).Append('\n');
        }
        Paths.WriteAtomic(FileOf(name), sb.ToString());
        _favorites = null;
    }

    /// <summary>A streamed song was saved: every playlist with its YouTube link gets the file instead.</summary>
    public static void ReplaceStream(string streamId, string path)
    {
        bool Is(Song s) => s.IsStream && s.StreamId == streamId;
        if (!All().Any(p => p.Songs.Any(Is))) return;
        if ((Library.Get(path) ?? Library.Read(path)) is { } file) Replace(Is, file);
    }

    /// <summary>Every playlist naming a song that <paramref name="match"/> picks names <paramref name="with"/> instead.</summary>
    public static void Replace(Func<Song, bool> match, Song with)
    {
        foreach (var list in All().Where(p => p.Songs.Any(match)))
            Edit(list.Name, songs => songs.Any(match) ? songs.Select(s => match(s) ? with : s) : null);
    }

    /// <summary>A free playlist name: <paramref name="name"/>, or with " 2", " 3"... after it.</summary>
    public static string FreeName(string name)
    {
        name = string.Concat(name.Where(c => !System.IO.Path.GetInvalidFileNameChars().Contains(c))).Trim().TrimEnd('.');
        if (name.Length == 0) name = "Playlist";
        if (name.Length > 70) name = name[..70].Trim();
        var free = name;
        for (var n = 2; Exists(free); n++) free = $"{name} {n}";
        return free;
    }

    /// <summary>Makes a playlist that follows a YouTube playlist; returns its name.</summary>
    public static async Task<string> Import(string link, CancellationToken cancel = default)
    {
        var (title, songs) = await Streaming.List(link, cancel);
        var name = FreeName(title);
        Write(name, songs, (Streaming.ListUrl(link)!, songs.Select(s => s.StreamId)));
        return name;
    }

    /// <summary>
    /// Brings an imported playlist up to date: songs new on YouTube are added at the end; songs taken off YouTube's list
    /// stay (you may have downloaded them), and songs you removed aren't added again. Returns how many were added.
    /// </summary>
    public static async Task<int> Update(string name, CancellationToken cancel = default)
    {
        if (Get(name) is not { Source: { } source } list) return 0;
        var (_, songs) = await Streaming.List(source, cancel);
        if (songs.Count == 0) return 0;   // a failed or emptied list: leave it
        var have = new HashSet<string>(list.Songs.Where(s => s.IsStream).Select(s => s.StreamId));
        var keys = new HashSet<string>(list.Songs.Select(s => s.Key));
        var added = songs.Where(s => !list.Seen.Contains(s.StreamId) && !have.Contains(s.StreamId) && !keys.Contains(s.Key)).ToList();
        lock (Gate)
        {
            var current = Get(name);   // changed meanwhile? use the newest
            if (current is null) return 0;
            Save(name, current.Songs.Concat(added), (source, current.Seen.Union(songs.Select(s => s.StreamId))), null);
        }
        Changed?.Invoke();
        return added.Count;
    }

    /// <summary>Updates every imported playlist (quietly: errors are only logged).</summary>
    public static async Task<int> UpdateAll()
    {
        var total = 0;
        foreach (var list in All().Where(l => l.Source is not null))
        {
            try { total += await Update(list.Name); }
            catch (Exception e) { Log.Write($"Updating {list.Name}: {e.Message}"); }
        }
        return total;
    }

    public static bool ValidName(string name) =>
        name.Trim().Length > 0 && name.Trim().Length <= 80 && name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) < 0 && !name.EndsWith('.');

    public static bool Exists(string name) => File.Exists(FileOf(name));

    public static void Create(string name, IEnumerable<Song>? songs = null) => Write(name.Trim(), songs ?? []);

    public static void Add(string name, IEnumerable<Song> songs) => Edit(name, current => current.Concat(songs));

    /// <summary>Takes out the songs at these places.</summary>
    public static void RemoveAt(string name, params int[] rows) => Edit(name, current =>
    {
        var before = current.Count;
        foreach (var r in rows.Distinct().OrderDescending())
            if (r >= 0 && r < current.Count) current.RemoveAt(r);
        return current.Count < before ? current : null;
    });

    public static void Move(string name, int from, int to) => Edit(name, current =>
    {
        if (from < 0 || from >= current.Count || to < 0 || to >= current.Count || from == to) return null;
        var s = current[from];
        current.RemoveAt(from);
        current.Insert(to, s);
        return current;
    });

    /// <summary>The folders playlists are grouped under, by name.</summary>
    public static List<string> Folders(IEnumerable<Playlist>? lists = null) =>
        [.. (lists ?? All()).Select(p => p.Folder).Where(f => f.Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>Puts a playlist in a folder ("" takes it out).</summary>
    public static void SetFolder(string name, string folder)
    {
        if (Exists(name)) Edit(name, songs => songs, folder.Trim());
    }

    /// <summary>Renames a folder ("" ungroups its playlists).</summary>
    public static void RenameFolder(string folder, string newName)
    {
        foreach (var p in All().Where(p => p.Folder.Equals(folder, StringComparison.CurrentCultureIgnoreCase))) SetFolder(p.Name, newName);
    }

    public static void Rename(string name, string newName)
    {
        File.Move(FileOf(name), FileOf(newName.Trim()));
        ForgetFavorites();
        Changed?.Invoke();
    }

    /// <summary>Removes a playlist file (to the Recycle Bin; the songs stay).</summary>
    public static void Delete(string name)
    {
        var path = FileOf(name);
        if (!File.Exists(path)) return;
        try { Paths.Recycle(path); }
        catch { File.Delete(path); }
        ForgetFavorites();
        Changed?.Invoke();
    }

    // ---------- favorites (a playlist like the others, so the phone shares it) ----------

    public static bool IsFavorite(Song song)
    {
        var fav = Favorites();
        return fav.Contains(song.Key);
    }

    private static HashSet<string>? _favorites;

    private static HashSet<string> Favorites()
    {
        lock (Gate)
        {
            if (_favorites is not null) return _favorites;
            try { _favorites = (Get(FavoritesName)?.Songs ?? []).Select(s => s.Key).ToHashSet(); }
            catch { _favorites = []; }
            return _favorites;
        }
    }

    public static void SetFavorite(Song song, bool on)
    {
        Edit(FavoritesName, list =>
        {
            list.RemoveAll(s => s.Key == song.Key);
            if (on) list.Add(song);
            return list;
        });
    }

    // ---------- smart lists ----------

    /// <summary>The ready-made smart lists' names (your own can't take them).</summary>
    public static readonly string[] MadeForYou = ["Most played", "Recently added", "Recently played", "Not played in a while"];

    public static List<Playlist> Smart()
    {
        var songs = Library.All();
        var withStats = songs.Select(s => (Song: s, Stat: Stats.Of(s))).ToList();
        var monthAgo = DateTime.UtcNow.AddDays(-30);
        return
        [
            new Playlist { Name = MadeForYou[0], Smart = true, Glyph = "", Note = "Your 50 most played songs",
                Songs = [.. withStats.Where(x => x.Stat.Plays > 0).OrderByDescending(x => x.Stat.Plays).ThenByDescending(x => x.Stat.LastUtc).Take(50).Select(x => x.Song)] },
            new Playlist { Name = MadeForYou[1], Smart = true, Glyph = "", Note = "Added in the last 30 days",
                Songs = [.. songs.Where(s => s.AddedUtc >= monthAgo).OrderByDescending(s => s.AddedUtc)] },
            new Playlist { Name = MadeForYou[2], Smart = true, Glyph = "", Note = "The last 50 songs you played or streamed, here or on the phone",
                Songs = RecentlyPlayed(songs, withStats) },
            new Playlist { Name = MadeForYou[3], Smart = true, Glyph = "", Note = "Never played, or not in 30 days",
                Songs = [.. withStats.Where(x => x.Stat.LastUtc < monthAgo).OrderBy(x => x.Stat.LastUtc).ThenBy(x => x.Song.Artist).Select(x => x.Song)] },
            .. Own(songs),
        ];
    }

    /// <summary>
    /// The last 50 different songs played, newest first: own songs and streams alike, on this PC or the phone (the play
    /// history both write). Own songs played before the history existed come from the play counts.
    /// </summary>
    internal static List<Song> RecentlyPlayed(List<Song> songs, List<(Song Song, Stats.Entry Stat)> withStats, int count = 50)
    {
        var byFile = new Dictionary<string, Song>(StringComparer.OrdinalIgnoreCase);
        var byName = new Dictionary<string, Song>();
        foreach (var song in songs)
        {
            byFile.TryAdd(Path.GetFileName(song.Id), song);
            byName.TryAdd(song.NameKey, song);
        }
        var picked = new List<(Song Song, DateTime At)>();
        var seen = new HashSet<string>();
        foreach (var play in History.Since(DateTime.UtcNow.AddDays(-120)).OrderByDescending(p => p.Utc))
        {
            var song = Streaming.SongIdFromLink(play.Id) is { } id
                ? new Song { Id = id, Artist = play.Artist, Title = play.Title, Album = play.Album, Seconds = play.Seconds }
                : byFile.GetValueOrDefault(play.Id) ?? byName.GetValueOrDefault(Song.KeyOf(play.Artist, play.Title));
            if (song is null || !seen.Add(song.Key)) continue;
            picked.Add((song, play.Utc));
            if (picked.Count >= count) break;
        }
        if (picked.Count < count)
            foreach (var x in withStats.Where(x => x.Stat.Plays > 0).OrderByDescending(x => x.Stat.LastUtc))
            {
                if (picked.Count >= count) break;
                if (seen.Add(x.Song.Key)) picked.Add((x.Song, x.Stat.LastUtc));
            }
        return [.. picked.OrderByDescending(x => x.At).Select(x => x.Song)];
    }

    /// <summary>Your own smart playlists, filled from your songs by their rules.</summary>
    private static IEnumerable<Playlist> Own(List<Song> songs)
    {
        var own = SmartLists.All();
        if (own.Count == 0) yield break;
        var plays = SmartLists.PlayCounts();
        var now = DateTime.UtcNow;
        foreach (var (name, rules) in own)
            yield return new Playlist { Name = name, Smart = true, Rules = rules, Glyph = "\uE71C", Note = SmartLists.Describe(rules),
                Songs = SmartLists.Apply(name, rules, songs, plays, IsFavorite, now) };
    }

    // ---------- watching ----------

    public static void Watch()
    {
        StopWatching();
        try
        {
            Directory.CreateDirectory(Folder);
            _settle = new System.Threading.Timer(_ =>
            {
                lock (Gate) _favorites = null;
                Changed?.Invoke();
            }, null, Timeout.Infinite, Timeout.Infinite);
            _watcher = new FileSystemWatcher(Folder, "*.m3u*") { EnableRaisingEvents = true };
            void Poke(object? _, FileSystemEventArgs e) => _settle?.Change(500, Timeout.Infinite);
            _watcher.Created += Poke;
            _watcher.Changed += Poke;
            _watcher.Deleted += Poke;
            _watcher.Renamed += (s, e) => Poke(s, e);
        }
        catch (Exception e) { Log.Write(e, "Playlist watcher"); }
    }

    public static void StopWatching()
    {
        _watcher?.Dispose();
        _watcher = null;
        _settle?.Dispose();
        _settle = null;
    }

    internal static void ForgetFavorites() { lock (Gate) _favorites = null; }
}
