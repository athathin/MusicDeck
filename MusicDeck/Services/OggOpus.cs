using System.IO;

namespace MusicDeck.Services;

/// <summary>
/// YouTube's best audio is Opus in a .webm. Downloads repack it, as it is (nothing decoded or encoded again), into a
/// standard .opus file (Ogg): the phone's library lists those and TagLib writes their title, artist and cover.
/// </summary>
internal static class OggOpus
{
    /// <summary>The file is a WebM/Matroska one (starts with the EBML mark).</summary>
    public static bool IsWebm(ReadOnlySpan<byte> start) => start.Length >= 4 && start[0] == 0x1A && start[1] == 0x45 && start[2] == 0xDF && start[3] == 0xA3;

    /// <summary>The Opus packets of a .webm as an Ogg Opus file (throws <see cref="InvalidDataException"/> when it isn't Opus in a way this reads).</summary>
    public static byte[] FromWebm(byte[] webm)
    {
        var (head, packets) = ReadWebm(webm);
        using var output = new MemoryStream(webm.Length + 4096);
        var ogg = new OggWriter(output);
        ogg.Page([head], granule: 0, first: true);
        ogg.Page([OpusTags()], granule: 0);
        long granule = 0;
        var page = new List<byte[]>();
        var segments = 0;
        var bytes = 0;
        foreach (var p in packets)
        {
            var need = p.Length / 255 + 1;
            if (page.Count > 0 && (segments + need > 255 || bytes + p.Length > 8000))
            {
                ogg.Page(page, granule);
                page.Clear();
                segments = bytes = 0;
            }
            page.Add(p);
            segments += need;
            bytes += p.Length;
            granule += Samples(p);
        }
        ogg.Page(page, granule, last: true);
        return output.ToArray();
    }

    /// <summary>An empty comment packet (TagLib fills it when the file is tagged).</summary>
    private static byte[] OpusTags()
    {
        var vendor = "MusicDeck"u8.ToArray();
        var b = new List<byte>();
        b.AddRange("OpusTags"u8.ToArray());
        b.AddRange(BitConverter.GetBytes((uint)vendor.Length));
        b.AddRange(vendor);
        b.AddRange(BitConverter.GetBytes(0u));
        return [.. b];
    }

    /// <summary>Samples (at 48 kHz) an Opus packet holds, from its first byte (RFC 6716 §3.1).</summary>
    internal static int Samples(byte[] packet)
    {
        if (packet.Length == 0) return 0;
        var toc = packet[0];
        var config = toc >> 3;
        var frame = config < 12 ? new[] { 480, 960, 1920, 2880 }[config & 3]
            : config < 16 ? new[] { 480, 960 }[config & 1]
            : new[] { 120, 240, 480, 960 }[config & 3];
        var frames = (toc & 3) switch
        {
            0 => 1,
            1 or 2 => 2,
            _ => packet.Length > 1 ? packet[1] & 0x3F : 0
        };
        return frame * frames;
    }

    // ---------- reading the .webm ----------

    private const uint Segment = 0x18538067, Cluster = 0x1F43B675, Tracks = 0x1654AE6B, TrackEntry = 0xAE, BlockGroup = 0xA0;
    private const uint CodecId = 0x86, CodecPrivate = 0x63A2, TrackNumber = 0xD7, SimpleBlock = 0xA3, Block = 0xA1;

