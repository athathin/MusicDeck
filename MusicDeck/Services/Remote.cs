using System.IO;
using System.Windows.Threading;

namespace MusicDeck.Services;

/// <summary>
/// One thing for a device to do, sent either way (the phone to the PC through POST /control, the PC to the phone as the
/// answer to its POST /phone). Positions are seconds; queue places count from the start of the whole queue.
/// </summary>
/// <remarks>
/// toggle, play, pause, next, previous, seek (Value), volume (Value 0–1), shuffle, repeat, playAt (To), remove (To),
/// move (Value → To), clear, load (Queue, Shuffle: play this list), add (Items, Value 1 = next), radio (Items[0]),
/// sleep (Value minutes, -1 = end of song, 0 = off; To = fade seconds), take (Queue: you play now), give (send me your
/// queue: I play now).
/// </remarks>
internal sealed class LinkCommand
{
    public string Do { get; set; } = "";
    public double? Value { get; set; }
    public int? To { get; set; }
    public LinkQueue? Queue { get; set; }
    public List<LinkSong>? Items { get; set; }
    public bool? Shuffle { get; set; }
}

/// <summary>What a device is playing, as it tells the other: the song, where it is, and a piece of the queue around it.</summary>
internal sealed class DeviceState
{
    public string Name { get; set; } = "";
    public LinkSong? Song { get; set; }
    /// <summary>playing, loading, paused or stopped.</summary>
    public string State { get; set; } = "stopped";
    public double Position { get; set; }
    public double Duration { get; set; }
    public double Volume { get; set; } = 1;
    public bool Shuffle { get; set; }
    /// <summary>off, all or one.</summary>
    public string Repeat { get; set; } = "off";
    /// <summary>Songs of the queue from <see cref="QueueStart"/> on (not all of a long one).</summary>
    public List<LinkSong> Queue { get; set; } = [];
    public int QueueStart { get; set; }
    /// <summary>The playing song's place in the whole queue.</summary>
    public int Index { get; set; } = -1;
    public int Count { get; set; }

    /// <summary>The window of the queue a device sends: a few songs back, then up to 200 ahead.</summary>
    public static (int Start, int End) Window(int index, int count)
    {
        var start = Math.Clamp(index - 20, 0, Math.Max(0, count));
        return (start, Math.Min(count, Math.Max(start, index) + 200));
    }
}

/// <summary>The phone's POST /phone: what it's playing; with Wait it waits (up to 25 s) for something to do.</summary>
internal sealed class PhoneSync
{
    public DeviceState State { get; set; } = new();
    public bool Wait { get; set; }
}

/// <summary>
/// The other device the controls play on. The PC is where the phone connects
/// (<see cref="Link"/>): a paired phone keeps asking it for things to do and says what it plays. When the music is on
/// the phone, <see cref="Player"/> shows the phone's song and sends its controls there.
/// </summary>
internal static class Remote
{
    private sealed class Phone(string name)
    {
        public string Name { get; } = name;
        public DeviceState State = new();
        public DateTime Seen, StateAt;
        // what the controls here just asked for: a state from the phone that doesn't show it yet is older (it was on its way)
        public string? ExpectState;
        public double? ExpectPosition;
        public DateTime ExpectUntil;
        public readonly List<(LinkCommand Command, DateTime At)> Pending = [];
        public TaskCompletionSource Signal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>A phone that hasn't asked for this long has gone (closed, asleep, off the network).</summary>
    private static readonly TimeSpan Gone = TimeSpan.FromSeconds(45);

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Phone> Phones = [];
    private static Dispatcher _ui = null!;
    private static readonly DispatcherTimer Check = new() { Interval = TimeSpan.FromSeconds(2) };
    private static string? _target;
    private static DateTime _givingSince;
    private static string? _shownKey;
    private static Song? _shownSong;
    private static List<Song> _shownQueue = [];
    private static int _shownQueueVersion = -1, _queueVersion;

    /// <summary>Phones came or went, or the music moved (UI thread).</summary>
    public static event Action? Changed;

    public static void Start(Dispatcher ui)
    {
        _ui = ui;
        Check.Tick += (_, _) =>
        {
            // the phone playing the music went away: the controls are this PC's again
            if (_target is null) Check.Stop();
            else if (!Alive(_target)) { Target(null); Raise(); }
            else if (_givingSince != default && DateTime.UtcNow - _givingSince > TimeSpan.FromSeconds(6))
            {
                // asked for the music back and the phone never sent it: play here what was last known
                _givingSince = default;
                Target(null);
                Raise();
            }
        };
    }

    /// <summary>Where the controls go; the check for a phone gone quiet runs only while they go to one.</summary>
    private static void Target(string? name)
    {
        _target = name;
        if (name is null) Check.Stop(); else Check.Start();
    }

    /// <summary>The music plays on a phone (its name), not on this PC.</summary>
    public static bool Active => _target is not null;
    public static string? Playing => _target;

