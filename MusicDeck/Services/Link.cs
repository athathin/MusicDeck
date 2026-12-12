using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;

namespace MusicDeck.Services;

/// <summary>A song as the PC and the phone tell each other about it: a path inside the music folder, or a YouTube id.</summary>
internal sealed class LinkSong
{
    /// <summary>Relative to the music folder, forward slashes (the same file on both, through SyncDeck).</summary>
    public string? Path { get; set; }
    public string? Yt { get; set; }
    /// <summary>A SoundCloud, Bandcamp or Spotify song's id ("sc:…", "bc:…", "sp:…"); YouTube songs use <see cref="Yt"/>.</summary>
    public string? Stream { get; set; }
    public string Artist { get; set; } = "";
    public string Title { get; set; } = "";
    public string Album { get; set; } = "";
    public double Seconds { get; set; }

    public static LinkSong Of(Song s)
    {
        string? rel = null;
        if (!s.IsStream)
        {
            var r = System.IO.Path.GetRelativePath(Store.Current.MusicPath, s.Id);
            rel = r.StartsWith("..", StringComparison.Ordinal) || System.IO.Path.IsPathRooted(r) ? null : r.Replace('\\', '/');
        }
        return new LinkSong { Path = rel, Yt = s.IsYouTube ? s.StreamId : null, Stream = s.IsStream && !s.IsYouTube ? s.Id : null, Artist = s.Artist, Title = s.Title, Album = s.Album, Seconds = s.Seconds };
    }

    /// <summary>The song here: the same file, else a song of yours with the same artist and title, else the stream.</summary>
    public Song? Resolve(Dictionary<string, Song>? byKey = null)
    {
        if (Path is { Length: > 0 })
        {
            try
            {
                var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(Store.Current.MusicPath, Path.Replace('/', System.IO.Path.DirectorySeparatorChar)));
                if (full.StartsWith(Store.Current.MusicPath, StringComparison.OrdinalIgnoreCase) && File.Exists(full)) return Library.Get(full) ?? Library.Read(full);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { }
        }
        var probe = new Song { Id = "x", Artist = Artist, Title = Title };
        byKey ??= Library.ByName();
        if (byKey.TryGetValue(probe.NameKey, out var mine)) return mine;
        if (Yt is { Length: 11 }) return new Song { Id = Streaming.Prefix + Yt, Artist = Artist, Title = Title, Album = Album, Seconds = Seconds };
        if (Stream is { } sid && Streaming.IsStreamId(sid)) return new Song { Id = sid, Artist = Artist, Title = Title, Album = Album, Seconds = Seconds };
        return null;
    }
}

/// <summary>Songs the phone adds to the PC's queue (listening together): after the one playing, or at the end.</summary>
internal sealed class LinkAdd
{
    public List<LinkSong> Items { get; set; } = [];
    public bool Next { get; set; }
}

internal sealed class LinkQueue
{
    public List<LinkSong> Items { get; set; } = [];
    public int Index { get; set; }
    public double Position { get; set; }
    public bool Playing { get; set; }
}

/// <summary>
/// The phone link: the phone (paired once with a code) sees what's playing, controls it, and moves the music between
/// the PC and the phone. Plain HTTP on port 47870, home network only; a paired phone's token on every request but pairing.
/// UDP 47870 answers "where is MusicDeck?".
/// </summary>
internal static class Link
{
    public const int Port = 47870;
    public const string DiscoverMessage = "MusicDeck-Discover-1";
    private static int TestPort => int.TryParse(Environment.GetEnvironmentVariable("MUSICDECK_PORT"), out var p) ? p : Port + 1;

    private static WebApplication? _web;
    private static UdpClient? _udp;
    private static CancellationTokenSource? _stop;
    private static System.Windows.Threading.Dispatcher _ui = null!;
    private static string? _code;
    private static DateTime _codeUntil;
    private static int _wrongTries;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static bool Running => _web is not null;
    public static string? Problem { get; private set; }

    /// <summary>A phone paired or unpaired (for the Settings page).</summary>
    public static event Action? Changed;

    public static void Start(System.Windows.Threading.Dispatcher ui)
    {
        _ui = ui;
        Store.Changed += () => ui.BeginInvoke(Apply);
        Apply();
    }

    private static void Apply()
    {
        if (Store.Current.PhoneLink && _web is null) Open();
        else if (!Store.Current.PhoneLink && _web is not null) Close();
    }

