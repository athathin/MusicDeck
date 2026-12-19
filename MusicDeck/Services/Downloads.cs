using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace MusicDeck.Services;

/// <summary>
/// Saving streamed songs: the audio (YouTube's Opus as .opus at the best quality, else AAC .m4a; both play on the phone
/// after SyncDeck brings them) goes to Music\Downloads as "Artist - Title.opus" / ".m4a" with its title, artist and cover
/// written in, and every playlist that had the
/// YouTube link gets the file instead. One download at a time, in the order asked.
/// </summary>
internal static partial class Downloads
{
    public const string FolderName = "Downloads";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };
    private const long Piece = 1 << 20;

    private static readonly object Gate = new();
    private static readonly Queue<Song> Waiting = new();
    /// <summary>What's happening to each stream id: "queued", "12%", or a problem; gone when done.</summary>
    private static readonly Dictionary<string, string> States = [];
    private static bool _running;

    /// <summary>A download started, moved on, finished or failed (any thread).</summary>
    public static event Action? Changed;
    /// <summary>A song was saved: (the stream, the file).</summary>
    public static event Action<Song, string>? Saved;
    /// <summary>A download failed: (the song, why).</summary>
    public static event Action<Song, string>? Failed;

    public static string Folder => Path.Combine(Paths.MusicFolder, FolderName);

    /// <summary>What's happening to a streamed song ("queued", "40%", null when nothing).</summary>
    public static string? State(string streamId)
    {
        lock (Gate) return States.GetValueOrDefault(streamId);
    }

    public static int Pending
    {
        get { lock (Gate) return States.Count; }
    }

    /// <summary>The saved file for a streamed song: the same artist and title in the library, or the file name downloads use.</summary>
    public static string? FileFor(Song stream)
    {
        var known = Library.All().FirstOrDefault(s => !s.IsStream && s.NameKey == stream.NameKey);
        if (known is not null) return known.Id;
        var path = Path.Combine(Folder, FileName(stream));
        if (File.Exists(path)) return path;
        // saved as Opus, a Bandcamp song saved as .mp3 (or a match saved under another ending)
        foreach (var ending in (string[])[".opus", ".m4a", ".mp3"])
            if (Path.ChangeExtension(path, ending) is var other && File.Exists(other)) return other;
        return null;
    }

    public static string FileName(Song s)
    {
        var name = s.Artist.Length > 0 ? $"{s.Artist} - {s.Title}" : s.Title;
        name = BadChars().Replace(name, "_").Trim().TrimEnd('.');
        if (name.Length > 120) name = name[..120].Trim();
        if (name.Length == 0) name = BadChars().Replace(s.StreamId, "_");
        // Bandcamp's streams are MP3s (saved as they are); everything else is AAC
        return name + (s.Id.StartsWith(Streaming.BandcampPrefix, StringComparison.Ordinal) ? ".mp3" : ".m4a");
    }

    [GeneratedRegex(@"[\\/:*?""<>|\x00-\x1f]")]
    private static partial Regex BadChars();

    /// <summary>Queues streamed songs for saving (ones already saved or waiting are skipped).</summary>
    public static int Add(IEnumerable<Song> songs)
    {
        var added = 0;
        lock (Gate)
        {
            foreach (var s in songs)
            {
                if (!s.IsStream || States.ContainsKey(s.StreamId)) continue;
                if (FileFor(s) is { } done)
                {
                    // already here: just point the playlists at it
                    if (SavedLinks.StreamFor(done) != s.Id) SavedLinks.Add(done, s.Id);
                    Task.Run(() => Playlists.ReplaceStream(s.StreamId, done));
                    continue;
                }
                States[s.StreamId] = "queued";
                Waiting.Enqueue(s);
                added++;
            }
            if (added > 0 && !_running)
            {
                _running = true;
                Task.Run(Work);
            }
        }
        if (added > 0) Changed?.Invoke();
        return added;
    }

    /// <summary>A download still waiting its turn is dropped (true); one under way finishes.</summary>
    public static bool Cancel(string streamId)
    {
        lock (Gate)
        {
            if (States.GetValueOrDefault(streamId) != "queued") return false;
            var rest = Waiting.Where(w => w.StreamId != streamId).ToList();
            Waiting.Clear();
            foreach (var w in rest) Waiting.Enqueue(w);
            States.Remove(streamId);
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>The saved download a song is: a file in the Downloads folder, or a streamed song that was saved. Null when neither.</summary>
    public static string? SavedFile(Song song)
    {
        var path = song.IsStream ? FileFor(song) : song.Id;
        return path is not null && File.Exists(path) && SavedLinks.Relative(Folder, path) is not null ? path : null;
    }

    /// <summary>
    /// Removes a saved download: the file (and its lyrics) go to the Recycle Bin. Playlists that had the song play its stream
    /// again (<see cref="SavedLinks"/>). Throws like File.Delete when the file can't go (playing, open elsewhere).
    /// </summary>
    public static void Remove(string path)
    {
        Paths.Recycle(path);
        var lrc = Path.ChangeExtension(path, ".lrc");
        try { if (File.Exists(lrc)) Paths.Recycle(lrc); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException) { Log.Write($"Lyrics {lrc}: {e.Message}"); }
        Changed?.Invoke();
    }

    private static async Task Work()
    {
        while (true)
        {
            Song song;
            lock (Gate)
            {
                if (Waiting.Count == 0) { _running = false; return; }
                song = Waiting.Dequeue();
            }
            try
            {
                var path = await Save(song, p => { lock (Gate) States[song.StreamId] = p + "%"; Changed?.Invoke(); });
                lock (Gate) States.Remove(song.StreamId);
                SavedLinks.Add(path, song.Id);
                Playlists.ReplaceStream(song.StreamId, path);
                Changed?.Invoke();
                Saved?.Invoke(song, path);
            }
            catch (Exception e)
            {
                Log.Write($"Couldn't download {song.Title}: {e.Message}");
                lock (Gate) States.Remove(song.StreamId);
                Changed?.Invoke();
                Failed?.Invoke(song, e.Message);
            }
        }
    }

    /// <summary>Downloads one song into the Downloads folder (a ".pending-" file until it's whole and tagged).</summary>
    private static async Task<string> Save(Song song, Action<int> progress)
    {
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, FileName(song));
        // ".pending-": SyncDeck leaves files named so alone (a half-downloaded song isn't sent to the phone)
        var part = Path.Combine(Folder, ".pending-" + FileName(song));
        // a Spotify song: its match is what's saved (named and tagged like the Spotify song)
        var source = song.Id.StartsWith(Streaming.SpotifyPrefix, StringComparison.Ordinal) ? await Spotify.Match(song) : song;
        if (!source.IsStream) return source.Id;
        var streamId = source.StreamId;
        if (source.Id.StartsWith(Streaming.BandcampPrefix, StringComparison.Ordinal) != song.Id.StartsWith(Streaming.BandcampPrefix, StringComparison.Ordinal))
        {
            path = Path.ChangeExtension(path, source.Id.StartsWith(Streaming.BandcampPrefix, StringComparison.Ordinal) ? ".mp3" : ".m4a");
            part = Path.Combine(Folder, ".pending-" + Path.GetFileName(path));
        }
        var url = await Streaming.AudioUrl(streamId, source.IsYouTube ? Streaming.DownloadFormat : source.Id.StartsWith(Streaming.SoundCloudPrefix, StringComparison.Ordinal) ? SoundCloud.Format(download: true) : null);
        try
        {
            if (Hls.IsHls(url))
            {
                // SoundCloud: the pieces joined make the .m4a
                await File.WriteAllBytesAsync(part, await Hls.Fetch(url, progress));
                Tag(part, song, source);
                File.Move(part, path, overwrite: true);
                return path;
            }
            await Fetch(url, part, progress);
            // YouTube's Opus comes in a .webm: repacked as .opus (the sound as it is); AAC if that can't be done
            if (IsWebm(part))
            {
                var opus = Path.ChangeExtension(part, ".opus");
                try
                {
                    await File.WriteAllBytesAsync(opus, OggOpus.FromWebm(await File.ReadAllBytesAsync(part)));
                    File.Delete(part);
                    part = opus;
                    path = Path.ChangeExtension(path, ".opus");
                }
                catch (InvalidDataException e)
                {
                    Log.Write($"Couldn't save {song.Title} as Opus ({e.Message}); saving it as AAC");
                    try { File.Delete(opus); } catch { }
                    await Fetch(await Streaming.AudioUrl(streamId, Streaming.AacDownloadFormat), part, progress);
                }
            }
            Tag(part, song, source);
            File.Move(part, path, overwrite: true);
            return path;
        }
        catch
        {
            Streaming.Forget(streamId);
            try { File.Delete(part); } catch { }
            throw;
        }
    }

    /// <summary>Downloads an address into a file, a piece at a time (YouTube slows down one long request).</summary>
    private static async Task Fetch(string url, string file, Action<int> progress)
    {
        await using var to = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None);
        var length = await Length(url);
        long done = 0;
        var last = -1;
        while (done < length)
        {
            var end = Math.Min(done + Piece, length) - 1;
            var data = await Fetch(url, done, end);
            await to.WriteAsync(data);
            done += data.Length;
            var pct = (int)(done * 100 / length);
            if (pct != last) progress(last = pct);
        }
    }

    private static bool IsWebm(string file)
    {
        using var f = File.OpenRead(file);
        var start = new byte[4];
        return f.Read(start, 0, 4) == 4 && OggOpus.IsWebm(start);
    }

    private static async Task<long> Length(string url)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Range = new RangeHeaderValue(0, 0);
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        if (!resp.IsSuccessStatusCode) throw new IOException($"YouTube answered {(int)resp.StatusCode} {resp.ReasonPhrase}.");
        return resp.Content.Headers.ContentRange?.Length ?? resp.Content.Headers.ContentLength ?? throw new IOException("YouTube didn't say how long the song is.");
    }

    private static async Task<byte[]> Fetch(string url, long start, long end)
    {
        Exception? last = null;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Range = new RangeHeaderValue(start, end);
                using var resp = await Http.SendAsync(req);
                if (!resp.IsSuccessStatusCode) throw new IOException($"YouTube answered {(int)resp.StatusCode} {resp.ReasonPhrase}.");
                var data = await resp.Content.ReadAsByteArrayAsync();
                if (data.Length == 0) throw new IOException("YouTube sent nothing.");
                return data;
            }
            catch (Exception e) when (e is IOException or HttpRequestException or TaskCanceledException)
            {
                last = e;
                await Task.Delay(1000 * (attempt + 1));
            }
        }
        throw new IOException("The download stopped: " + last!.Message, last);
    }

    /// <summary>Title, artist and the video's picture (its middle square) written into the file.</summary>
    private static void Tag(string path, Song song, Song source)
    {
        try
        {
            var mime = Path.GetExtension(path).ToLowerInvariant() switch { ".mp3" => "audio/mpeg", ".opus" => "taglib/opus", _ => "audio/mp4" };
            using var file = TagLib.File.Create(new TagLib.File.LocalFileAbstraction(path), mime, TagLib.ReadStyle.Average);
            file.Tag.Title = song.Title;
            if (song.Artist.Length > 0) file.Tag.Performers = [song.Artist];
            if (song.Album.Length > 0) file.Tag.Album = song.Album;
            if (song.TrackNo > 0) file.Tag.Track = (uint)song.TrackNo;
            file.Tag.Comment = Streaming.Link(song.StreamId);
            if ((Cover(song) ?? (source != song ? Cover(source) : null)) is { } jpg)
                file.Tag.Pictures = [new TagLib.Picture(new TagLib.ByteVector(jpg)) { Type = TagLib.PictureType.FrontCover, MimeType = "image/jpeg" }];
            file.Save();
        }
        catch (Exception e)
        {
            // the song itself is fine without them
            Log.Write($"Couldn't write the tags of {song.Title}: {e.Message}");
        }
    }

    /// <summary>The song's picture; a video's cropped to its middle square (YouTube's 4:3 pictures have bars around a 16:9 one).</summary>
    private static byte[]? Cover(Song song)
    {
        try
        {
            if (Streaming.Cover(song).GetAwaiter().GetResult() is not { } got) return null;
            if (!got.Crop) return got.Bytes;
            var bytes = got.Bytes;
            var src = new System.Windows.Media.Imaging.BitmapImage();
            src.BeginInit();
            src.StreamSource = new MemoryStream(bytes);
            src.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            src.EndInit();
            var side = Math.Min(src.PixelWidth, (int)(src.PixelHeight * 0.75));
            var crop = new System.Windows.Media.Imaging.CroppedBitmap(src, new System.Windows.Int32Rect((src.PixelWidth - side) / 2, (src.PixelHeight - side) / 2, side, side));
            var enc = new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = 90 };
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(crop));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        }
        catch { return null; }
    }
}
