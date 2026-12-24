using Audexa.Backend.DTOs.Settings;

namespace Audexa.Backend.Services;

public interface IAudioSettingsService
{
    Task<AudioSettingsDto> GetAsync(CancellationToken cancellationToken = default);

    Task<AudioSettingsDto> SaveAsync(
        UpdateAudioSettingsRequest request,
        CancellationToken cancellationToken = default);
}
