using System.IO;
using System.Text.Json;

namespace MusicDeck.Services;

internal static class Paths
{
    /// <summary>A folder's files as of now (newest change, how many): a cache read from them is stale when this differs.</summary>
    public static (DateTime, int) Stamp(string folder, string pattern)
    {
        if (!Directory.Exists(folder)) return (DateTime.MinValue, 0);
        var files = new DirectoryInfo(folder).GetFiles(pattern);   // one read of the folder gives times and sizes
        // the sizes too: two lines added within one tick of the file clock leave the newest time as it was
        return (files.Length == 0 ? DateTime.MinValue : files.Max(f => f.LastWriteTimeUtc),
                HashCode.Combine(files.Length, files.Sum(f => f.Length)));
    }

    private static (string? Env, string Dir)? _data;

    /// <summary>%AppData%\MusicDeck, or MUSICDECK_DATA (tests). Created the first time it's asked for.</summary>
    public static string Data
    {
        get
        {
            var env = Environment.GetEnvironmentVariable("MUSICDECK_DATA");
            if (_data is { } d && d.Env == env) return d.Dir;
            var dir = string.IsNullOrWhiteSpace(env)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MusicDeck")
                : env;
            Directory.CreateDirectory(dir);
            _data = (env, dir);
            return dir;
        }
    }

