namespace ParallaxStudio.Core.Services;

/// <summary>
/// Playback was refused because the user-supplied engine is not selected or cannot be used. The
/// message says why, is suitable for showing to the user, and choosing another file can help.
/// </summary>
public sealed class PlaybackEngineUnavailableException(string message, Exception? inner = null) : InvalidOperationException(message, inner);
