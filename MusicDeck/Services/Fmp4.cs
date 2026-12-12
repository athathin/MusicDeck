using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace MusicDeck.Services;

/// <summary>
/// SoundCloud's AAC pieces, joined, make a fragmented MP4 in which every piece carries its own index (sidx) that knows only
/// its own ten seconds, and whose header says the song lasts 0: players show 10 s (or nothing) and can't seek past the
/// first piece, and TagLib reads no length. <see cref="Whole"/> puts one index for the whole song after the header in
/// their place and writes the length into the header. Anything it doesn't recognise is left as it is. Same as the
/// phone's <c>data/Fmp4.kt</c>.
/// </summary>
internal static class Fmp4
{
    private readonly record struct Box(string Type, int Start, int Size, int Header)
    {
        public int Body => Start + Header;
        public int End => Start + Size;
    }

    private sealed class Piece
    {
        public required uint Duration { get; init; }
        public required uint Sap { get; init; }
        public List<Box> Parts { get; } = [];
    }

    public static byte[] Whole(byte[] d)
    {
        try { return Rebuild(d) ?? d; }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException) { return d; }
    }

    private static byte[]? Rebuild(byte[] d)
    {
        if (Boxes(d, 0, d.Length) is not { } top || !top.Exists(b => b.Type == "moov")) return null;
        var head = new List<Box>();
        var pieces = new List<Piece>();
        uint timescale = 0, referenceId = 0;
        ulong earliest = 0;
        foreach (var b in top)
        {
            switch (b.Type)
            {
                case "sidx":
                {
                    var p = b.Body;
                    var version = d[p];
                    var id = U32(d, p + 4);
                    var ts = U32(d, p + 8);
                    ulong first;
                    if (version == 0) { first = U32(d, p + 12); p += 20; } else { first = U64(d, p + 12); p += 28; }
                    if (BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(p + 2)) != 1) return null;   // one reference each
                    p += 4;
                    if (timescale == 0) { timescale = ts; referenceId = id; earliest = first; }
                    else if (ts != timescale) return null;
                    pieces.Add(new Piece { Duration = U32(d, p + 4), Sap = U32(d, p + 8) });
                    break;
                }
                case "styp": break;
                default:
                    if (pieces.Count == 0) head.Add(b); else pieces[^1].Parts.Add(b);
                    break;
            }
        }
        if (pieces.Count < 2 || timescale == 0) return null;
        ulong total = 0;
        foreach (var p in pieces) total += p.Duration;

        using var o = new MemoryStream(d.Length);
        foreach (var b in head)
        {
            if (b.Type == "moov") o.Write(Moov(d, b, total, timescale));
            else o.Write(d, b.Start, b.Size);
        }
        // the index: version 1, one reference per piece (its moof and mdat), right before the first piece
        var sidx = new byte[40 + 12 * pieces.Count];
        BinaryPrimitives.WriteUInt32BigEndian(sidx, (uint)sidx.Length);
        Encoding.ASCII.GetBytes("sidx").CopyTo(sidx, 4);
        sidx[8] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(sidx.AsSpan(12), referenceId);
        BinaryPrimitives.WriteUInt32BigEndian(sidx.AsSpan(16), timescale);
        BinaryPrimitives.WriteUInt64BigEndian(sidx.AsSpan(20), earliest);
        BinaryPrimitives.WriteUInt64BigEndian(sidx.AsSpan(28), 0);
        BinaryPrimitives.WriteUInt16BigEndian(sidx.AsSpan(38), (ushort)pieces.Count);
        for (var i = 0; i < pieces.Count; i++)
        {
            var size = pieces[i].Parts.Sum(b => b.Size);
            if (size > 0x7FFFFFFF) return null;
            BinaryPrimitives.WriteUInt32BigEndian(sidx.AsSpan(40 + 12 * i), (uint)size);
            BinaryPrimitives.WriteUInt32BigEndian(sidx.AsSpan(44 + 12 * i), pieces[i].Duration);
            BinaryPrimitives.WriteUInt32BigEndian(sidx.AsSpan(48 + 12 * i), pieces[i].Sap);
        }
        o.Write(sidx);
        foreach (var p in pieces)
            foreach (var b in p.Parts) o.Write(d, b.Start, b.Size);
        return o.ToArray();
    }

    /// <summary>A copy of the header with the song's length in the movie (mvhd), track (tkhd) and media (mdhd) headers.</summary>
    private static byte[] Moov(byte[] d, Box moov, ulong total, uint timescale)
    {
        var m = d.AsSpan(moov.Start, moov.Size).ToArray();
        var children = Boxes(m, moov.Header, m.Length) ?? [];
        uint movieScale = 0;
        foreach (var b in children.Where(b => b.Type == "mvhd"))
        {
            movieScale = U32(m, b.Body + (m[b.Body] == 0 ? 12 : 20));
            SetDuration(m, b.Body, m[b.Body] == 0 ? 16 : 24, total * movieScale / timescale);
        }
        foreach (var trak in children.Where(b => b.Type == "trak"))
        {
            foreach (var b in Boxes(m, trak.Body, trak.End) ?? [])
            {
                if (b.Type == "tkhd" && movieScale > 0) SetDuration(m, b.Body, m[b.Body] == 0 ? 20 : 28, total * movieScale / timescale);
                if (b.Type != "mdia") continue;
                foreach (var h in (Boxes(m, b.Body, b.End) ?? []).Where(h => h.Type == "mdhd"))
                    SetDuration(m, h.Body, m[h.Body] == 0 ? 16 : 24, total * U32(m, h.Body + (m[h.Body] == 0 ? 12 : 20)) / timescale);
            }
        }
        return m;
    }

    private static void SetDuration(byte[] m, int body, int offset, ulong value)
    {
        if (m[body] == 0) { if (value <= uint.MaxValue) BinaryPrimitives.WriteUInt32BigEndian(m.AsSpan(body + offset), (uint)value); }
        else BinaryPrimitives.WriteUInt64BigEndian(m.AsSpan(body + offset), value);
    }

    private static List<Box>? Boxes(byte[] d, int from, int to)
    {
        var list = new List<Box>();
        var at = from;
        while (at + 8 <= to)
        {
            long size = U32(d, at);
            var header = 8;
            if (size == 1) { size = (long)U64(d, at + 8); header = 16; }
            else if (size == 0) size = to - at;
            if (size < header || at + size > to) return null;
            list.Add(new Box(Encoding.ASCII.GetString(d, at + 4, 4), at, (int)size, header));
            at += (int)size;
        }
        return at == to ? list : null;
    }

    private static uint U32(byte[] d, int at) => BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(at));
    private static ulong U64(byte[] d, int at) => BinaryPrimitives.ReadUInt64BigEndian(d.AsSpan(at));
}
