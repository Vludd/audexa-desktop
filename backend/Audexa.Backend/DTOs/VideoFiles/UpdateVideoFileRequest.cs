namespace Audexa.Backend.DTOs.VideoFiles;

public sealed class UpdateVideoFileRequest
{
    public string? Name { get; set; }
    public int? GainDb { get; set; }
}
