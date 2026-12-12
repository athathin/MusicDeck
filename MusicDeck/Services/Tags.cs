using System.IO;

namespace MusicDeck.Services;

/// <summary>What to change in songs' tags: null leaves a field as it is.</summary>
internal sealed record TagChange
{
    public string? Title { get; init; }
    public string? Artist { get; init; }
    public string? Album { get; init; }
    public int? Track { get; init; }
    public int? Year { get; init; }
    public string? Genre { get; init; }
    /// <summary>A new front cover (JPEG or PNG bytes).</summary>
    public byte[]? Cover { get; init; }
    public bool RemoveCover { get; init; }

    public bool IsEmpty => Title is null && Artist is null && Album is null && Track is null && Year is null && Genre is null && Cover is null && !RemoveCover;
}

/// <summary>Writes titles, artists, albums, years, genres and covers into your own song files (TagLib).</summary>
internal static class Tags
{
    /// <summary>Applies the change to each song; returns the ones that couldn't be written, with why.</summary>
    public static List<(Song Song, string Why)> Save(IReadOnlyList<Song> songs, TagChange change)
    {
        var failed = new List<(Song, string)>();
        if (change.IsEmpty) return failed;
        foreach (var song in songs)
        {
            if (song.IsStream) continue;
            try { Write(song.Id, change); }
            catch (IOException) when (song.Id == Player.Current?.Id) { Later(song.Id, change); }
            catch (IOException) { failed.Add((song, "another program has it open")); }
            catch (UnauthorizedAccessException) { failed.Add((song, "the file is read-only")); }
            catch (Exception e) when (e is TagLib.CorruptFileException or TagLib.UnsupportedFormatException) { failed.Add((song, "MusicDeck can't write tags into this kind of file")); }
        }
        Covers.Forget(songs);
        Task.Run(Library.Scan);
        return failed;
    }

    private static readonly List<(string Path, TagChange Change)> Pending = [];
    private static bool _watching;

    /// <summary>The playing song's file is open: its change is written once another song plays (or playback stops).</summary>
    private static void Later(string path, TagChange change)
    {
        lock (Pending)
        {
            Pending.Add((path, change));
            if (_watching) return;
            _watching = true;
        }
        Player.Changed += () =>
        {
            List<(string Path, TagChange Change)> due;
            lock (Pending)
            {
                due = Pending.Where(p => p.Path != Player.Current?.Id).ToList();
                if (due.Count == 0) return;
                Pending.RemoveAll(due.Contains);
            }
            Task.Run(async () =>
            {
                await Task.Delay(1500);   // the old song's file is let go a moment after the switch
                foreach (var (p, c) in due)
                {
                    try { Write(p, c); }
                    catch (Exception e) { Log.Write(e, "Saving tags later: " + p); }
                }
                if (Library.Get(due[0].Path) is { } s) Covers.Forget([s]);
                Library.Scan();
            });
        };
    }

    /// <summary>True while a change to the playing song waits for it to finish.</summary>
    public static bool Waiting(Song s) { lock (Pending) return Pending.Any(p => p.Path == s.Id); }

    internal static void Write(string path, TagChange c)
    {
        using var file = TagLib.File.Create(path);
        // MP3s: make sure there's an ID3v2 tag (old ID3v1 can't hold covers or long names)
        var tag = file.MimeType == "taglib/mp3" ? file.GetTag(TagLib.TagTypes.Id3v2, true) : file.Tag;
        if (c.Title is not null) tag.Title = Clean(c.Title);
        if (c.Artist is not null) tag.Performers = Clean(c.Artist) is { } a ? [a] : [];
        if (c.Album is not null) tag.Album = Clean(c.Album);
        if (c.Genre is not null) tag.Genres = Clean(c.Genre) is { } g ? [g] : [];
        if (c.Track is not null) tag.Track = (uint)Math.Max(0, c.Track.Value);
        if (c.Year is not null) tag.Year = (uint)Math.Max(0, c.Year.Value);
        if (c.RemoveCover) tag.Pictures = [];
        if (c.Cover is { Length: > 0 } bytes)
        {
            var png = bytes.Length > 4 && bytes[0] == 0x89 && bytes[1] == (byte)'P';
            tag.Pictures = [new TagLib.Picture(new TagLib.ByteVector(bytes)) { Type = TagLib.PictureType.FrontCover, MimeType = png ? "image/png" : "image/jpeg", Description = "Cover" }];
        }
        file.Save();
    }

    private static string? Clean(string s) => s.Trim() is { Length: > 0 } t ? t : null;
}
