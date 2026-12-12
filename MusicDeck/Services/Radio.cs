namespace MusicDeck.Services;

/// <summary>
/// Radio: songs like the one playing, for when the queue runs out. With streaming on, YouTube's own mix for the song (a song
/// of yours is looked up first); songs you have are played from your files. Without streaming: your songs by the same
/// artist, then the same genre, then any.
/// </summary>
internal static class Radio
{
    /// <param name="skipKeys">Songs not to add (their <see cref="Song.NameKey"/>): what's in the queue already.</param>
    public static async Task<List<Song>> Similar(Song seed, IReadOnlyCollection<string> skipKeys, int count = 25)
    {
        var skip = new HashSet<string>(skipKeys) { seed.NameKey };
        var found = new List<Song>();
        if (Streaming.Ready)
        {
            try
            {
                // YouTube's mix: for a YouTube song itself, otherwise for the same song found on YouTube
                var id = seed.IsYouTube ? seed.StreamId
                    : (await Streaming.Search($"{seed.ArtistOrUnknown} {seed.Title}", 1, "youtube")).FirstOrDefault()?.StreamId;
                if (id is not null)
                {
                    var mine = Library.ByName();
                    foreach (var s in await Streaming.Mix(id))
                    {
                        if (!skip.Add(s.NameKey)) continue;
                        found.Add(mine.GetValueOrDefault(s.NameKey) ?? s);
                        if (found.Count >= count) break;
                    }
                }
            }
            catch (Exception e) { Log.Write($"Radio from YouTube: {e.Message}"); }
        }
        if (found.Count > 0) return found;

        // from your own songs
        var all = Library.All().Where(s => !skip.Contains(s.NameKey)).ToList();
        var rnd = Random.Shared;
        IEnumerable<Song> Pick(Func<Song, bool> f) => all.Where(f).OrderBy(_ => rnd.Next());
        foreach (var s in Pick(s => s.ArtistOrUnknown == seed.ArtistOrUnknown && seed.Artist.Length > 0).Take(8)
                     .Concat(Pick(s => seed.Genre.Length > 0 && s.Genre == seed.Genre).Take(10))
                     .Concat(Pick(_ => true)))
        {
            if (!skip.Add(s.NameKey)) continue;
            found.Add(s);
            if (found.Count >= count) break;
        }
        return found;
    }
}
