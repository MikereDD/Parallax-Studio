using System.Runtime.InteropServices;
using ParallaxStudio.Core;

namespace ParallaxStudio.Infrastructure.Playback;

internal sealed class LibMpvLibrary : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate nint MpvCreate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int MpvInitialize(nint context);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void MpvTerminateDestroy(nint context);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int MpvSetOptionString(nint context, nint name, nint value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int MpvSetPropertyString(nint context, nint name, nint value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate nint MpvGetPropertyString(nint context, nint name);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void MpvFree(nint data);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int MpvCommand(nint context, nint arguments);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int MpvCommandRet(nint context, nint arguments, nint result);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void MpvFreeNodeContents(nint node);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate ulong MpvClientApiVersion();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate nint MpvErrorString(int error);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int MpvRequestLogMessages(nint context, nint minLevel);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate nint MpvWaitEvent(nint context, double timeout);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate nint MpvCreateClient(nint context, nint name);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void MpvDestroy(nint client);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int MpvHookAdd(nint client, ulong replyUserdata, nint name, int priority);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int MpvHookContinue(nint client, ulong id);

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEventNative
    {
        public int EventId;
        public int Error;
        public ulong ReplyUserdata;
        public nint Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEventLogMessageNative
    {
        public nint Prefix;
        public nint Level;
        public nint Text;
        public int LogLevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEventEndFileNative
    {
        public int Reason;
        public int Error;
        public long PlaylistEntryId;
        public long PlaylistInsertId;
        public int PlaylistInsertNumEntries;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvEventHookNative
    {
        public nint Name;
        public ulong Id;
    }

    // mpv_node and mpv_node_list, as far as the loadfile result needs them.
    private const int FormatInt64 = 4;
    private const int FormatNodeMap = 8;

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvNodeNative
    {
        public long Value;
        public int Format;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MpvNodeListNative
    {
        public int Count;
        public nint Values;
        public nint Keys;
    }

    private nint _libraryHandle;
    private MpvCreate? _create;
    private MpvInitialize? _initialize;
    private MpvTerminateDestroy? _terminateDestroy;
    private MpvSetOptionString? _setOptionString;
    private MpvSetPropertyString? _setPropertyString;
    private MpvGetPropertyString? _getPropertyString;
    private MpvFree? _free;
    private MpvCommand? _command;
    private MpvCommandRet? _commandRet;
    private MpvFreeNodeContents? _freeNodeContents;
    private MpvClientApiVersion? _clientApiVersion;
    private MpvErrorString? _errorString;
    private MpvRequestLogMessages? _requestLogMessages;
    private MpvWaitEvent? _waitEvent;
    private MpvCreateClient? _createClient;
    private MpvDestroy? _destroy;
    private MpvHookAdd? _hookAdd;
    private MpvHookContinue? _hookContinue;

    private readonly Func<string, nint>? _exportResolver;

    public LibMpvLibrary()
    {
    }

    /// <summary>Test seam: binds the same delegates and marshalling to supplied exports instead
    /// of loading libmpv-2.dll.</summary>
    internal LibMpvLibrary(Func<string, nint> exportResolver)
    {
        _exportResolver = exportResolver;
        LoadedPath = "test exports";
        BindExports();
    }

    public string? LoadedPath { get; private set; }
    public bool IsLoaded => _libraryHandle != nint.Zero || _exportResolver is not null;

    /// <summary>Why the last <see cref="TryLoad"/> failed.</summary>
    public MpvEngineProblem Problem { get; private set; }

    /// <summary>Loads the engine from the selected location (see <see cref="MpvEngineFile.Resolve"/>),
    /// only after the file has passed every check.</summary>
    public bool TryLoad(string? selectedPath, out string? error)
    {
        error = null;
        if (IsLoaded) return true;

        var path = MpvEngineFile.Resolve(selectedPath);
        using var verified = MpvEngineFile.OpenVerified(path, out var problem, out error);
        Problem = problem;
        if (verified is null) return false;

        path = Path.GetFullPath(path!);
        _libraryHandle = LoadLibraryEx(path, nint.Zero, LoadLibrarySearchSystem32);
        if (_libraryHandle == nint.Zero)
        {
            Problem = MpvEngineProblem.Unreadable;
            error = $"Windows could not load the playback engine: {Marshal.GetLastPInvokeErrorMessage()}";
            return false;
        }

        BindExports();
        LoadedPath = path;
        return true;
    }

    // Libraries the engine depends on come only from the Windows folder, not from the folder the user
    // keeps the engine in, the working directory or PATH.
    private const uint LoadLibrarySearchSystem32 = 0x00000800;

    [DllImport("kernel32.dll", EntryPoint = "LoadLibraryExW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint LoadLibraryEx(string fileName, nint reserved, uint flags);

    public string GetClientApiVersion()
    {
        EnsureLoaded();
        var version = _clientApiVersion!();
        var major = version >> 16;
        var minor = version & 0xffff;
        return $"libmpv client API {major}.{minor}";
    }

    public nint Create()
    {
        EnsureLoaded();
        var handle = _create!();
        if (handle == nint.Zero) throw new InvalidOperationException("mpv_create returned a null context.");
        return handle;
    }

    public void SetOption(nint context, string name, string value) =>
        InvokeWithUtf8(name, value, (namePointer, valuePointer) =>
            Check(_setOptionString!(context, namePointer, valuePointer), $"set option {name}"));

    public void SetProperty(nint context, string name, string value) =>
        InvokeWithUtf8(name, value, (namePointer, valuePointer) =>
            Check(_setPropertyString!(context, namePointer, valuePointer), $"set property {name}"));

    /// <summary>For callers that decide themselves what a refused property means.</summary>
    public bool TrySetProperty(nint context, string name, string value)
    {
        var result = -1;
        InvokeWithUtf8(name, value, (namePointer, valuePointer) => result = _setPropertyString!(context, namePointer, valuePointer));
        return result >= 0;
    }

    /// <summary>Creates a second client of the same player with its own event queue. It must be
    /// released with <see cref="DestroyClient"/>, or destroying the player never returns.</summary>
    public nint CreateClient(nint context, string name)
    {
        var client = nint.Zero;
        InvokeWithUtf8(name, string.Empty, (namePointer, _) => client = _createClient!(context, namePointer));
        return client != nint.Zero ? client : throw new InvalidOperationException("mpv_create_client returned a null client.");
    }

    public void DestroyClient(nint client) => _destroy!(client);

    /// <summary>Makes libmpv wait for this client before it opens any file.</summary>
    public void AddLoadHook(nint client) =>
        InvokeWithUtf8("on_load", string.Empty, (namePointer, _) => Check(_hookAdd!(client, 0, namePointer, 0), "add the load hook"));

    /// <summary>Blocks until libmpv is about to open a file. Null means the player is shutting down.</summary>
    public ulong? WaitForLoadHook(nint client)
    {
        while (true)
        {
            var eventPointer = _waitEvent!(client, -1);
            if (eventPointer == nint.Zero) return null;
            var nativeEvent = Marshal.PtrToStructure<MpvEventNative>(eventPointer);
            if (nativeEvent.EventId == 1) return null; // MPV_EVENT_SHUTDOWN
            if (nativeEvent.EventId == 25 && nativeEvent.Data != nint.Zero) // MPV_EVENT_HOOK
                return Marshal.PtrToStructure<MpvEventHookNative>(nativeEvent.Data).Id;
        }
    }

    public void ContinueHook(nint client, ulong id) => _hookContinue!(client, id);

    public void Initialize(nint context) => Check(_initialize!(context), "initialize libmpv");

    public void RequestLogMessages(nint context, string minimumLevel)
    {
        var pointer = nint.Zero;
        try
        {
            pointer = Marshal.StringToCoTaskMemUTF8(minimumLevel);
            Check(_requestLogMessages!(context, pointer), "request log messages");
        }
        finally
        {
            if (pointer != nint.Zero) Marshal.FreeCoTaskMem(pointer);
        }
    }

    public IReadOnlyList<MpvDiagnosticEvent> DrainEvents(nint context)
    {
        var events = new List<MpvDiagnosticEvent>();
        while (true)
        {
            var eventPointer = _waitEvent!(context, 0);
            if (eventPointer == nint.Zero) break;
            var nativeEvent = Marshal.PtrToStructure<MpvEventNative>(eventPointer);
            if (nativeEvent.EventId == 0) break;

            switch (nativeEvent.EventId)
            {
                case 2: // MPV_EVENT_LOG_MESSAGE
                    if (nativeEvent.Data != nint.Zero)
                    {
                        var log = Marshal.PtrToStructure<MpvEventLogMessageNative>(nativeEvent.Data);
                        events.Add(new MpvDiagnosticEvent(
                            "log",
                            Marshal.PtrToStringUTF8(log.Level) ?? "info",
                            Marshal.PtrToStringUTF8(log.Prefix) ?? "mpv",
                            (Marshal.PtrToStringUTF8(log.Text) ?? string.Empty).Trim()));
                    }
                    break;
                case 6: // MPV_EVENT_START_FILE: { int64_t playlist_entry_id }
                    events.Add(new MpvDiagnosticEvent("start-file", "info", "player", "Starting media load.")
                    {
                        EntryId = nativeEvent.Data == nint.Zero ? null : Marshal.ReadInt64(nativeEvent.Data)
                    });
                    break;
                case 7: // MPV_EVENT_END_FILE
                    if (nativeEvent.Data != nint.Zero)
                    {
                        var end = Marshal.PtrToStructure<MpvEventEndFileNative>(nativeEvent.Data);
                        var errorText = end.Error < 0 ? GetErrorText(end.Error) : "none";
                        events.Add(new MpvDiagnosticEvent(
                            "end-file",
                            end.Error < 0 ? "error" : "info",
                            "player",
                            $"Media ended. reason={end.Reason}, error={end.Error} ({errorText}).")
                        {
                            ErrorCode = end.Error,
                            EntryId = end.PlaylistEntryId,
                            InsertId = end.Reason == 5 ? end.PlaylistInsertId : 0,
                            InsertCount = end.Reason == 5 ? end.PlaylistInsertNumEntries : 0
                        });
                    }
                    break;
                case 8:
                    events.Add(new MpvDiagnosticEvent("file-loaded", "info", "player", "Media loaded successfully."));
                    break;
                case 11:
                    events.Add(new MpvDiagnosticEvent("idle", "debug", "player", "Player entered idle state."));
                    break;
                case 24: // MPV_EVENT_QUEUE_OVERFLOW: at least one event was dropped.
                    events.Add(new MpvDiagnosticEvent("history-lost", "warn", "player", "libmpv dropped events because its event queue was full. This does not indicate a playback error."));
                    break;
            }
        }
        return events;
    }

    public string GetErrorText(int error)
    {
        var pointer = _errorString?.Invoke(error) ?? nint.Zero;
        return pointer == nint.Zero ? $"error {error}" : Marshal.PtrToStringUTF8(pointer) ?? $"error {error}";
    }

    public string? GetProperty(nint context, string name)
    {
        var namePointer = nint.Zero;
        var valuePointer = nint.Zero;
        try
        {
            namePointer = Marshal.StringToCoTaskMemUTF8(name);
            valuePointer = _getPropertyString!(context, namePointer);
            return valuePointer == nint.Zero ? null : Marshal.PtrToStringUTF8(valuePointer);
        }
        finally
        {
            if (valuePointer != nint.Zero) _free!(valuePointer);
            if (namePointer != nint.Zero) Marshal.FreeCoTaskMem(namePointer);
        }
    }

    /// <summary>
    /// Queues <paramref name="source"/> in place of the current file and returns the playlist
    /// entry id libmpv assigned to this request. libmpv never reuses an id, and the start and end
    /// events of the file carry the same one. Null when the library does not report an id.
    /// </summary>
    public long? LoadFile(nint context, string source)
    {
        var node = Marshal.AllocHGlobal(Marshal.SizeOf<MpvNodeNative>());
        try
        {
            Marshal.StructureToPtr(default(MpvNodeNative), node, false);
            WithArguments(["loadfile", source, "replace"], arguments =>
                Check(_commandRet!(context, arguments, node), $"command loadfile {NetworkMediaUrl.Redact(source)} replace"));
            try
            {
                return ReadEntryId(Marshal.PtrToStructure<MpvNodeNative>(node));
            }
            finally
            {
                _freeNodeContents!(node);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(node);
        }
    }

    private static long? ReadEntryId(MpvNodeNative result)
    {
        if (result.Format != FormatNodeMap || result.Value == 0) return null;
        var list = Marshal.PtrToStructure<MpvNodeListNative>((nint)result.Value);
        for (var i = 0; i < list.Count; i++)
        {
            var key = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(list.Keys, i * nint.Size));
            var value = Marshal.PtrToStructure<MpvNodeNative>(list.Values + i * Marshal.SizeOf<MpvNodeNative>());
            if (key == "playlist_entry_id" && value is { Format: FormatInt64, Value: > 0 }) return value.Value;
        }

        return null;
    }

    public void Command(nint context, params string[] arguments) =>
        WithArguments(arguments, array => Check(_command!(context, array), $"command {NetworkMediaUrl.Redact(string.Join(' ', arguments))}"));

    private static void WithArguments(string[] arguments, Action<nint> action)
    {
        var pointers = new nint[arguments.Length];
        var array = nint.Zero;
        try
        {
            for (var i = 0; i < arguments.Length; i++)
            {
                pointers[i] = Marshal.StringToCoTaskMemUTF8(arguments[i]);
            }

            array = Marshal.AllocHGlobal((arguments.Length + 1) * nint.Size);
            for (var i = 0; i < pointers.Length; i++)
            {
                Marshal.WriteIntPtr(array, i * nint.Size, pointers[i]);
            }
            Marshal.WriteIntPtr(array, arguments.Length * nint.Size, nint.Zero);

            action(array);
        }
        finally
        {
            if (array != nint.Zero) Marshal.FreeHGlobal(array);
            foreach (var pointer in pointers)
            {
                if (pointer != nint.Zero) Marshal.FreeCoTaskMem(pointer);
            }
        }
    }

    public void TerminateDestroy(nint context)
    {
        if (context != nint.Zero && _terminateDestroy is not null)
        {
            _terminateDestroy(context);
        }
    }

    private void BindExports()
    {
        _create = Bind<MpvCreate>("mpv_create");
        _initialize = Bind<MpvInitialize>("mpv_initialize");
        _terminateDestroy = Bind<MpvTerminateDestroy>("mpv_terminate_destroy");
        _setOptionString = Bind<MpvSetOptionString>("mpv_set_option_string");
        _setPropertyString = Bind<MpvSetPropertyString>("mpv_set_property_string");
        _getPropertyString = Bind<MpvGetPropertyString>("mpv_get_property_string");
        _free = Bind<MpvFree>("mpv_free");
        _command = Bind<MpvCommand>("mpv_command");
        _commandRet = Bind<MpvCommandRet>("mpv_command_ret");
        _freeNodeContents = Bind<MpvFreeNodeContents>("mpv_free_node_contents");
        _clientApiVersion = Bind<MpvClientApiVersion>("mpv_client_api_version");
        _errorString = Bind<MpvErrorString>("mpv_error_string");
        _requestLogMessages = Bind<MpvRequestLogMessages>("mpv_request_log_messages");
        _waitEvent = Bind<MpvWaitEvent>("mpv_wait_event");
        _createClient = Bind<MpvCreateClient>("mpv_create_client");
        _destroy = Bind<MpvDestroy>("mpv_destroy");
        _hookAdd = Bind<MpvHookAdd>("mpv_hook_add");
        _hookContinue = Bind<MpvHookContinue>("mpv_hook_continue");
    }

    private T Bind<T>(string exportName) where T : Delegate
    {
        var export = _exportResolver?.Invoke(exportName) ?? NativeLibrary.GetExport(_libraryHandle, exportName);
        return Marshal.GetDelegateForFunctionPointer<T>(export);
    }

    private void Check(int result, string operation)
    {
        if (result >= 0) return;

        var pointer = _errorString?.Invoke(result) ?? nint.Zero;
        var detail = pointer == nint.Zero ? $"error {result}" : Marshal.PtrToStringUTF8(pointer) ?? $"error {result}";
        throw new InvalidOperationException($"libmpv failed to {operation}: {detail}");
    }

    private static void InvokeWithUtf8(string name, string value, Action<nint, nint> action)
    {
        var namePointer = nint.Zero;
        var valuePointer = nint.Zero;
        try
        {
            namePointer = Marshal.StringToCoTaskMemUTF8(name);
            valuePointer = Marshal.StringToCoTaskMemUTF8(value);
            action(namePointer, valuePointer);
        }
        finally
        {
            if (valuePointer != nint.Zero) Marshal.FreeCoTaskMem(valuePointer);
            if (namePointer != nint.Zero) Marshal.FreeCoTaskMem(namePointer);
        }
    }

    private void EnsureLoaded()
    {
        if (!IsLoaded) throw new InvalidOperationException("libmpv is not loaded.");
    }

    public void Dispose()
    {
        if (_libraryHandle == nint.Zero) return;
        NativeLibrary.Free(_libraryHandle);
        _libraryHandle = nint.Zero;
    }
}

/// <param name="Kind">start-file, file-loaded, end-file, idle, history-lost or log.</param>
internal sealed record MpvDiagnosticEvent(string Kind, string Level, string Prefix, string Message)
{
    /// <summary>libmpv's playlist entry id. Only start-file and end-file events carry one.</summary>
    public long? EntryId { get; init; }
    /// <summary>libmpv's error of an end-file event; zero when it ended without one.</summary>
    public int ErrorCode { get; init; }
    // MPV_END_FILE_REASON_REDIRECT names the first inserted entry and the list length.
    public long InsertId { get; init; }
    public int InsertCount { get; init; }

    /// <summary>Which playback request the event belongs to, once <see cref="PlaybackRequestTracker"/>
    /// has attributed it.</summary>
    public PlaybackEventOrigin Origin { get; init; } = PlaybackEventOrigin.Unknown;
}
