namespace Audexa.Backend.Models;

/// <summary>
/// A prepared language version assigned to a scenario step.
/// Output routing is resolved from the step's primary language and global audio configuration.
/// </summary>
public class ScenarioStepAudioTrack
{
    public Guid Id { get; set; }

    public Guid ScenarioStepId { get; set; }

    public ScenarioStep ScenarioStep { get; set; } = null!;

    /// <summary>ISO 639-1 language code: ru, kk or en.</summary>
    public string LanguageCode { get; set; } = string.Empty;

    public Guid AudioFileId { get; set; }

    public AudioFile AudioFile { get; set; } = null!;
}
