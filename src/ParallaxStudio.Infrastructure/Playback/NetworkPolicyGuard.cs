using System.Collections.Concurrent;
using ParallaxStudio.Core;

namespace ParallaxStudio.Infrastructure.Playback;

/// <summary>
/// Applies <see cref="NetworkPolicy"/> to every entry the engine is about to open. It answers
/// libmpv's on_load hook on its own client and thread: libmpv waits for the answer before it touches
/// the entry, playlist entries cannot bypass it, and neither the playback gate nor the poll loop can
/// delay it. Options are file-local, so libmpv drops them when the entry ends.
/// </summary>
internal sealed class NetworkPolicyGuard
{
    // An entry without data. Opening it fails without reading a file or the network.
    private const string RefusedEntry = "memory://";

    private readonly LibMpvLibrary _library;
    private readonly NetworkMessageRedactor _redactor;
    private readonly nint _client;
    private readonly Thread _thread;
    private readonly ConcurrentDictionary<long, MediaEntry> _remoteEntries = new();

    /// <summary>Must run after libmpv is initialized and before the first load.</summary>
    public NetworkPolicyGuard(LibMpvLibrary library, nint context, NetworkMessageRedactor redactor)
    {
        _library = library;
        _redactor = redactor;
        _client = library.CreateClient(context, "parallax-policy");
        try
        {
            library.AddLoadHook(_client);
        }
        catch
        {
            library.DestroyClient(_client);
            throw;
        }

        _thread = new Thread(Run) { IsBackground = true, Name = "Parallax network policy" };
        _thread.Start();
    }

    /// <summary>The remote or refused address behind a playlist entry, if the entry has one.</summary>
    public MediaEntry? Find(long entry) => _remoteEntries.GetValueOrDefault(entry);

    /// <summary>Waits until the client is released. Call after the engine was destroyed.</summary>
    public bool Join(TimeSpan timeout) => _thread.Join(timeout);

    private void Run()
    {
        // The client ends with the engine: destroying the engine sends a shutdown event.
        while (_library.WaitForLoadHook(_client) is ulong hook)
        {
            if (!TryApply())
            {
                // Fail closed: an entry that could not be put under the policy is not opened.
                if (!_library.TrySetProperty(_client, "stream-open-filename", RefusedEntry))
                {
                    try { _library.Command(_client, "stop"); }
                    catch (InvalidOperationException) { }
                }
            }

            _library.ContinueHook(_client, hook);
        }

        _library.DestroyClient(_client);
    }

    private bool TryApply()
    {
        try
        {
            if (_library.GetProperty(_client, "stream-open-filename") is not { Length: > 0 } name) return false;
            var entry = NetworkPolicy.Classify(name);
            if (entry.IsRemote)
            {
                _redactor.Remember(entry.Address);
                if (_remoteEntries.Count > 1024) _remoteEntries.Clear();
                var index = _library.GetProperty(_client, "playlist-playing-pos");
                if (long.TryParse(_library.GetProperty(_client, $"playlist/{index}/id"), out var id))
                    _remoteEntries[id] = entry;
            }

            return entry.Kind != MediaEntryKind.Refused &&
                NetworkPolicy.OptionsFor(entry).All(option =>
                    _library.TrySetProperty(_client, $"file-local-options/{option.Name}", option.Value));
        }
        catch (Exception)
        {
            return false;
        }
    }
}
