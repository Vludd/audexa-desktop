namespace Audexa.Backend.Models;

public class ScenarioStep
{
    public Guid Id { get; set; }

    public Guid ScenarioId { get; set; }

    public Scenario Scenario { get; set; } = null!;

    public int Order { get; set; }

    /// <summary>Explicit step type: audio, video or api.</summary>
    public string Kind { get; set; } = "audio";

    public Guid? RoomId { get; set; }

    public Room? Room { get; set; }

    public Guid? AudioFileId { get; set; }

    public AudioFile? AudioFile { get; set; }

    public Guid? VideoFileId { get; set; }

    public VideoFile? VideoFile { get; set; }

    public Guid? MediaHostId { get; set; }

    public MediaHost? MediaHost { get; set; }

    public string? DisplayKey { get; set; }

    /// <summary>Muted, HostOutput or RoomOutput.</summary>
    public string? VideoAudioMode { get; set; }

    public Guid? TranslationAudioFileId { get; set; }

    public AudioFile? TranslationAudioFile { get; set; }

    /// <summary>Language played through the room output for multilingual steps.</summary>
    public string? PrimaryLanguage { get; set; }

    public ICollection<ScenarioStepAudioTrack> AudioTracks { get; set; } = new List<ScenarioStepAudioTrack>();

    public Guid? ApiOperationId { get; set; }

    public ApiOperation? ApiOperation { get; set; }

    public string? ApiParametersJson { get; set; }

    public int DelayMs { get; set; }
}
