namespace Audexa.Backend.DTOs.Settings;

public sealed record AudioSettingsDto(
    int Version,
    string? DeviceId,
    IReadOnlyList<AudioOutputMappingDto> Mappings,
    string? TranslationOutputId,
    IReadOnlyList<TranslationRouteDto>? TranslationRoutes = null);

public sealed record AudioOutputMappingDto(
    Guid RoomId,
    string? OutputId);

public sealed record UpdateAudioSettingsRequest(
    int Version,
    string? DeviceId,
    IReadOnlyList<AudioOutputMappingDto>? Mappings,
    string? TranslationOutputId,
    IReadOnlyList<UpdateTranslationRouteRequest>? TranslationRoutes = null);

public sealed record TranslationRouteDto(
    Guid Id, string LanguageCode, string Name, string TransmitterName,
    string? RfChannel, string OutputId, bool IsEnabled);

public sealed record UpdateTranslationRouteRequest(
    string LanguageCode, string Name, string TransmitterName,
    string? RfChannel, string OutputId, bool IsEnabled = true);
