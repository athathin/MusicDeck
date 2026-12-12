using NAudio.Wave;

namespace MusicDeck.Services;

/// <summary>
/// Plays 48 kHz stereo sound faster or slower. Pitch with the speed (slowed / sped-up versions): read at another rate.
/// Pitch kept: WSOLA time-stretching (40 ms pieces laid down at the new speed, each moved up to 12 ms to where it fits the
/// last one best, joined over 10 ms).
/// </summary>
internal sealed class TempoProvider(ISampleProvider source, double speed, bool keepPitch) : ISampleProvider
{
    private const int Piece = 1920, Join = 480, Look = 576;

    public WaveFormat WaveFormat => source.WaveFormat;
    public double Speed => speed;

    private float[] _in = new float[1 << 15];
    private int _inLen;        // floats held (2 a frame)
    private bool _ended;

    /// <summary>Holds at least <paramref name="frames"/> frames, unless the song ended first.</summary>
    private bool Fill(int frames)
    {
        while (_inLen < frames * 2 && !_ended)
        {
            if (_in.Length < frames * 2 + 8192) Array.Resize(ref _in, frames * 4 + 8192);
            var n = source.Read(_in, _inLen, Math.Min(_in.Length - _inLen, 8192) & ~1);
            if (n <= 0) _ended = true;
            else _inLen += n;
        }
        return _inLen >= frames * 2;
    }

    private void Drop(int frames)
    {
        frames = Math.Min(frames, _inLen / 2);
        if (frames <= 0) return;
        Array.Copy(_in, frames * 2, _in, 0, _inLen - frames * 2);
        _inLen -= frames * 2;
    }

    public int Read(float[] buffer, int offset, int count) => keepPitch ? Stretched(buffer, offset, count & ~1) : Resampled(buffer, offset, count & ~1);

    // ---------- pitch with the speed ----------

    private double _phase;

    private int Resampled(float[] buffer, int offset, int count)
    {
        var done = 0;
        while (done < count)
        {
            var i = (int)_phase;
            if (!Fill(i + 2)) break;
            var f = (float)(_phase - i);
            var a = i * 2;
            buffer[offset + done] = _in[a] + (_in[a + 2] - _in[a]) * f;
            buffer[offset + done + 1] = _in[a + 1] + (_in[a + 3] - _in[a + 1]) * f;
            done += 2;
            _phase += speed;
            if (_phase > 8192) { var d = (int)_phase - 1; Drop(d); _phase -= d; }
        }
        return done;
    }

    // ---------- pitch kept ----------

    private readonly float[] _tail = new float[Join * 2];
    private readonly float[] _out = new float[(Piece - Join) * 2];
    private int _outLen, _outAt;
    private double _pos;
    private bool _first = true, _padded;

    private int Stretched(float[] buffer, int offset, int count)
    {
        var done = 0;
        while (done < count)
        {
            if (_outAt >= _outLen && !NextPiece()) break;
            var n = Math.Min(count - done, _outLen - _outAt);
            Array.Copy(_out, _outAt, buffer, offset + done, n);
            _outAt += n;
            done += n;
        }
        return done;
    }

    private bool NextPiece()
    {
        var p0 = (int)_pos;
        var need = p0 + Look + Piece;
        if (!Fill(need))
        {
            // the song's end: one last piece padded with silence, then nothing
            if (_padded || _inLen / 2 <= p0 + Join) return false;
            if (_in.Length < need * 2) Array.Resize(ref _in, need * 2);
            Array.Clear(_in, _inLen, need * 2 - _inLen);
            _inLen = need * 2;
            _padded = true;
        }
        var best = 0;
        if (!_first)
        {
            // where the next piece's start sounds most like what follows the last one (mono, every other frame)
            var bestScore = double.NegativeInfinity;
            for (var k = 0; k < Look; k += 2)
            {
                double c = 0, e = 1e-9;
                var b = (p0 + k) * 2;
                for (var j = 0; j < Join * 2; j += 4)
                {
                    var x = _in[b + j] + _in[b + j + 1];
                    c += x * (_tail[j] + _tail[j + 1]);
                    e += x * x;
                }
                var score = c / Math.Sqrt(e);
                if (score > bestScore) { bestScore = score; best = k; }
            }
        }
        var s = (p0 + best) * 2;
        for (var j = 0; j < Join; j++)
        {
            var w = (float)j / Join;
            var a = s + j * 2;
            _out[j * 2] = _first ? _in[a] * w : _tail[j * 2] * (1 - w) + _in[a] * w;
            _out[j * 2 + 1] = _first ? _in[a + 1] * w : _tail[j * 2 + 1] * (1 - w) + _in[a + 1] * w;
        }
        Array.Copy(_in, s + Join * 2, _out, Join * 2, (Piece - 2 * Join) * 2);
        Array.Copy(_in, s + (Piece - Join) * 2, _tail, 0, Join * 2);
        _outLen = (Piece - Join) * 2;
        _outAt = 0;
        _first = false;
        _pos += (Piece - Join) * speed;
        var drop = (int)_pos;
        Drop(drop);
        _pos -= drop;
        return true;
    }
}
