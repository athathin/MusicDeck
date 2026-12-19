using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;

namespace MusicDeck.Services;

/// <summary>
/// A streamed song's address read like a file: seekable, fetched a piece at a time with HTTP range requests, the next piece
/// always on its way while one plays (reading happens on the sound thread, which mustn't wait for the network). Media
/// Foundation decodes it; its own web reader refuses some of YouTube's addresses that answer normally.
/// </summary>
internal sealed class HttpRangeStream : Stream
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    /// <summary>YouTube slows down requests for a whole file: a megabyte at a time (about a minute of music).</summary>
    private const long Piece = 1 << 20;

    private readonly string _url;
    private readonly long _length;
    private readonly object _gate = new();
    private long _position;
    private byte[] _buffer = [];
    private long _bufferStart = -1;
    private Task<byte[]>? _ahead;
    private long _aheadStart = -1;
    private readonly CancellationTokenSource _closed = new();

    public HttpRangeStream(string url)
    {
        _url = url;
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Range = new RangeHeaderValue(0, 0);
        using var resp = Http.Send(req, HttpCompletionOption.ResponseHeadersRead);
        if (!resp.IsSuccessStatusCode) throw new IOException($"YouTube answered {(int)resp.StatusCode} {resp.ReasonPhrase}.");
        _length = resp.Content.Headers.ContentRange?.Length ?? resp.Content.Headers.ContentLength
                  ?? throw new IOException("YouTube didn't say how long the song is.");
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _length;

    public override long Position
    {
        get { lock (_gate) return _position; }
        set { lock (_gate) _position = Math.Clamp(value, 0, _length); }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        lock (_gate)
        {
            if (_position >= _length || count <= 0) return 0;
            if (_bufferStart < 0 || _position < _bufferStart || _position >= _bufferStart + _buffer.Length) Load(_position);
            var at = (int)(_position - _bufferStart);
            var n = Math.Min(count, _buffer.Length - at);
            Array.Copy(_buffer, at, buffer, offset, n);
            _position += n;
            return n;
        }
    }

    /// <summary>Makes the piece holding [start] the current one (the one fetched ahead when it is that one), then asks for the next.</summary>
    private void Load(long start)
    {
        if (_ahead is not null && _aheadStart <= start && start < _aheadStart + Piece)
        {
            try
            {
                var data = _ahead.GetAwaiter().GetResult();
                if (start < _aheadStart + data.Length)
                {
                    _buffer = data;
                    _bufferStart = _aheadStart;
                }
            }
            catch (Exception e) when (e is IOException or HttpRequestException or TaskCanceledException) { }
            _ahead = null;
        }
        if (_bufferStart < 0 || start < _bufferStart || start >= _bufferStart + _buffer.Length)
        {
            // a jump (seeking), or the piece ahead failed: fetch from here
            var from = start / Piece * Piece;
            _buffer = Fetch(from, _closed.Token).GetAwaiter().GetResult();
            _bufferStart = from;
        }
        var next = _bufferStart + _buffer.Length;
        if (next < _length && (_ahead is null || _aheadStart != next))
        {
            _aheadStart = next;
            _ahead = Task.Run(() => Fetch(next, _closed.Token));
            // read ahead and never needed (the song was closed or skipped): its error isn't one
            _ahead.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }
    }

    private async Task<byte[]> Fetch(long start, CancellationToken stop)
    {
        var end = Math.Min(start + Piece, _length) - 1;
        Exception? last = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, _url);
                req.Headers.Range = new RangeHeaderValue(start, end);
                using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, stop);
                if (!resp.IsSuccessStatusCode) throw new IOException($"YouTube answered {(int)resp.StatusCode} {resp.ReasonPhrase}.");
                var data = await resp.Content.ReadAsByteArrayAsync(stop);
                if (data.Length == 0) throw new IOException("YouTube sent nothing.");
                return data;
            }
            catch (Exception e) when (!stop.IsCancellationRequested && e is IOException or HttpRequestException or TaskCanceledException)
            {
                last = e;
                await Task.Delay(500 * (attempt + 1), stop);
            }
        }
        throw new IOException("The song stopped coming: " + last!.Message, last);
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        lock (_gate)
        {
            _position = Math.Clamp(origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                _ => _length + offset
            }, 0, _length);
            return _position;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_closed.IsCancellationRequested)
        {
            _closed.Cancel();
            _closed.Dispose();
        }
        base.Dispose(disposing);
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
