using Microsoft.AspNetCore.Http;

namespace Audexa.Backend.DTOs.AudioFiles;

public class UploadAudioFileRequest
{
    public IFormFile File { get; set; } = null!;
}