using System.IO;
using NAudio.Wave;

namespace MusicDeck.Services;

/// <summary>
/// Plays .opus files (Ogg Opus): Windows' own decoder can't open them (measured), so MusicDeck reads the Ogg pages itself
/// and decodes with Concentus. Every packet's start is known from its own length, so seeking is exact (the decoder is
/// started 80 ms earlier, as Opus needs, and that part is skipped). The file's start padding (pre-skip) and its output gain
/// are applied, and it ends where the last page says.
/// </summary>
internal sealed class OpusFileReader : WaveStream
{
    private const int Rate = 48000, PreRoll = 3840;   // 80 ms

    private readonly List<(long Start, byte[] Data)> _packets = [];
    private readonly Concentus.IOpusDecoder _decoder;
    private readonly int _channels, _preSkip;
    private readonly float _gain;
    private readonly long _end;           // the last sample (pre-skip included)
    private int _next;                    // the next packet to decode
    private long _at;                     // the sample the next packet starts at (pre-skip included)
    private long _skipTo;                 // decoded sound before this sample is dropped (pre-skip, a seek)
    private float[] _pcm, _left = [];
    private int _leftStart, _leftCount;
    private long _position;               // bytes handed out

    public override WaveFormat WaveFormat { get; }

    /// <summary>The file is Ogg Opus (its first packet is "OpusHead").</summary>
    public static bool Is(string path)
    {
        try
        {
            using var f = File.OpenRead(path);
            var head = new byte[64];
            var n = f.Read(head, 0, head.Length);
            return n >= 36 + 8 && head.AsSpan(0, 4).SequenceEqual("OggS"u8) && head.AsSpan(28, 8).SequenceEqual("OpusHead"u8);
        }
        catch { return false; }
    }

    public OpusFileReader(string path) : this(File.ReadAllBytes(path)) { }

    public OpusFileReader(byte[] file)
    {
        var packets = ReadPackets(file, out var lastGranule);
        if (packets.Count < 3 || packets[0].Length < 19 || !packets[0].AsSpan(0, 8).SequenceEqual("OpusHead"u8))
            throw new InvalidDataException("Not an Opus file.");
        var head = packets[0];
        _channels = Math.Clamp((int)head[9], 1, 2);   // more channels (surround) need a mapping table: the first two are what's played
        if (head[9] > 2 || head[18] != 0) throw new InvalidDataException("Surround Opus files aren't played.");
        _preSkip = BitConverter.ToUInt16(head, 10);
        _gain = (float)Math.Pow(10, BitConverter.ToInt16(head, 16) / 256.0 / 20);
        long start = 0;
        foreach (var p in packets.Skip(2))
        {
            _packets.Add((start, p));
            start += OggOpus.Samples(p);
        }
        _end = lastGranule > _preSkip && lastGranule <= start ? lastGranule : start;
        _decoder = Concentus.OpusCodecFactory.CreateDecoder(Rate, _channels, null);
        _pcm = new float[5760 * _channels];   // the longest packet: 120 ms
        _skipTo = _preSkip;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(Rate, _channels);
    }

    public override long Length => Math.Max(0, _end - _preSkip) * WaveFormat.BlockAlign;

    public override long Position
    {
        get => _position;
        set
        {
            var sample = Math.Clamp(value / WaveFormat.BlockAlign, 0, Math.Max(0, _end - _preSkip)) + _preSkip;
            // the last packet starting at least 80 ms before (the decoder needs that long to sound right)
            var lo = 0;
            var hi = _packets.Count - 1;
            while (lo < hi)
            {
                var mid = (lo + hi + 1) / 2;
                if (_packets[mid].Start <= sample - PreRoll) lo = mid; else hi = mid - 1;
            }
            _next = _packets.Count == 0 ? 0 : lo;
            _at = _packets.Count == 0 ? 0 : _packets[lo].Start;
            _skipTo = sample;
            _leftCount = 0;
            _decoder.ResetState();
            _position = (sample - _preSkip) * WaveFormat.BlockAlign;
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var floats = count / 4 / _channels * _channels;
        var written = 0;
        while (written < floats)
        {
            if (_leftCount == 0 && !DecodeNext()) break;
            var n = Math.Min(_leftCount, floats - written);
            Buffer.BlockCopy(_left, _leftStart * 4, buffer, offset + written * 4, n * 4);
            _leftStart += n;
            _leftCount -= n;
            written += n;
        }
        _position += written * 4;
        return written * 4;
    }

    /// <summary>Decodes the next packet into what's left to hand out (false at the end).</summary>
    private bool DecodeNext()
    {
        while (_next < _packets.Count && _at < _end)
        {
            var (start, data) = _packets[_next++];
            int frames;
            try { frames = _decoder.Decode(data, _pcm, _pcm.Length / _channels, false); }
            catch { frames = OggOpus.Samples(data); Array.Clear(_pcm, 0, frames * _channels); }   // a broken packet: silence
            _at = start + frames;
            // only the part from the seek (or after the padding) up to the end
            var from = (int)Math.Clamp(_skipTo - start, 0, frames);
            var to = (int)Math.Clamp(_end - start, 0, frames);
            if (to <= from) continue;
            _left = _pcm;
            _leftStart = from * _channels;
            _leftCount = (to - from) * _channels;
            if (_gain != 1f)
                for (var i = _leftStart; i < _leftStart + _leftCount; i++) _pcm[i] *= _gain;
            return true;
        }
        return false;
    }

    /// <summary>All packets of the first logical stream, and the last page's granule position.</summary>
    private static List<byte[]> ReadPackets(byte[] d, out long lastGranule)
    {
        var packets = new List<byte[]>();
        var building = new MemoryStream();
        uint? serial = null;
        lastGranule = 0;
        var pos = 0;
        while (pos + 27 <= d.Length)
        {
            if (!d.AsSpan(pos, 4).SequenceEqual("OggS"u8))
            {
                // damaged: look for the next page
                var found = d.AsSpan(pos + 1).IndexOf("OggS"u8);
                if (found < 0) break;
                pos += 1 + found;
                continue;
            }
            var flags = d[pos + 5];
            var granule = BitConverter.ToInt64(d, pos + 6);
            var pageSerial = BitConverter.ToUInt32(d, pos + 14);
            int segments = d[pos + 26];
            if (pos + 27 + segments > d.Length) break;
            var body = pos + 27 + segments;
            var size = 0;
            for (var i = 0; i < segments; i++) size += d[pos + 27 + i];
            if (body + size > d.Length) break;
            serial ??= pageSerial;
            if (pageSerial == serial)
            {
                if ((flags & 1) == 0 && building.Length > 0) building.SetLength(0);   // a lost continuation
                var at = body;
                for (var i = 0; i < segments; i++)
                {
                    var len = d[pos + 27 + i];
                    building.Write(d, at, len);
                    at += len;
                    if (len < 255)
                    {
                        packets.Add(building.ToArray());
                        building.SetLength(0);
                    }
                }
                if (granule >= 0) lastGranule = granule;
            }
            pos = body + size;
        }
        return packets;
    }
}
