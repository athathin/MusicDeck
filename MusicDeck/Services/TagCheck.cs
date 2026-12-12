using System.IO;

namespace MusicDeck.Services;

/// <summary>
/// Songs whose tags disagree with their file's name ("Artist - Title.mp3"): the name names another version (remix, live…)
/// or another artist. Wrong tags give wrong lyrics (Red Lips: tagged as the Skrillex remix, the file is Aero Chord's).
/// The phone checks the same way (data/TagCheck.kt).
/// </summary>
internal static class TagCheck
{
    /// <summary>A song to look at: what its file's name says, and why it was picked.</summary>
    internal sealed record Issue(Song Song, string NameArtist, string NameTitle, bool OtherVersion, bool OtherArtist);

    public static List<Issue> Find(IEnumerable<Song> songs, ISet<string>? ignored = null)
    {
        var found = new List<Issue>();
        foreach (var song in songs)
        {
            if (song.IsStream || ignored?.Contains(song.Id) == true) continue;
            var (artist, title) = Playlists.SplitName(Path.GetFileNameWithoutExtension(song.Id));
            if (title.Length == 0) continue;
            var nameVersion = Lyrics.VersionOf(title);
            var otherVersion = nameVersion.Length > 0 && nameVersion != Lyrics.VersionOf(song.Title);
            var otherArtist = artist.Length > 0 && song.Artist.Length > 0 && !Related(artist, song.Artist);
            if (otherVersion || otherArtist) found.Add(new Issue(song, artist, title, otherVersion, otherArtist));
        }
        return [.. found.OrderBy(i => i.Song.ArtistOrUnknown, StringComparer.CurrentCultureIgnoreCase).ThenBy(i => i.Song.Title)];
    }

    /// <summary>Two artist names for the same act: one holds the other, or they share a word (letters and digits only).</summary>
    public static bool Related(string a, string b)
    {
        static string Clean(string s) => string.Concat(s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : ' '));
        var x = Clean(a);
        var y = Clean(b);
        var xs = x.Replace(" ", "");
        var ys = y.Replace(" ", "");
        if (xs.Length == 0 || ys.Length == 0 || xs.Contains(ys) || ys.Contains(xs)) return true;
        var words = x.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= 3).ToHashSet();
        return y.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(w => w.Length >= 3 && words.Contains(w));
    }

    /// <summary>The tags as the file's name says: its title, and its artist when that differs.</summary>
    public static TagChange FixFor(Issue issue) => new()
    {
        Title = issue.OtherVersion ? issue.NameTitle : null,
        Artist = issue.OtherArtist ? issue.NameArtist : null,
    };
}
