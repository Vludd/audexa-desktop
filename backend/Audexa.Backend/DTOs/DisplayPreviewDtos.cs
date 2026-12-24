namespace Audexa.Backend.DTOs;

public sealed record DisplayPreviewRequest(IReadOnlyCollection<string>? DisplayKeys);

public sealed record DisplayPreviewResultDto(
    string DisplayKey,
    string? ImageBase64,
    string? Error);

public sealed record DisplayPreviewResponse(
    string DisplayKey,
    string? ImageDataUrl,
    string? Error);