    private static void Open()
    {
        try
        {
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(k =>
            {
                k.AddServerHeader = false;
                k.Limits.MaxRequestBodySize = 4 * 1024 * 1024;
                // a test copy listens on this PC only (no firewall question, nothing on the network)
                if (App.IsTestCopy) k.ListenLocalhost(TestPort, l => l.Protocols = HttpProtocols.Http1);
                else k.ListenAnyIP(Port, l => l.Protocols = HttpProtocols.Http1);
            });
            var web = builder.Build();
            web.Use(Guard);
            Map(web);
            web.StartAsync().GetAwaiter().GetResult();
            _web = web;
            Problem = null;
            _stop = new CancellationTokenSource();
            try
            {
                _udp = new UdpClient(new IPEndPoint(App.IsTestCopy ? IPAddress.Loopback : IPAddress.Any, App.IsTestCopy ? TestPort : Port));
                _ = Discovery(_udp, _stop.Token);
            }
            catch (SocketException) { _udp = null; }
        }
        catch (Exception e)
        {
            Log.Write(e, "Phone link");
            Problem = e is IOException or SocketException || e.InnerException is SocketException
                ? $"Port {Port} is taken by another program." : e.Message;
            _web = null;
        }
        Changed?.Invoke();
    }

    private static void Close()
    {
        _stop?.Cancel();
        _udp?.Dispose();
        _udp = null;
        var web = _web;
        _web = null;
        if (web is not null) Task.Run(async () => { try { await web.StopAsync(TimeSpan.FromSeconds(2)); await web.DisposeAsync(); } catch { } });
        Changed?.Invoke();
    }

    public static void Shutdown() => Close();

    /// <summary>A pairing code, good for ten minutes (a new one each time it's asked for after that).</summary>
    public static string Code()
    {
        if (_code is null || DateTime.UtcNow > _codeUntil)
        {
            _code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
            _codeUntil = DateTime.UtcNow.AddMinutes(10);
            _wrongTries = 0;
            if (App.IsTestCopy) Log.Write("Test copy pairing code: " + _code);
        }
        return _code;
    }

