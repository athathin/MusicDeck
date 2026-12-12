namespace MusicDeck.Services;

/// <summary>
/// Shuffling. Plain: every order equally likely. Smarter (the default): favourites tend to come earlier, songs played in
/// the last few days or often skipped tend to come later, and the same artist isn't played twice in a row when there's another choice.
/// The phone shuffles the same way (data/Shuffle.kt).
/// </summary>
internal static class Shuffler
{
    public static void Plain<T>(List<T> list, Random? rng = null)
    {
        rng ??= Random.Shared;
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    /// <summary>Skips this many days back make a song come later.</summary>
    public const int SkipDays = 90;

    /// <summary>How much a song should be favoured: more for favourites, less when it was played recently or often skipped early.</summary>
    public static double Weight(bool favorite, DateTime lastPlayedUtc, DateTime nowUtc, int skips = 0)
    {
        var w = favorite ? 1.6 : 1.0;
        if (skips > 0) w *= Math.Max(0.3, 1 / (1 + 0.4 * skips));
        if (lastPlayedUtc > DateTime.MinValue)
        {
            var ago = nowUtc - lastPlayedUtc;
            if (ago < TimeSpan.FromHours(24)) w *= 0.25;
            else if (ago < TimeSpan.FromDays(3)) w *= 0.6;
        }
        return w;
    }

    /// <summary>
    /// A weighted random order (each pick is drawn with chance in proportion to its weight: Efraimidis–Spirakis keys),
    /// then the same artist back to back is broken up by swapping in the next song by someone else.
    /// </summary>
    public static void Smart<T>(List<T> list, Func<T, double> weight, Func<T, string> artist, Random? rng = null)
    {
        rng ??= Random.Shared;
        if (list.Count < 2) return;
        var keyed = list.Select(x => (Item: x, Key: Math.Pow(1 - rng.NextDouble(), 1 / Math.Max(0.01, weight(x))))).ToList();
        keyed.Sort((a, b) => b.Key.CompareTo(a.Key));
        list.Clear();
        list.AddRange(keyed.Select(k => k.Item));
        SpreadArtists(list, artist);
    }

    /// <summary>
    /// Wherever a song follows one by the same (known) artist, the nearest later song by someone else moves up. When only
    /// that artist is left, the song moves back instead, into the first gap between two songs by others.
    /// </summary>
    internal static void SpreadArtists<T>(List<T> list, Func<T, string> artist, bool keepFirst = false)
    {
        static string Norm(string a) => a.Trim().ToLowerInvariant();
        var guard = list.Count * 4;
        for (var i = 1; i < list.Count && guard-- > 0; i++)
        {
            var a = Norm(artist(list[i]));
            if (a.Length == 0 || Norm(artist(list[i - 1])) != a) continue;
            var j = list.FindIndex(i + 1, x => Norm(artist(x)) != a);
            var song = list[i];
            if (j >= 0)
            {
                var pick = list[j];
                list.RemoveAt(j);
                list.Insert(i, pick);
                continue;
            }
            // only this artist is left: find an earlier place where neither neighbour is by them
            var p = -1;
            for (var k = keepFirst ? 1 : 0; k < i - 1 && p < 0; k++)
                if ((k == 0 || Norm(artist(list[k - 1])) != a) && Norm(artist(list[k])) != a) p = k;
            if (p < 0) break;
            list.RemoveAt(i);
            list.Insert(p, song);
            i = Math.Max(0, p);   // look again from there
        }
    }
}
