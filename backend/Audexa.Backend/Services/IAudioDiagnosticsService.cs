using Audexa.Backend.DTOs.Diagnostics;

namespace Audexa.Backend.Services;

public interface IAudioDiagnosticsService
{
    Task<AudioTestResponse> TestOutputAsync(
        AudioTestRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AudioTestResponse>> TestOutputsAsync(
        AudioTestOutputsRequest request,
        CancellationToken cancellationToken = default);
}