    /// <summary>Writes a file whole or not at all (a temp file, then moved over it): a crash never leaves half a file.</summary>
    public static void WriteAtomic(string path, string text)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>
    /// Sends a file to the Recycle Bin. A test copy (MUSICDECK_DATA set) deletes it outright, so test runs leave nothing
    /// in the user's Recycle Bin. Throws like File.Delete when it can't.
    /// </summary>
    public static void Recycle(string path)
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MUSICDECK_DATA"))) { File.Delete(path); return; }
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    }

    public static string Settings => Path.Combine(Data, "settings.json");
    public static string Library => Path.Combine(Data, "library.json");
    public static string Stats => Path.Combine(Data, "stats.json");
    public static string ErrorLog => Path.Combine(Data, "error.log");
    /// <summary>Left by "MusicDeck.exe --quit"; the running MusicDeck exits when it appears.</summary>
    public static string QuitRequest => Path.Combine(Data, "quit.request");

    /// <summary>yt-dlp.exe for streaming (downloaded on first use, kept up to date).</summary>
    public static string Tools
    {
        get
        {
            var dir = Path.Combine(Environment.GetEnvironmentVariable("MUSICDECK_TOOLS") is { Length: > 0 } t ? t
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MusicDeck"), "tools");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>The user's Music folder (Windows knows where it is; it can be moved).</summary>
    public static string MusicFolder
    {
        get
        {
            if (Environment.GetEnvironmentVariable("MUSICDECK_DATA") is { Length: > 0 } test) return Path.Combine(test, "Music");
            try
            {
                if (Native.KnownFolder(new Guid("4BD8D571-6D19-48D3-BE97-422220080E43")) is { Length: > 0 } music) return music;
            }
            catch { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Music");
        }
    }
}

internal static class Log
{
    private static readonly object Gate = new();

    public static void Write(Exception error, string where) => Write($"{where}: {error}");

    public static void Write(string text)
    {
        try
        {
            lock (Gate)
            {
                var path = Paths.ErrorLog;
                if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024) File.Delete(path);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {text}{Environment.NewLine}");
            }
        }
        catch { }
    }
}

internal sealed class PairedPhone
{
    public string Name { get; set; } = "";
    /// <summary>SHA-256 of the phone's token (the token itself is only on the phone).</summary>
    public string TokenHash { get; set; } = "";
}

internal sealed class Settings
{
    /// <summary>Where the songs are ("" = the Music folder). Playlists live in its "Playlists" folder, shared with the phone.</summary>
    public string MusicFolder { get; set; } = "";
    public double Volume { get; set; } = 0.8;
    public bool Shuffle { get; set; }
    /// <summary>Shuffle favours favourites, holds back songs played lately and keeps one artist from playing twice in a row.</summary>
    public bool SmartShuffle { get; set; } = true;
    /// <summary>off, all, one</summary>
    public string Repeat { get; set; } = "off";
    public bool Gapless { get; set; } = true;
    public bool EqOn { get; set; }
    public string EqPreset { get; set; } = "Flat";
    /// <summary>dB per band (31 Hz … 16 kHz), see <see cref="Equalizer.Bands"/>.</summary>
    public double[] Eq { get; set; } = new double[10];
    public string Page { get; set; } = "Songs";
    public string SongSort { get; set; } = "artist";
    /// <summary>The user said yes to downloading yt-dlp for streaming.</summary>
    public bool StreamingOn { get; set; }
    /// <summary>"saver" (about 60 kbps), "normal" (AAC 128 kbps) or "best" (Opus about 130 kbps).</summary>
    public string StreamQuality { get; set; } = "best";
    /// <summary>Where the Stream page searches: "youtube", "soundcloud", "bandcamp" or "all".</summary>
    public string SearchSource { get; set; } = "youtube";
    /// <summary>"best" (Opus about 130 kbps, .opus), "normal" (AAC 128 kbps) or "small" (AAC about 50 kbps).</summary>
    public string DownloadQuality { get; set; } = "best";
    /// <summary>0.8: streaming and downloads were moved up to the best quality once (the old default was "normal").</summary>
    public bool BestQualityOnce { get; set; }
    /// <summary>Volume levelling: every song about as loud as the others.</summary>
    public bool Level { get; set; } = true;
    /// <summary>Seconds songs overlap (0: off).</summary>
    public int Crossfade { get; set; }
    /// <summary>When the queue runs out, keep playing songs like the last one.</summary>
    public bool Radio { get; set; } = true;
    /// <summary>The phone can see and control the music, and move it between the PC and the phone.</summary>
    public bool PhoneLink { get; set; }
    public List<PairedPhone> PairedPhones { get; set; } = [];
    /// <summary>Look up lyrics on LRCLIB (lrclib.net) when a song has none.</summary>
    public bool LyricsOnline { get; set; }
    /// <summary>How much later than their stamps a song's timed lyrics light up, in ms (− sooner), by <c>Lyrics.NameHash</c>.</summary>
    public Dictionary<string, int> LyricsDelays { get; set; } = [];
    /// <summary>Songs "Check tags" doesn't ask about again (paths).</summary>
    public List<string> TagCheckIgnored { get; set; } = [];
    /// <summary>The Now playing column on the right of the window.</summary>
    public bool NowPlayingColumn { get; set; } = true;
    /// <summary>Where the mini player was left (null: bottom right of the screen).</summary>
    public double? MiniLeft { get; set; }
    public double? MiniTop { get; set; }
    /// <summary>Saved queue: paths or stream ids, and where in it we were.</summary>
    public List<string> Queue { get; set; } = [];
    public int QueueIndex { get; set; }
    public double PositionSeconds { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string MusicPath => string.IsNullOrWhiteSpace(MusicFolder) ? Paths.MusicFolder : MusicFolder;
}

internal static class Store
{
    private static readonly object Gate = new();
    private static Settings? _current;

    /// <summary>The settings changed (any thread).</summary>
    public static event Action? Changed;

    /// <summary>A copy of the settings as they are now.</summary>
    public static Settings Current
    {
        get
        {
            lock (Gate)
            {
                _current ??= Load();
                return Copy(_current);
            }
        }
    }

    public static void Update(Action<Settings> change)
    {
        lock (Gate)
        {
            var s = Copy(_current ??= Load());
            change(s);
            _current = s;
            try { Paths.WriteAtomic(Paths.Settings, JsonSerializer.Serialize(s, Paths.Json)); }
            catch (Exception e) { Log.Write(e, "Settings"); }
        }
        Changed?.Invoke();
    }

    /// <summary>Forgets the settings read (tests switch the data folder).</summary>
    internal static void Reset() { lock (Gate) _current = null; }

    private static Settings Load()
    {
        try
        {
            if (File.Exists(Paths.Settings) && JsonSerializer.Deserialize<Settings>(File.ReadAllText(Paths.Settings)) is { } s)
            {
                if (!s.BestQualityOnce)
                {
                    // the old default ("normal") becomes the best quality; a choice of data saver or small files stays
                    if (s.StreamQuality == "normal") s.StreamQuality = "best";
                    if (s.DownloadQuality == "normal") s.DownloadQuality = "best";
                    s.BestQualityOnce = true;
                }
                return s;
            }
        }
        catch (Exception e) { Log.Write(e, "Settings"); }
        return new Settings();
    }

    private static Settings Copy(Settings s) => JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(s))!;
}
