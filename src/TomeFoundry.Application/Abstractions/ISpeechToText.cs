namespace TomeFoundry.Application.Abstractions;

/// <summary>
/// Speech-to-text dictation (catalog 2.37). Implemented in Phase 2 with Azure AI Speech or a local Whisper model;
/// audio is captured in the browser with MediaRecorder and transcribed server-side.
/// </summary>
public interface ISpeechToText
{
    bool IsAvailable { get; }

    Task<string> TranscribeAsync(Stream audio, string contentType, string? language = null, CancellationToken cancellationToken = default);
}

/// <summary>Registered until a real provider exists.</summary>
public sealed class NotConfiguredSpeechToText : ISpeechToText
{
    public bool IsAvailable => false;

    public Task<string> TranscribeAsync(Stream audio, string contentType, string? language = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Speech-to-text is not configured. It is delivered in Phase 2.");
}
