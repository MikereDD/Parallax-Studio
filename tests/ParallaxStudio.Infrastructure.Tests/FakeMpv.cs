using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ParallaxStudio.Infrastructure.Playback;

namespace ParallaxStudio.Infrastructure.Tests;

/// <summary>
/// Synthetic libmpv exports with the event behaviour measured on the pinned build: loadfile
/// returns a unique playlist_entry_id, start-file and end-file carry it, file-loaded and log
/// messages carry none, log messages are delivered only after all queued events, and an overflow
/// is reported once the queue is empty. The real LibMpvLibrary reads its memory structures.
/// </summary>
internal sealed class FakeMpv : IDisposable
{
    private readonly object _sync = new();
    private readonly Dictionary<string, Delegate> _exports;
    private readonly Queue<(int Id, long Entry, int Reason, int Error)> _events = new();
    private readonly Queue<(string Prefix, string Level, string Text)> _logs = new();
    private readonly nint _event = Marshal.AllocHGlobal(64);
    private readonly nint _data = Marshal.AllocHGlobal(64);
    private readonly List<nint> _strings = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private TimeSpan? _playingSince;
    private bool _overflow;
    private bool _hold;
    private bool _idle = true;
    private long _lastEntry;
    private int _emptyDrains;

    public FakeMpv()
    {
        _exports = new()
        {
            ["mpv_create"] = new LibMpvLibrary.MpvCreate(() => 1),
            ["mpv_initialize"] = new LibMpvLibrary.MpvInitialize(_ => 0),
            ["mpv_terminate_destroy"] = new LibMpvLibrary.MpvTerminateDestroy(_ => _hooks.CompleteAdding()),
            ["mpv_set_option_string"] = new LibMpvLibrary.MpvSetOptionString((_, name, value) => Record("option", name, value)),
            ["mpv_set_property_string"] = new LibMpvLibrary.MpvSetPropertyString((_, name, value) => Record("set", name, value)),
            ["mpv_get_property_string"] = new LibMpvLibrary.MpvGetPropertyString((_, name) =>
            {
                var property = Marshal.PtrToStringUTF8(name)!;
                return Marshal.StringToCoTaskMemUTF8(Properties.TryGetValue(property, out var value) ? value : Property(property));
            }),
            ["mpv_free"] = new LibMpvLibrary.MpvFree(Marshal.FreeCoTaskMem),
            ["mpv_command"] = new LibMpvLibrary.MpvCommand((_, arguments) =>
            {
                if (RefusedCommand is not null && Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(arguments)) == RefusedCommand)
                    return -12;
                Run(arguments);
                return 0;
            }),
            ["mpv_command_ret"] = new LibMpvLibrary.MpvCommandRet((_, arguments, result) => { if (RefuseLoads) return -12; WriteResult(result, Run(arguments)); return 0; }),
            ["mpv_free_node_contents"] = new LibMpvLibrary.MpvFreeNodeContents(_ => { }),
            ["mpv_client_api_version"] = new LibMpvLibrary.MpvClientApiVersion(() => (2UL << 16) | 6),
            ["mpv_error_string"] = new LibMpvLibrary.MpvErrorString(_ => 0),
            ["mpv_request_log_messages"] = new LibMpvLibrary.MpvRequestLogMessages((_, _) => 0),
            ["mpv_wait_event"] = new LibMpvLibrary.MpvWaitEvent((client, _) => client == PolicyClient ? NextHook() : Next()),
            ["mpv_create_client"] = new LibMpvLibrary.MpvCreateClient((_, _) => PolicyClient),
            ["mpv_destroy"] = new LibMpvLibrary.MpvDestroy(_ => { }),
            ["mpv_hook_add"] = new LibMpvLibrary.MpvHookAdd((_, _, _, _) => 0),
            ["mpv_hook_continue"] = new LibMpvLibrary.MpvHookContinue((_, _) => { _hookAnswered.Release(); return 0; })
        };
        Library = new LibMpvLibrary(Export);
    }

    public nint Export(string name) => Marshal.GetFunctionPointerForDelegate(_exports[name]);

    // The network policy's own client: a blocking queue of load hooks, ended by the player's shutdown.
    private const nint PolicyClient = 2;
    private readonly BlockingCollection<bool> _hooks = new();
    private readonly SemaphoreSlim _hookAnswered = new(0);
    private readonly nint _hookEvent = Marshal.AllocHGlobal(64);
    private readonly nint _hookData = Marshal.AllocHGlobal(64);

    private nint NextHook()
    {
        Marshal.Copy(new byte[64], 0, _hookEvent, 64);
        if (!_hooks.TryTake(out _, Timeout.Infinite))
        {
            Marshal.WriteInt32(_hookEvent, 1); // MPV_EVENT_SHUTDOWN
            return _hookEvent;
        }

        Marshal.WriteInt64(_hookData, 8, 77);
        Marshal.WriteInt32(_hookEvent, 25); // MPV_EVENT_HOOK
        Marshal.WriteIntPtr(_hookEvent, 16, _hookData);
        return _hookEvent;
    }

    /// <summary>Imitates libmpv about to open <paramref name="name"/>; returns once the policy answered.</summary>
    public async Task OpeningAsync(string name, long entry)
    {
        Properties["stream-open-filename"] = name;
        Properties["playlist-playing-pos"] = "0";
        Properties["playlist/0/id"] = entry.ToString();
        _hooks.Add(true);
        if (!await _hookAnswered.WaitAsync(TimeSpan.FromSeconds(5))) throw new TimeoutException("The load hook was not answered.");
        Properties.TryRemove("playlist-playing-pos", out _);
        Properties.TryRemove("playlist/0/id", out _);
    }

    /// <summary>Overrides what the fake reports for a property.</summary>
    public ConcurrentDictionary<string, string> Properties { get; } = new();

    /// <summary>Every option, property and command in call order, for example "set pause=no".</summary>
    public ConcurrentQueue<string> Calls { get; } = new();

    private int Record(string kind, nint name, nint value)
    {
        Calls.Enqueue($"{kind} {Marshal.PtrToStringUTF8(name)}={Marshal.PtrToStringUTF8(value)}");
        return 0;
    }

    public LibMpvLibrary Library { get; }

    /// <summary>The id returned for the newest loadfile request.</summary>
    public long LastEntry { get { lock (_sync) return _lastEntry; } }

    /// <summary>False imitates a libmpv that does not return playlist entry ids.</summary>
    public bool ReportEntryIds { get; set; } = true;

    /// <summary>True imitates a libmpv that refuses the loadfile command.</summary>
    public bool RefuseLoads { get; set; }
    public string? RefusedCommand { get; set; }

    /// <summary>While held, queued events stay in the native queue and polls see nothing.</summary>
    public bool Hold { set { lock (_sync) _hold = value; } }

    public void Start(long entry) => Queue(6, entry);
    public void Loaded(bool playing = true)
    {
        lock (_sync)
        {
            _events.Enqueue((8, 0, 0, 0));
            if (playing) _playingSince = _clock.Elapsed;
        }
    }

    public void FailWith(long entry, int error) => Queue(7, entry, reason: 4, error: error);

    private readonly Dictionary<long, long[]> _redirects = new();
    public string CurrentPath { get; set; } = string.Empty;
    public void Redirect(long parent, params long[] ids)
    {
        lock (_sync)
        {
            _redirects[parent] = ids;
            _lastEntry = Math.Max(_lastEntry, ids.Max());
            Queue(7, parent, reason: 5);
        }
    }

    public void EndStopped(long entry) => Queue(7, entry, reason: 2);
    public void EndFailed(long entry)
    {
        Queue(7, entry, reason: 4, error: -13);
        lock (_sync) _idle = entry == _lastEntry;
    }

    public void Log(string level, string prefix, string text) { lock (_sync) _logs.Enqueue((prefix, level, text)); }
    public void Overflow() { lock (_sync) _overflow = true; }

    /// <summary>Waits until everything queued so far has been drained by the poll loop.</summary>
    public async Task DrainedAsync(int extraPolls = 2)
    {
        var target = Volatile.Read(ref _emptyDrains) + extraPolls;
        var watch = Stopwatch.StartNew();
        while (true)
        {
            lock (_sync)
                if (_events.Count == 0 && _logs.Count == 0 && !_overflow && _emptyDrains >= target) return;
            if (watch.Elapsed > TimeSpan.FromSeconds(8)) throw new TimeoutException("The poll loop did not drain the queue.");
            await Task.Delay(20);
        }
    }

    private void Queue(int id, long entry, int reason = 0, int error = 0) { lock (_sync) _events.Enqueue((id, entry, reason, error)); }

    private string Property(string name)
    {
        lock (_sync)
        {
            var list = _redirects.Values.LastOrDefault() ?? [];
            if (name == "path") return CurrentPath;
            if (name == "playlist/count") return list.Length.ToString();
            for (int i = 0; i < list.Length; i++)
                if (name == $"playlist/{i}/id") return list[i].ToString();
            return name switch
            {
                "time-pos" => (_playingSince is { } since ? (_clock.Elapsed - since).TotalSeconds : 0).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture),
                "duration" => "7459",
                "idle-active" => _idle ? "yes" : "no",
                "pause" or "mute" or "seeking" or "paused-for-cache" => "no",
                _ => string.Empty
            };
        }
    }

    private long Run(nint arguments)
    {
        var command = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(arguments));
        Calls.Enqueue($"command {command}");
        lock (_sync)
        {
            if (command is "loadfile" or "stop") _playingSince = null;
            if (command is "loadfile" or "stop") _idle = command == "stop";
            return command == "loadfile" ? ++_lastEntry : 0;
        }
    }

    // mpv_node { int64 | pointer; format } holding { "playlist_entry_id": entry } as a node map.
    private void WriteResult(nint result, long entry)
    {
        lock (_sync)
        {
            Marshal.WriteInt64(result, 0);
            Marshal.WriteInt32(result, 8, 0);
            if (!ReportEntryIds) return;
            var memory = Marshal.AllocCoTaskMem(64);
            _strings.Add(memory);
            Marshal.WriteInt32(memory, 1);                    // num
            Marshal.WriteIntPtr(memory, 8, memory + 24);      // values
            Marshal.WriteIntPtr(memory, 16, memory + 40);     // keys
            Marshal.WriteInt64(memory + 24, entry);
            Marshal.WriteInt32(memory + 24, 8, 4);            // MPV_FORMAT_INT64
            Marshal.WriteIntPtr(memory + 40, Text("playlist_entry_id"));
            Marshal.WriteIntPtr(result, memory);
            Marshal.WriteInt32(result, 8, 8);                 // MPV_FORMAT_NODE_MAP
        }
    }

    private nint Next()
    {
        lock (_sync)
        {
            Marshal.Copy(new byte[64], 0, _event, 64);
            Marshal.Copy(new byte[64], 0, _data, 64);
            if (_hold || (_events.Count == 0 && !_overflow && _logs.Count == 0))
            {
                _emptyDrains++;
                return _event;
            }

            if (_events.TryDequeue(out var item))
            {
                Marshal.WriteInt32(_event, item.Id);
                if (item.Id == 6) Marshal.WriteInt64(_data, item.Entry);
                if (item.Id == 7)
                {
                    Marshal.WriteInt32(_data, item.Reason);
                    Marshal.WriteInt32(_data, 4, item.Error);
                    Marshal.WriteInt64(_data, 8, item.Entry);
                    if (item.Reason == 5 && _redirects.TryGetValue(item.Entry, out var ids))
                    {
                        Marshal.WriteInt64(_data, 16, ids[0]);
                        Marshal.WriteInt32(_data, 24, ids.Length);
                    }
                }

                if (item.Id is 6 or 7) Marshal.WriteIntPtr(_event, 16, _data);
            }
            else if (_overflow)
            {
                _overflow = false;
                Marshal.WriteInt32(_event, 24);
            }
            else
            {
                var log = _logs.Dequeue();
                Marshal.WriteInt32(_event, 2);
                Marshal.WriteIntPtr(_data, 0, Text(log.Prefix));
                Marshal.WriteIntPtr(_data, 8, Text(log.Level));
                Marshal.WriteIntPtr(_data, 16, Text(log.Text));
                Marshal.WriteIntPtr(_event, 16, _data);
            }

            return _event;
        }
    }

    private nint Text(string value)
    {
        var pointer = Marshal.StringToCoTaskMemUTF8(value);
        _strings.Add(pointer);
        return pointer;
    }

    public void Dispose()
    {
        Marshal.FreeHGlobal(_event);
        Marshal.FreeHGlobal(_data);
        Marshal.FreeHGlobal(_hookEvent);
        Marshal.FreeHGlobal(_hookData);
        foreach (var pointer in _strings) Marshal.FreeCoTaskMem(pointer);
    }
}
