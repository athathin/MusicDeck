using System.Runtime.InteropServices;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.MediaFoundation;
using NAudio.Wave;

namespace MusicDeck.Services;

/// <summary>
/// Media Foundation seeks to the nearest point it can start decoding from at or before the time asked, and for YouTube's
/// .m4a and .webm that can be over 5 s early (measured). NAudio doesn't say where it landed, so the song played from
/// seconds earlier while MusicDeck thought it was at the time asked (a clicked lyric line lit up seconds before it was
/// sung). These readers keep the Media Foundation reader they use, so <see cref="Landing"/> can ask it where a seek really
/// lands; <see cref="OpenTrack"/> then skips the decoded sound up to the exact time.
/// </summary>
internal interface IExactSeek
{
    /// <summary>Where decoding really starts when seeking to [at], or null when it can't say.</summary>
    TimeSpan? Landing(TimeSpan at);
}

internal static class ExactSeek
{
    private const int FirstAudioStream = unchecked((int)0xFFFFFFFD);

    public static TimeSpan? Landing(IMFSourceReader? reader, TimeSpan at)
    {
        if (reader is null) return null;
        try
        {
            var position = PropVariant.FromLong(at.Ticks);   // 100 ns units
            var ptr = Marshal.AllocHGlobal(Marshal.SizeOf(position));
            try
            {
                Marshal.StructureToPtr(position, ptr, false);
                reader.SetCurrentPosition(Guid.Empty, ptr);
            }
            finally { Marshal.FreeHGlobal(ptr); }
            for (var i = 0; i < 16; i++)
            {
                reader.ReadSample(FirstAudioStream, 0, out _, out var flags, out var timestamp, out var sample);
                if (sample is not null)
                {
                    Marshal.ReleaseComObject(sample);
                    return TimeSpan.FromTicks((long)timestamp);
                }
                if ((flags & MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_ENDOFSTREAM) != 0) return null;
            }
        }
        catch (Exception e) when (e is COMException or InvalidComObjectException or InvalidCastException) { }
        return null;
    }
}

/// <summary>A file or an address, read by Media Foundation, that can seek exactly.</summary>
internal sealed class ExactFileReader(string source, MediaFoundationReader.MediaFoundationReaderSettings settings)
    : MediaFoundationReader(source, settings), IExactSeek
{
    private IMFSourceReader? _mf;

    protected override IMFSourceReader CreateReader(MediaFoundationReaderSettings settings) => _mf = base.CreateReader(settings);

    public TimeSpan? Landing(TimeSpan at) => ExactSeek.Landing(_mf, at);
}

/// <summary>A stream (the app's own download, or a song in memory), read by Media Foundation, that can seek exactly.</summary>
internal sealed class ExactStreamReader(System.IO.Stream stream, MediaFoundationReader.MediaFoundationReaderSettings settings)
    : StreamMediaFoundationReader(stream, settings), IExactSeek
{
    private IMFSourceReader? _mf;

    protected override IMFSourceReader CreateReader(MediaFoundationReaderSettings settings) => _mf = base.CreateReader(settings);

    public TimeSpan? Landing(TimeSpan at) => ExactSeek.Landing(_mf, at);
}