    /// <summary>Phones that are reachable now (their names).</summary>
    public static List<string> Devices()
    {
        lock (Gate) return Phones.Values.Where(p => DateTime.UtcNow - p.Seen < Gone).Select(p => p.Name).OrderBy(n => n).ToList();
    }

    private static bool Alive(string name) { lock (Gate) return Phones.TryGetValue(name, out var p) && DateTime.UtcNow - p.Seen < Gone; }

    private static DeviceState Shown() { lock (Gate) return _target is not null && Phones.TryGetValue(_target, out var p) ? p.State : new DeviceState(); }
    private static DateTime ShownAt() { lock (Gate) return _target is not null && Phones.TryGetValue(_target, out var p) ? p.StateAt : DateTime.UtcNow; }

    // ---------- what the player shows while the music is on the phone ----------

    public static PlayState State => Shown().State switch { "playing" => PlayState.Playing, "loading" => PlayState.Loading, "paused" => PlayState.Paused, _ => PlayState.Stopped };

    public static Song? Song
    {
        get
        {
            var s = Shown().Song;
            var key = s is null ? null : s.Path ?? s.Yt ?? s.Stream ?? s.Artist + "|" + s.Title;
            if (key != _shownKey) { _shownKey = key; _shownSong = s is null ? null : Here(s); }
            return _shownSong;
        }
    }

    public static TimeSpan Position
    {
        get
        {
            var s = Shown();
            var at = s.Position + (s.State == "playing" ? (DateTime.UtcNow - ShownAt()).TotalSeconds : 0);
            return TimeSpan.FromSeconds(Math.Clamp(at, 0, s.Duration > 0 ? s.Duration : double.MaxValue));
        }
    }

    public static TimeSpan Duration => TimeSpan.FromSeconds(Shown().Duration);
    public static bool Shuffle => Shown().Shuffle;
    public static string Repeat => Shown().Repeat;
    public static double Volume => Shown().Volume;

    /// <summary>The piece of the phone's queue it sent, as songs here.</summary>
    public static IReadOnlyList<Song> Queue
    {
        get
        {
            if (_shownQueueVersion != _queueVersion)
            {
                _shownQueueVersion = _queueVersion;
                var byKey = Library.ByName();
                _shownQueue = Shown().Queue.Select(l => Here(l, byKey)).ToList();
            }
            return _shownQueue;
        }
    }

    public static int Index { get { var s = Shown(); return s.Index < 0 ? -1 : s.Index - s.QueueStart; } }
    public static int QueueStart => Shown().QueueStart;

    /// <summary>A song of the phone's as a song here: the same file or stream, else one to show (nothing to play here).</summary>
    private static Song Here(LinkSong s, Dictionary<string, Song>? byKey = null) => s.Resolve(byKey) ?? new Song
    {
        Id = s.Path is { Length: > 0 } p ? Path.Combine(Store.Current.MusicPath, p.Replace('/', Path.DirectorySeparatorChar)) : "phone:" + s.Artist + "|" + s.Title,
        Artist = s.Artist, Title = s.Title, Album = s.Album, Seconds = s.Seconds
    };

    // ---------- talking to the phone ----------

    /// <summary>Something for the phone playing the music to do (a slider's many moves become its last one).</summary>
    public static void Send(LinkCommand c)
    {
        if (_target is not { } name) return;
        SendTo(name, c);
        // shown at once; the phone's own answer follows
        lock (Gate)
        {
            if (Phones.TryGetValue(name, out var p))
            {
                var s = p.State;
                switch (c.Do)
                {
                    case "pause": Freeze(p); s.State = "paused"; Expect(p, "paused", null); break;
                    case "play": Freeze(p); s.State = "playing"; Expect(p, "playing", null); break;
                    case "seek": Freeze(p); s.Position = c.Value ?? 0; Expect(p, p.ExpectState, s.Position); break;
                    case "volume": s.Volume = c.Value ?? s.Volume; break;
                    case "shuffle": s.Shuffle = !s.Shuffle; break;
                    case "repeat": s.Repeat = s.Repeat switch { "off" => "all", "all" => "one", _ => "off" }; break;
                }
            }
        }
        Raise();
    }

    private static void Expect(Phone p, string? state, double? position)
    {
        p.ExpectState = state;
        p.ExpectPosition = position;
        p.ExpectUntil = DateTime.UtcNow.AddSeconds(4);
    }

    /// <summary>
    /// A state from the phone that doesn't show yet what the controls here asked for (it left the phone before the
    /// command got there) keeps the asked-for state and position shown, for up to 4 s.
    /// </summary>
    private static void KeepAsked(Phone p, DeviceState incoming)
    {
        if (p.ExpectState is null && p.ExpectPosition is null) return;
        if (DateTime.UtcNow > p.ExpectUntil) { p.ExpectState = null; p.ExpectPosition = null; return; }
        var shown = p.State;
        var shownAt = shown.Position + (shown.State == "playing" ? (DateTime.UtcNow - p.StateAt).TotalSeconds : 0);
        var stateOk = p.ExpectState is null || (p.ExpectState == "playing" ? incoming.State is "playing" or "loading" : incoming.State == p.ExpectState);
        var positionOk = p.ExpectPosition is null || Math.Abs(incoming.Position - shownAt) < 2.5;
        if (stateOk && positionOk) { p.ExpectState = null; p.ExpectPosition = null; return; }
        incoming.State = shown.State;
        incoming.Position = shownAt;
    }