    internal static bool IsHomeNetwork(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
            return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] is >= 64 and <= 127);
        return address.AddressFamily == AddressFamily.InterNetworkV6 && (address.IsIPv6LinkLocal || (b[0] & 0xFE) == 0xFC);
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static async Task Guard(HttpContext c, RequestDelegate next)
    {
        if (c.Connection.RemoteIpAddress is not { } remote || !IsHomeNetwork(remote)) { c.Response.StatusCode = 403; return; }
        var path = c.Request.Path.Value ?? "";
        if (path is "/musicdeck" or "/pair") { await next(c); return; }
        var auth = c.Request.Headers.Authorization.ToString();
        var token = auth.StartsWith("Bearer ", StringComparison.Ordinal) ? auth[7..].Trim() : "";
        var hash = token.Length > 0 ? Hash(token) : "";
        if (hash.Length == 0 || !Store.Current.PairedPhones.Any(p => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(p.TokenHash), Encoding.ASCII.GetBytes(hash))))
        {
            c.Response.StatusCode = 401;
            await c.Response.WriteAsJsonAsync(new { error = "Pair the phone again: Settings › Phone link on the PC." }, Json);
            return;
        }
        await next(c);
    }

    /// <summary>Runs on the UI thread (the player lives there).</summary>
    private static Task<T> Ui<T>(Func<T> f) => _ui.InvokeAsync(f).Task;

    private static void Map(WebApplication web)
    {
        web.MapGet("/musicdeck", () => Results.Json(new { app = "MusicDeck", name = Environment.MachineName, version = 1 }, Json));

        web.MapPost("/pair", async (HttpContext c) =>
        {
            var body = await JsonSerializer.DeserializeAsync<Dictionary<string, string>>(c.Request.Body, Json) ?? [];
            var given = body.GetValueOrDefault("code", "").Trim();
            var device = body.GetValueOrDefault("device", "Phone").Trim();
            var ok = await Ui(() =>
            {
                if (_code is null || DateTime.UtcNow > _codeUntil || _wrongTries >= 5) return (string?)null;
                if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(given.PadRight(6)), Encoding.ASCII.GetBytes(_code)))
                {
                    if (++_wrongTries >= 5) _code = null;   // guessing: a new code has to be shown
                    return null;
                }
                var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                var name = device.Length is > 0 and <= 60 ? device : "Phone";
                Store.Update(s => s.PairedPhones = [.. s.PairedPhones.Where(p => p.Name != name), new PairedPhone { Name = name, TokenHash = Hash(token) }]);
                _code = null;
                Changed?.Invoke();
                return token;
            });
            return ok is null
                ? Results.Json(new { error = "That code isn't right (or it expired): look at Settings › Phone link on the PC." }, Json, statusCode: 403)
                : Results.Json(new { token = ok, name = Environment.MachineName }, Json);
        });

        web.MapGet("/state", () => Ui(() =>
        {
            var song = Player.Current;
            return Results.Json(new
            {
                song = song is null ? null : LinkSong.Of(song),
                state = Player.State.ToString().ToLowerInvariant(),
                position = Player.Position.TotalSeconds,
                duration = Player.Duration.TotalSeconds,
                volume = Store.Current.Volume,
                shuffle = Player.Shuffle,
                repeat = Player.Repeat,
                index = Player.Index,
                count = Player.Queue.Count,
                next = Player.Index + 1 < Player.Queue.Count ? LinkSong.Of(Player.Queue[Player.Index + 1]) : null
            }, Json);
        }));

        web.MapPost("/control", async (HttpContext c) =>
        {
            using var doc = await JsonDocument.ParseAsync(c.Request.Body);
            var what = doc.RootElement.TryGetProperty("do", out var d) ? d.GetString() : null;
            var value = doc.RootElement.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
            await Ui(() =>
            {
                switch (what)
                {
                    case "toggle": Player.Toggle(); break;
                    case "play": if (Player.State != PlayState.Playing) Player.Toggle(); break;
                    case "pause": Player.Pause(); break;
                    case "next": Player.Next(); break;
                    case "previous": Player.Previous(); break;
                    case "seek": Player.Seek(TimeSpan.FromSeconds(Math.Max(0, value))); break;
                    case "volume": Player.SetVolume(value); break;
                    case "shuffle": Player.ToggleShuffle(); break;
                    case "repeat": Player.CycleRepeat(); break;
                }
                return 0;
            });
            return Results.Json(new { ok = true }, Json);
        });

        // listening together: the phone plays the same song at the same moment. The position is what the speakers play
        // now (handed-out sound minus what's still in Windows' buffer), read at the same instant as the clock.
        web.MapGet("/together", () => Ui(() =>
        {
            var song = Player.Current;
            var playing = Player.State == PlayState.Playing;
            var heard = Player.Position - (playing ? Player.OutputLag : TimeSpan.Zero);
            var at = (DateTime.UtcNow - DateTime.UnixEpoch).TotalMilliseconds;
            return Results.Json(new
            {
                song = song is null ? null : LinkSong.Of(song),
                next = Player.Index + 1 < Player.Queue.Count ? LinkSong.Of(Player.Queue[Player.Index + 1]) : null,
                state = Player.State.ToString().ToLowerInvariant(),
                position = Math.Max(0, heard.TotalSeconds),
                duration = Player.Duration.TotalSeconds,
                at
            }, Json);
        }));

        // the queue, to carry on on the phone (take=1: the PC pauses)
        web.MapGet("/queue", (Func<HttpContext, Task<IResult>>)(c => Ui(() =>
        {
            var q = new LinkQueue
            {
                Items = Player.Queue.Select(LinkSong.Of).ToList(),
                Index = Math.Max(0, Player.Index),
                Position = Player.Position.TotalSeconds,
                Playing = Player.State is PlayState.Playing or PlayState.Loading
            };
            if (c.Request.Query["take"] == "1") Player.Pause();
            return Results.Json(q, Json);
        })));

        // the phone's queue, to carry on here
        web.MapPost("/queue", async (HttpContext c) =>
        {
            var q = await JsonSerializer.DeserializeAsync<LinkQueue>(c.Request.Body, Json);
            if (q is null || q.Items.Count == 0) return Results.Json(new { error = "Nothing to play." }, Json, statusCode: 400);
            var played = await Ui(() => Player.Load(q));
            return played == 0 ? Results.Json(new { error = "None of those songs are on the PC, and streaming is off." }, Json, statusCode: 409) : Results.Json(new { ok = true, songs = played }, Json);
        });

        // songs from the phone into the queue here (listening together: both then play them)
        web.MapPost("/queue/add", async (HttpContext c) =>
        {
            var add = await JsonSerializer.DeserializeAsync<LinkAdd>(c.Request.Body, Json);
            if (add is null || add.Items.Count == 0) return Results.Json(new { error = "Nothing to add." }, Json, statusCode: 400);
            var added = await Ui(() => Player.Add(add));
            return added == 0 ? Results.Json(new { error = "None of those songs are on the PC, and streaming is off." }, Json, statusCode: 409) : Results.Json(new { ok = true, songs = added }, Json);
        });

        web.MapGet("/cover", async () =>
        {
            var song = await Ui(() => Player.Current);
            return song is { IsStream: false } && Library.Cover(song) is { } bytes ? Results.Bytes(bytes, "image/jpeg") : Results.NotFound();
        });
    }

    private static async Task Discovery(UdpClient udp, CancellationToken stop)
    {
        var answer = JsonSerializer.SerializeToUtf8Bytes(new { app = "MusicDeck", name = Environment.MachineName, port = Port, version = 1 }, Json);
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var got = await udp.ReceiveAsync(stop);
                if (!IsHomeNetwork(got.RemoteEndPoint.Address) || Encoding.ASCII.GetString(got.Buffer) != DiscoverMessage) continue;
                await udp.SendAsync(answer, got.RemoteEndPoint, stop);
            }
            catch (OperationCanceledException) { return; }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { }
        }
    }
}