    /// <summary>The OpusHead and the audio packets in order (Matroska walked flat: the containers that matter are entered, the rest skipped).</summary>
    private static (byte[] Head, List<byte[]> Packets) ReadWebm(byte[] d)
    {
        byte[]? head = null;
        string? codec = null;
        long track = -1, current = -1;
        var packets = new List<byte[]>();
        var pos = 0;
        while (pos < d.Length)
        {
            var id = ReadId(d, ref pos);
            var size = ReadSize(d, ref pos);
            if (id is Segment or Cluster or Tracks or TrackEntry or BlockGroup)
            {
                if (id == TrackEntry) current = -1;
                continue;   // go inside
            }
            if (size < 0 || pos + size > d.Length) throw new InvalidDataException("A part of the .webm is cut off.");
            var start = pos;
            pos += (int)size;
            switch (id)
            {
                case TrackNumber: current = ReadUInt(d, start, (int)size); break;
                case CodecId:
                    codec = System.Text.Encoding.ASCII.GetString(d, start, (int)size).TrimEnd('\0');
                    if (codec == "A_OPUS") track = current;
                    break;
                case CodecPrivate:
                    if (codec == "A_OPUS" || head is null) head = d[start..pos];
                    break;
                case SimpleBlock or Block:
                    var p = start;
                    var number = ReadSize(d, ref p);
                    if (track >= 0 && number != track) break;
                    var flags = d[p + 2];
                    if ((flags & 0x06) != 0) throw new InvalidDataException("Laced blocks aren't read.");
                    packets.Add(d[(p + 3)..pos]);
                    break;
            }
        }
        if (codec != "A_OPUS" || head is null || head.Length < 19 || System.Text.Encoding.ASCII.GetString(head, 0, 8) != "OpusHead")
            throw new InvalidDataException("The .webm isn't Opus audio.");
        if (packets.Count == 0) throw new InvalidDataException("The .webm has no audio.");
        return (head, packets);
    }

    private static uint ReadId(byte[] d, ref int pos)
    {
        var first = d[pos];
        var length = first >= 0x80 ? 1 : first >= 0x40 ? 2 : first >= 0x20 ? 3 : first >= 0x10 ? 4 : throw new InvalidDataException("Not a .webm element.");
        if (pos + length > d.Length) throw new InvalidDataException("A part of the .webm is cut off.");
        uint id = 0;
        for (var i = 0; i < length; i++) id = (id << 8) | d[pos + i];
        pos += length;
        return id;
    }

    /// <summary>An element's size (-1 = unknown, for containers written as they stream).</summary>
    private static long ReadSize(byte[] d, ref int pos)
    {
        var first = d[pos];
        var length = 1;
        while (length <= 8 && (first & (0x80 >> (length - 1))) == 0) length++;
        if (length > 8 || pos + length > d.Length) throw new InvalidDataException("Not a .webm size.");
        long value = first & (0xFF >> length);
        var allOnes = value == (0xFF >> length);
        for (var i = 1; i < length; i++)
        {
            value = (value << 8) | d[pos + i];
            allOnes &= d[pos + i] == 0xFF;
        }
        pos += length;
        return allOnes ? -1 : value;
    }

    private static long ReadUInt(byte[] d, int start, int size)
    {
        long v = 0;
        for (var i = 0; i < size; i++) v = (v << 8) | d[start + i];
        return v;
    }

    // ---------- writing Ogg pages ----------

    private sealed class OggWriter(Stream output)
    {
        private readonly uint _serial = (uint)Random.Shared.Next();
        private uint _sequence;

        /// <summary>One page of whole packets (each fits: Opus packets are small).</summary>
        public void Page(IReadOnlyList<byte[]> packets, long granule, bool first = false, bool last = false)
        {
            var lacing = new List<byte>();
            foreach (var p in packets)
            {
                var left = p.Length;
                while (left >= 255) { lacing.Add(255); left -= 255; }
                lacing.Add((byte)left);
            }
            var header = new byte[27 + lacing.Count];
            "OggS"u8.CopyTo(header);
            header[5] = (byte)((first ? 2 : 0) | (last ? 4 : 0));
            BitConverter.TryWriteBytes(header.AsSpan(6), granule);
            BitConverter.TryWriteBytes(header.AsSpan(14), _serial);
            BitConverter.TryWriteBytes(header.AsSpan(18), _sequence++);
            header[26] = (byte)lacing.Count;
            lacing.CopyTo(header, 27);
            var crc = Crc(0, header);
            foreach (var p in packets) crc = Crc(crc, p);
            BitConverter.TryWriteBytes(header.AsSpan(22), crc);
            output.Write(header);
            foreach (var p in packets) output.Write(p);
        }

        private static readonly uint[] Table = MakeTable();

        private static uint[] MakeTable()
        {
            var t = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                var r = i << 24;
                for (var k = 0; k < 8; k++) r = (r & 0x80000000) != 0 ? (r << 1) ^ 0x04C11DB7 : r << 1;
                t[i] = r;
            }
            return t;
        }

        private static uint Crc(uint crc, byte[] data)
        {
            foreach (var b in data) crc = (crc << 8) ^ Table[((crc >> 24) ^ b) & 0xFF];
            return crc;
        }
    }
}