    /// <summary>Playing starts or stops: the position counted on so far becomes the shown one.</summary>
    private static void Freeze(Phone p)
    {
        var s = p.State;
        if (s.State == "playing") s.Position = Math.Clamp(s.Position + (DateTime.UtcNow - p.StateAt).TotalSeconds, 0, s.Duration > 0 ? s.Duration : double.MaxValue);
        p.StateAt = DateTime.UtcNow;
    }

    private static void SendTo(string name, LinkCommand c)
    {
        lock (Gate)
        {
            if (!Phones.TryGetValue(name, out var p)) return;
            if (c.Do is "volume" or "seek") p.Pending.RemoveAll(x => x.Command.Do == c.Do);
            p.Pending.Add((c, DateTime.UtcNow));
            p.Signal.TrySetResult();
        }
    }

    /// <summary>Plays the music on <paramref name="name"/> from here: the same queue, song and second; this PC goes quiet.</summary>
    public static void SwitchTo(string name)
    {
        if (_target == name || !Alive(name)) return;
        DeviceState? shown = null;
        if (_target is not null) { SendTo(_target, new LinkCommand { Do = "pause" }); }
        else
        {
            // shown at once as the phone's (its own answer follows within a second)
            shown = Link.LocalState();
            var q = Player.ToLink();
            Player.PauseHere();
            if (q.Items.Count > 0) SendTo(name, new LinkCommand { Do = "take", Queue = q });
        }
        Target(name);
        _givingSince = default;
        lock (Gate)
        {
            if (Phones.TryGetValue(name, out var p))
            {
                if (shown is not null) p.State = shown;
                if (p.State.State == "playing") p.State.State = "loading";
                p.StateAt = DateTime.UtcNow;
                _queueVersion++;
            }
        }
        Raise();
    }

    /// <summary>The music back on this PC: the phone sends its queue (POST /control take), then stops.</summary>
    public static void SwitchHere()
    {
        if (_target is not { } name) return;
        if (!Alive(name)) { Target(null); Raise(); return; }
        SendTo(name, new LinkCommand { Do = "give" });
        _givingSince = DateTime.UtcNow;
    }

    /// <summary>The phone took the music from here (it asked with give): the controls go to it.</summary>
    public static void PlayingOn(string name)
    {
        Target(name);
        _givingSince = default;
        Raise();
    }

    /// <summary>The music is on this PC now (the phone sent it, or controls it here).</summary>
    public static void PlayingHere()
    {
        if (_target is null) return;
        Target(null);
        _givingSince = default;
        Raise();
    }

    /// <summary>The phone's POST /phone: keeps its state; waits for something to do when it asks to. Any thread.</summary>
    public static async Task<List<LinkCommand>> Sync(string name, PhoneSync sync, CancellationToken stop)
    {
        Phone p;
        bool isNew;
        lock (Gate)
        {
            isNew = !Phones.TryGetValue(name, out p!) || DateTime.UtcNow - p.Seen >= Gone;
            if (!Phones.ContainsKey(name)) Phones[name] = p = new Phone(name);
            p.Seen = DateTime.UtcNow;
            sync.State.Name = name;
            KeepAsked(p, sync.State);
            p.State = sync.State;
            p.StateAt = DateTime.UtcNow;
            if (name == _target) _queueVersion++;
        }
        if (isNew || name == _target) _ = _ui.BeginInvoke(Raise);
        if (sync.Wait)
        {
            Task signal;
            lock (Gate)
            {
                if (p.Pending.Count == 0)
                {
                    if (p.Signal.Task.IsCompleted) p.Signal = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    signal = p.Signal.Task;
                }
                else signal = Task.CompletedTask;
            }
            try { await signal.WaitAsync(TimeSpan.FromSeconds(25), stop); }
            catch (TimeoutException) { }
            catch (OperationCanceledException) { }
        }
        lock (Gate)
        {
            p.Seen = DateTime.UtcNow;
            var fresh = p.Pending.Where(x => DateTime.UtcNow - x.At < TimeSpan.FromSeconds(30)).Select(x => x.Command).ToList();
            p.Pending.Clear();
            return fresh;
        }
    }

    /// <summary>A phone was unpaired: forgotten.</summary>
    public static void Forget(string name)
    {
        lock (Gate) Phones.Remove(name);
        if (_target == name) Target(null);
        Raise();
    }

    private static void Raise()
    {
        if (!_ui.CheckAccess()) { _ui.BeginInvoke(Raise); return; }
        Changed?.Invoke();
        Player.Notify();
    }
}
