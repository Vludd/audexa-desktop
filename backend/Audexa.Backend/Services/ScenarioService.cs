using Audexa.Backend.Data;
using Audexa.Backend.DTOs.Scenarios;
using Audexa.Backend.Models;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace Audexa.Backend.Services;

public sealed class ScenarioService
{
    private static readonly string[] ValidStatuses = ["active", "inactive"];
    private static readonly string[] ValidPlayModes = ["sequential"];
    private static readonly string[] ValidRepeats = ["once", "loop"];

    private readonly AppDbContext _db;
    private readonly IAudioDeviceService _audioDevices;

    public ScenarioService(AppDbContext db, IAudioDeviceService audioDevices)
    {
        _db = db;
        _audioDevices = audioDevices;
    }

    public async Task<IReadOnlyList<ScenarioDto>> GetAllAsync(
        CancellationToken cancellationToken = default)
    {
        var scenarios = await _db.Scenarios
            .AsNoTracking()
            .Include(x => x.Steps).ThenInclude(x => x.AudioTracks)
            .AsSplitQuery()
            .OrderBy(x => x.Name)
            .ToListAsync(cancellationToken);

        return scenarios.Select(ToDto).ToList();
    }

    public async Task<ScenarioDto?> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var scenario = await _db.Scenarios
            .AsNoTracking()
            .Include(x => x.Steps).ThenInclude(x => x.AudioTracks)
            .AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        return scenario is null ? null : ToDto(scenario);
    }

    public async Task<ScenarioDto> CreateAsync(
        CreateScenarioRequest request,
        CancellationToken cancellationToken = default)
    {
        var normalized = Normalize(
            request.Name,
            request.Description,
            request.Status,
            request.PlayMode,
            request.Repeat,
            request.StopPrevious);

        ValidateScenarioSettings(normalized);

        var steps = request.Steps ?? [];

        await ValidateStepsAsync(
            steps.Select(x => new StepInput(
                x.RoomId, x.AudioFileId, x.DelayMs, x.TranslationAudioFileId,
                x.VideoFileId, x.MediaHostId, x.DisplayKey, x.VideoAudioMode,
                x.PrimaryLanguage, x.AudioTracks, x.ApiOperationId, x.ApiParametersJson, x.Kind)).ToList(),
            cancellationToken);

        if (normalized.Status == "active" && steps.Count == 0)
        {
            throw new ScenarioValidationException(
                "INVALID_SCENARIO",
                ["An active scenario must contain at least one step."]);
        }

        var now = DateTime.UtcNow;

        var scenario = new Scenario
        {
            Id = Guid.NewGuid(),
            Name = normalized.Name,
            Description = normalized.Description,
            Status = normalized.Status,
            PlayMode = normalized.PlayMode,
            Repeat = normalized.Repeat,
            StopPrevious = normalized.StopPrevious,
            CreatedAt = now,
            UpdatedAt = now
        };

        scenario.Steps = steps
            .Select((step, index) => ToEntity(
                scenario.Id,
                index,
                step.RoomId, step.AudioFileId, step.DelayMs, step.TranslationAudioFileId,
                step.VideoFileId, step.MediaHostId, step.DisplayKey, step.VideoAudioMode,
                step.PrimaryLanguage, step.AudioTracks, step.ApiOperationId, step.ApiParametersJson, step.Kind))
            .ToList();

        _db.Scenarios.Add(scenario);

        await _db.SaveChangesAsync(cancellationToken);

        return ToDto(scenario);
    }

    public async Task<ScenarioDto?> UpdateAsync(
        Guid id,
        UpdateScenarioRequest request,
        CancellationToken cancellationToken = default)
    {
        await using var transaction =
            await _db.Database.BeginTransactionAsync(cancellationToken);

        var scenario = await _db.Scenarios
            .Include(x => x.Steps)
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (scenario is null)
        {
            return null;
        }

        var normalized = Normalize(
            request.Name,
            request.Description,
            request.Status,
            request.PlayMode,
            request.Repeat,
            request.StopPrevious);

        ValidateScenarioSettings(normalized);

        var requestedSteps = request.Steps ?? [];

        await ValidateStepsAsync(
            requestedSteps.Select(x => new StepInput(
                x.RoomId, x.AudioFileId, x.DelayMs, x.TranslationAudioFileId,
                x.VideoFileId, x.MediaHostId, x.DisplayKey, x.VideoAudioMode,
                x.PrimaryLanguage, x.AudioTracks, x.ApiOperationId, x.ApiParametersJson, x.Kind)).ToList(),
            cancellationToken);

        if (normalized.Status == "active" && requestedSteps.Count == 0)
        {
            throw new ScenarioValidationException(
                "INVALID_SCENARIO",
                ["An active scenario must contain at least one step."]);
        }

        /*
         * Update scenario properties.
         */
        scenario.Name = normalized.Name;
        scenario.Description = normalized.Description;
        scenario.Status = normalized.Status;
        scenario.PlayMode = normalized.PlayMode;
        scenario.Repeat = normalized.Repeat;
        scenario.StopPrevious = normalized.StopPrevious;
        scenario.UpdatedAt = DateTime.UtcNow;

        /*
         * Replace scenario steps through EF Core's change tracker.
         *
         * Do NOT use ExecuteDeleteAsync() here.
         *
         * The scenario and its steps are already tracked because of
         * Include(x => x.Steps). Using ExecuteDeleteAsync() bypasses
         * the change tracker and can leave EF with stale entity state,
         * which results in DbUpdateConcurrencyException during SaveChanges().
         */
        var existingSteps = scenario.Steps.ToList();

        if (existingSteps.Count > 0)
        {
            _db.ScenarioSteps.RemoveRange(existingSteps);
        }

        var newSteps = requestedSteps
            .Select((step, index) => ToEntity(
                scenario.Id,
                index,
                step.RoomId, step.AudioFileId, step.DelayMs, step.TranslationAudioFileId,
                step.VideoFileId, step.MediaHostId, step.DisplayKey, step.VideoAudioMode,
                step.PrimaryLanguage, step.AudioTracks, step.ApiOperationId, step.ApiParametersJson, step.Kind))
            .ToList();

        if (newSteps.Count > 0)
        {
            await _db.ScenarioSteps.AddRangeAsync(
                newSteps,
                cancellationToken);
        }

        /*
         * Keep the navigation property synchronized with the new state.
         * The entities are already explicitly attached to the DbContext
         * through RemoveRange/AddRangeAsync above.
         */
        scenario.Steps = newSteps;

        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return ToDto(scenario);
    }

    public async Task<bool> DeleteAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var scenario = await _db.Scenarios
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

        if (scenario is null)
        {
            return false;
        }

        _db.Scenarios.Remove(scenario);

        await _db.SaveChangesAsync(cancellationToken);

        return true;
    }

    public async Task<ScenarioValidationDto?> ValidateAsync(
        Guid id, CancellationToken cancellationToken = default)
    {
        var scenario = await _db.Scenarios.AsNoTracking()
            .Include(x => x.Steps).ThenInclude(x => x.Room)
            .Include(x => x.Steps).ThenInclude(x => x.AudioFile)
            .Include(x => x.Steps).ThenInclude(x => x.TranslationAudioFile)
            .Include(x => x.Steps).ThenInclude(x => x.VideoFile)
            .Include(x => x.Steps).ThenInclude(x => x.MediaHost)
            .Include(x => x.Steps).ThenInclude(x => x.AudioTracks).ThenInclude(x => x.AudioFile)
            .Include(x => x.Steps).ThenInclude(x => x.ApiOperation).ThenInclude(x => x!.Integration)
            .AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (scenario is null) return null;

        var errors = new List<string>();
        var warnings = new List<string>();
        ValidateScenarioSettings(scenario.Name, scenario.Description, scenario.Status,
            scenario.PlayMode, scenario.Repeat, scenario.StopPrevious, errors);

        var steps = scenario.Steps.OrderBy(x => x.Order).ToList();
        if (steps.Count == 0) errors.Add("Scenario must contain at least one step.");

        var requiresAudioEngine = steps.Any(x => x.AudioFileId.HasValue ||
            (x.VideoFileId.HasValue && string.Equals(x.VideoAudioMode, "RoomOutput", StringComparison.OrdinalIgnoreCase)));
        var settings = await _db.AudioConfigurations.AsNoTracking()
            .Include(x => x.Mappings)
            .Include(x => x.TranslationRoutes)
            .AsSplitQuery()
            .SingleOrDefaultAsync(cancellationToken);
        AudioDeviceDto? device = null;
        if (requiresAudioEngine)
        {
            if (string.IsNullOrWhiteSpace(settings?.DeviceId)) errors.Add("No audio device is configured.");
            else
            {
                device = _audioDevices.FindDevice(settings.DeviceId);
                if (device is null || !string.Equals(device.Status, "online", StringComparison.OrdinalIgnoreCase))
                    errors.Add("The configured audio device is unavailable.");
            }
        }

        var mappings = (settings?.Mappings ?? []).Where(x => !string.IsNullOrWhiteSpace(x.OutputId))
            .GroupBy(x => x.RoomId).ToDictionary(x => x.Key,
                x => x.Select(y => y.OutputId!).Distinct(StringComparer.Ordinal).ToList());
        var displayKeys = await _db.DisplayDevices.AsNoTracking()
            .Select(x => new { x.MediaHostId, x.DisplayKey }).ToListAsync(cancellationToken);

        foreach (var step in steps)
        {
            var number = step.Order + 1;
            var mode = NormalizeVideoAudioMode(step.VideoAudioMode, step.VideoFileId.HasValue);
            if (step.AudioTracks.Count > 0)
            {
                foreach (var track in step.AudioTracks)
                {
                    if (track.AudioFile is null)
                        errors.Add($"Step {number}: audio file for language '{track.LanguageCode}' was not found.");
                    else if (!File.Exists(GetAudioPath(track.AudioFile.StorageFileName)))
                        errors.Add($"Step {number}: audio file '{track.AudioFile.FileName}' for language '{track.LanguageCode}' is missing from storage.");
                }

                foreach (var track in step.AudioTracks.Where(track =>
                    !string.Equals(track.LanguageCode, step.PrimaryLanguage, StringComparison.OrdinalIgnoreCase)))
                {
                    var route = settings?.TranslationRoutes.FirstOrDefault(route =>
                        string.Equals(route.LanguageCode, track.LanguageCode, StringComparison.OrdinalIgnoreCase));
                    // A missing or disabled route means this language is intentionally not sent
                    // to a Transmitter. Only enabled routes participate in playback validation.
                    if (route is null || !route.IsEnabled)
                        continue;
                    if (string.IsNullOrWhiteSpace(route.OutputId))
                    {
                        errors.Add($"Step {number}: enabled translation route for '{track.LanguageCode}' has no output configured.");
                        continue;
                    }
                    if (mappings.Values.Any(ids => ids.Contains(route.OutputId, StringComparer.Ordinal)))
                        errors.Add($"Step {number}: translation output '{route.OutputId}' is also assigned to a room.");
                    if (device is not null && !_audioDevices.HasOutput(settings!.DeviceId!, route.OutputId))
                        errors.Add($"Step {number}: translation output '{route.OutputId}' is unavailable.");
                }
            }
            var stepKind = NormalizeStepKind(step.Kind, step.ApiOperationId, step.VideoFileId);
            var isApiStep = stepKind == "api";
            if (stepKind is not ("audio" or "video" or "api"))
                errors.Add($"Step {number}: unsupported step type '{step.Kind}'.");
            if (stepKind == "audio" && step.VideoFileId.HasValue)
                errors.Add($"Step {number}: audio steps cannot contain a video file.");
            if (stepKind == "video" && !step.VideoFileId.HasValue)
                errors.Add($"Step {number}: select a video file.");
            if (stepKind == "audio" && !step.AudioFileId.HasValue && step.AudioTracks.Count == 0)
                errors.Add($"Step {number}: select an audio file.");
            if (stepKind == "api" && !step.ApiOperationId.HasValue)
                errors.Add($"Step {number}: select an API operation.");
            if (step.ApiOperationId.HasValue && stepKind != "api")
                errors.Add($"Step {number}: API operation requires API step type.");
            if (isApiStep)
            {
                if (step.ApiOperation is null)
                    errors.Add($"Step {number}: API operation '{step.ApiOperationId}' was not found.");
                else if (!step.ApiOperation.IsEnabled || !step.ApiOperation.Integration.IsEnabled)
                    errors.Add($"Step {number}: API operation or its integration is disabled.");
                if (step.AudioFileId.HasValue || step.VideoFileId.HasValue || step.RoomId.HasValue ||
                    step.TranslationAudioFileId.HasValue || step.MediaHostId.HasValue || step.AudioTracks.Count > 0 ||
                    !string.IsNullOrWhiteSpace(step.DisplayKey) || !string.IsNullOrWhiteSpace(step.VideoAudioMode) ||
                    !string.IsNullOrWhiteSpace(step.PrimaryLanguage))
                    errors.Add($"Step {number}: API steps cannot contain media, room or audio-track settings.");
                if (step.DelayMs < 0) errors.Add($"Step {number}: delay cannot be negative.");
                ValidateApiParameters(step.ApiParametersJson, number, errors);
                continue;
            }

            if (step.AudioFileId.HasValue)
            {
                if (step.Room is null) errors.Add($"Step {number}: room '{step.RoomId}' was not found.");
                else if (!mappings.TryGetValue(step.RoomId!.Value, out var outputs) || outputs.Count == 0)
                    errors.Add($"Step {number}: room '{step.Room.Name}' has no audio output mapping.");
                else if (device is not null)
                    foreach (var output in outputs)
                        if (!_audioDevices.HasOutput(settings!.DeviceId!, output))
                            errors.Add($"Step {number}: output '{output}' is unavailable.");

                if (step.AudioFile is null) errors.Add($"Step {number}: audio file '{step.AudioFileId}' was not found.");
                else if (!File.Exists(GetAudioPath(step.AudioFile.StorageFileName)))
                    errors.Add($"Step {number}: audio file '{step.AudioFile.FileName}' is missing from storage.");
            }

            if (step.TranslationAudioFileId.HasValue)
            {
                if (!step.AudioFileId.HasValue) errors.Add($"Step {number}: translation requires a main audio file.");
                if (step.TranslationAudioFile is null) errors.Add($"Step {number}: translation audio file '{step.TranslationAudioFileId}' was not found.");
                else if (!File.Exists(GetAudioPath(step.TranslationAudioFile.StorageFileName)))
                    errors.Add($"Step {number}: translation audio file '{step.TranslationAudioFile.FileName}' is missing from storage.");
                if (string.IsNullOrWhiteSpace(settings?.TranslationOutputId))
                    errors.Add($"Step {number}: translation output is not configured.");
                else if (mappings.Values.Any(ids => ids.Contains(settings.TranslationOutputId, StringComparer.Ordinal)))
                    errors.Add($"Step {number}: translation output is also assigned to a room.");
            }

            if (step.VideoFileId.HasValue)
            {
                if (step.VideoFile is null) errors.Add($"Step {number}: video file '{step.VideoFileId}' was not found.");
                else
                {
                    var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                    var path = Path.Combine(appData, "Audexa", "Video", step.VideoFile.StorageFileName);
                    if (!File.Exists(path)) errors.Add($"Step {number}: video file '{step.VideoFile.FileName}' is missing from storage.");
                }
                if (step.MediaHost is null) errors.Add($"Step {number}: Media Host '{step.MediaHostId}' was not found.");
                else if (!string.Equals(step.MediaHost.Status, "Online", StringComparison.OrdinalIgnoreCase))
                    errors.Add($"Step {number}: Media Host '{step.MediaHost.Name}' is offline.");
                if (step.MediaHostId.HasValue && !string.IsNullOrWhiteSpace(step.DisplayKey) &&
                    !displayKeys.Any(x => x.MediaHostId == step.MediaHostId && string.Equals(x.DisplayKey, step.DisplayKey, StringComparison.OrdinalIgnoreCase)))
                    errors.Add($"Step {number}: display '{step.DisplayKey}' is not registered on the selected Media Host.");
                if (mode == "RoomOutput")
                {
                    if (step.Room is null) errors.Add($"Step {number}: RoomOutput requires a valid room.");
                    else if (!mappings.TryGetValue(step.RoomId!.Value, out var outputs) || outputs.Count == 0)
                        errors.Add($"Step {number}: room '{step.Room.Name}' has no audio output mapping.");
                    else if (device is not null)
                        foreach (var output in outputs)
                            if (!_audioDevices.HasOutput(settings!.DeviceId!, output)) errors.Add($"Step {number}: output '{output}' is unavailable.");
                }
            }

            if (step.DelayMs < 0) errors.Add($"Step {number}: delay cannot be negative.");
        }
        return new ScenarioValidationDto(errors.Count == 0, errors, warnings);
    }

    private static string GetAudioPath(string storageFileName)
    {
        var appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appDataPath, "Audexa", "Audio", storageFileName);
    }

    private async Task ValidateStepsAsync(
        IReadOnlyList<StepInput> steps,
        CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        var roomIds = steps.Where(x => x.RoomId.HasValue).Select(x => x.RoomId!.Value).Distinct().ToList();
        var audioIds = steps.SelectMany(x =>
                new[] { x.AudioFileId, x.TranslationAudioFileId }
                    .Concat((x.AudioTracks ?? []).Select(track => (Guid?)track.AudioFileId)))
            .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
        var videoIds = steps.Where(x => x.VideoFileId.HasValue).Select(x => x.VideoFileId!.Value).Distinct().ToList();
        var hostIds = steps.Where(x => x.MediaHostId.HasValue).Select(x => x.MediaHostId!.Value).Distinct().ToList();
        var apiOperationIds = steps.Where(x => x.ApiOperationId.HasValue).Select(x => x.ApiOperationId!.Value).Distinct().ToList();

        var existingRoomIds = await _db.Rooms.Where(x => roomIds.Contains(x.Id)).Select(x => x.Id).ToListAsync(cancellationToken);
        var existingAudioIds = await _db.AudioFiles.Where(x => audioIds.Contains(x.Id)).Select(x => x.Id).ToListAsync(cancellationToken);
        var existingVideoIds = await _db.VideoFiles.Where(x => videoIds.Contains(x.Id)).Select(x => x.Id).ToListAsync(cancellationToken);
        var hosts = await _db.MediaHosts.AsNoTracking().Where(x => hostIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Status }).ToListAsync(cancellationToken);
        var apiOperations = await _db.ApiOperations.AsNoTracking()
            .Where(x => apiOperationIds.Contains(x.Id))
            .Select(x => new { x.Id, x.IsEnabled, IntegrationEnabled = x.Integration.IsEnabled })
            .ToListAsync(cancellationToken);
        var displays = await _db.DisplayDevices.AsNoTracking()
            .Where(x => hostIds.Contains(x.MediaHostId))
            .Select(x => new { x.MediaHostId, x.DisplayKey }).ToListAsync(cancellationToken);

        foreach (var (step, index) in steps.Select((value, index) => (value, index)))
        {
            var number = index + 1;
            var hasAudio = step.AudioFileId.HasValue;
            var hasVideo = step.VideoFileId.HasValue;
            var stepKind = NormalizeStepKind(step.Kind, step.ApiOperationId, step.VideoFileId);
            var hasApi = stepKind == "api";
            var mode = NormalizeVideoAudioMode(step.VideoAudioMode, hasVideo);
            if (stepKind is not ("audio" or "video" or "api"))
                errors.Add($"Step {number}: unsupported step type '{step.Kind}'.");
            if (stepKind == "audio" && hasVideo)
                errors.Add($"Step {number}: audio steps cannot contain a video file.");
            if (stepKind == "video" && !hasVideo)
                errors.Add($"Step {number}: select a video file.");
            if (stepKind == "audio" && !hasAudio && (step.AudioTracks?.Count ?? 0) == 0)
                errors.Add($"Step {number}: select an audio file.");
            if (stepKind == "api" && !hasApi)
                errors.Add($"Step {number}: select an API operation.");
            if (step.ApiOperationId.HasValue && stepKind != "api")
                errors.Add($"Step {number}: API operation requires API step type.");
            if (hasApi)
            {
                if (hasAudio || hasVideo || step.RoomId.HasValue || step.TranslationAudioFileId.HasValue ||
                    step.MediaHostId.HasValue || !string.IsNullOrWhiteSpace(step.DisplayKey) ||
                    !string.IsNullOrWhiteSpace(step.VideoAudioMode) || !string.IsNullOrWhiteSpace(step.PrimaryLanguage) ||
                    (step.AudioTracks?.Count ?? 0) > 0)
                    errors.Add($"Step {number}: API steps cannot contain media, room or audio-track settings.");
                var operation = apiOperations.FirstOrDefault(x => x.Id == step.ApiOperationId);
                if (operation is null)
                    errors.Add($"Step {number}: API operation '{step.ApiOperationId}' was not found.");
                else if (!operation.IsEnabled || !operation.IntegrationEnabled)
                    errors.Add($"Step {number}: API operation or its integration is disabled.");
                ValidateApiParameters(step.ApiParametersJson, number, errors);
                if (step.DelayMs < 0) errors.Add($"Step {number}: delay cannot be negative.");
                continue;
            }
            if (!string.IsNullOrWhiteSpace(step.ApiParametersJson))
                errors.Add($"Step {number}: ApiParametersJson can only be used with an API operation.");
            if (hasVideo && mode is not ("Muted" or "HostOutput" or "RoomOutput"))
                errors.Add($"Step {number}: unsupported video audio mode '{step.VideoAudioMode}'.");
            if (hasVideo && hasAudio && mode != "Muted")
                errors.Add($"Step {number}: when a separate audio source is selected, the video soundtrack must be muted.");

            if (!hasAudio && !hasVideo)
                errors.Add($"Step {number}: select an audio file or video file.");

            if (hasAudio && step.RoomId is null)
                errors.Add($"Step {number}: RoomId is required when an audio file is selected.");
            if (hasVideo && (step.MediaHostId is null || string.IsNullOrWhiteSpace(step.DisplayKey)))
                errors.Add($"Step {number}: MediaHostId and DisplayKey are required when a video file is selected.");

            if (step.RoomId is Guid roomId && !existingRoomIds.Contains(roomId))
                errors.Add($"Step {number}: room '{roomId}' was not found.");
            if (step.AudioFileId is Guid audioId && !existingAudioIds.Contains(audioId))
                errors.Add($"Step {number}: audio file '{audioId}' was not found.");
            if (step.VideoFileId is Guid videoId && !existingVideoIds.Contains(videoId))
                errors.Add($"Step {number}: video file '{videoId}' was not found.");

            if (step.MediaHostId is Guid hostId)
            {
                var host = hosts.FirstOrDefault(x => x.Id == hostId);
                if (host is null)
                    errors.Add($"Step {number}: Media Host '{hostId}' was not found.");
                if (!string.IsNullOrWhiteSpace(step.DisplayKey) &&
                    !displays.Any(x => x.MediaHostId == hostId && string.Equals(x.DisplayKey, step.DisplayKey, StringComparison.OrdinalIgnoreCase)))
                    errors.Add($"Step {number}: display '{step.DisplayKey}' is not registered on Media Host '{hostId}'.");
            }

            if (step.TranslationAudioFileId is Guid translationId)
            {
                if (!existingAudioIds.Contains(translationId))
                    errors.Add($"Step {number}: translation audio file '{translationId}' was not found.");
                if (step.AudioFileId == translationId)
                    errors.Add($"Step {number}: main audio and translation must use different audio files.");
                if (!hasAudio)
                    errors.Add($"Step {number}: translation requires a main audio file.");
            }

            if (hasVideo && mode == "RoomOutput" && step.RoomId is null)
                errors.Add($"Step {number}: RoomId is required for video audio routed to a room.");
            var tracks = step.AudioTracks ?? [];
            if (tracks.Count > 0)
            {
                var primaryLanguage = NormalizeLanguageCode(step.PrimaryLanguage);
                if (primaryLanguage is null)
                    errors.Add($"Step {number}: primaryLanguage must be one of ru, kk or en when language tracks are configured.");

                var invalidLanguage = tracks.FirstOrDefault(track => NormalizeLanguageCode(track.LanguageCode) is null);
                if (invalidLanguage is not null)
                    errors.Add($"Step {number}: unsupported audio track language '{invalidLanguage.LanguageCode}'. Use ru, kk or en.");

                var duplicateLanguage = tracks
                    .Where(track => NormalizeLanguageCode(track.LanguageCode) is not null)
                    .GroupBy(track => NormalizeLanguageCode(track.LanguageCode)!, StringComparer.Ordinal)
                    .FirstOrDefault(group => group.Count() > 1);
                if (duplicateLanguage is not null)
                    errors.Add($"Step {number}: language '{duplicateLanguage.Key}' is configured more than once.");

                if (tracks.GroupBy(track => track.AudioFileId).Any(group => group.Count() > 1))
                    errors.Add($"Step {number}: each language must reference a different prepared audio file.");

                var primaryTrack = tracks.FirstOrDefault(track =>
                    string.Equals(NormalizeLanguageCode(track.LanguageCode), primaryLanguage, StringComparison.Ordinal));
                if (tracks.Count != 3 || !new[] { "ru", "kk", "en" }.All(language =>
                    tracks.Any(track => string.Equals(NormalizeLanguageCode(track.LanguageCode), language, StringComparison.Ordinal))))
                    errors.Add($"Step {number}: all three prepared language tracks (ru, kk, en) are required.");

                if (primaryTrack is null)
                    errors.Add($"Step {number}: an audio track for the primary language '{primaryLanguage}' is required.");
                else if (step.AudioFileId != primaryTrack.AudioFileId)
                    errors.Add($"Step {number}: AudioFileId must reference the track selected as the primary language.");

                foreach (var track in tracks)
                {
                    if (!existingAudioIds.Contains(track.AudioFileId))
                        errors.Add($"Step {number}: audio track file '{track.AudioFileId}' was not found.");
                }

                if (hasVideo && mode != "Muted")
                    errors.Add($"Step {number}: multilingual audio tracks currently require a muted video source.");
            }
            else if (!string.IsNullOrWhiteSpace(step.PrimaryLanguage))
            {
                errors.Add($"Step {number}: primaryLanguage cannot be set without audioTracks.");
            }

            if (step.DelayMs < 0)
                errors.Add($"Step {number}: delay cannot be negative.");
        }

        if (errors.Count > 0)
            throw new ScenarioValidationException("INVALID_STEPS", errors);
    }

    private static string? NormalizeVideoAudioMode(string? mode, bool hasVideo)
    {
        if (!hasVideo) return null;
        if (string.IsNullOrWhiteSpace(mode)) return "Muted";
        var normalized = mode.Trim();
        return new[] { "Muted", "HostOutput", "RoomOutput" }
            .FirstOrDefault(x => string.Equals(x, normalized, StringComparison.OrdinalIgnoreCase)) ?? normalized;
    }

    private static ScenarioSettings Normalize(
        string name,
        string? description,
        string? status,
        string? playMode,
        string? repeat,
        bool stopPrevious)
    {
        return new ScenarioSettings(
            name.Trim(),
            description?.Trim() ?? string.Empty,
            string.IsNullOrWhiteSpace(status)
                ? "inactive"
                : status.Trim().ToLowerInvariant(),
            string.IsNullOrWhiteSpace(playMode)
                ? "sequential"
                : playMode.Trim().ToLowerInvariant(),
            string.IsNullOrWhiteSpace(repeat)
                ? "once"
                : repeat.Trim().ToLowerInvariant(),
            stopPrevious);
    }

    private static void ValidateScenarioSettings(
        ScenarioSettings settings)
    {
        var errors = new List<string>();

        ValidateScenarioSettings(
            settings.Name,
            settings.Description,
            settings.Status,
            settings.PlayMode,
            settings.Repeat,
            settings.StopPrevious,
            errors);

        if (errors.Count > 0)
        {
            throw new ScenarioValidationException(
                "INVALID_SCENARIO",
                errors);
        }
    }

    private static void ValidateScenarioSettings(
        string name,
        string description,
        string status,
        string playMode,
        string repeat,
        bool stopPrevious,
        List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            errors.Add("Scenario name is required.");
        }
        else if (name.Length > 200)
        {
            errors.Add(
                "Scenario name cannot exceed 200 characters.");
        }

        if (description.Length > 2000)
        {
            errors.Add(
                "Scenario description cannot exceed 2000 characters.");
        }

        if (!ValidStatuses.Contains(
                status,
                StringComparer.Ordinal))
        {
            errors.Add(
                $"Unsupported scenario status '{status}'.");
        }

        if (!ValidPlayModes.Contains(
                playMode,
                StringComparer.Ordinal))
        {
            errors.Add(
                $"Unsupported play mode '{playMode}'.");
        }

        if (!ValidRepeats.Contains(
                repeat,
                StringComparer.Ordinal))
        {
            errors.Add(
                $"Unsupported repeat mode '{repeat}'.");
        }
    }

    private static string NormalizeStepKind(string? kind, Guid? apiOperationId, Guid? videoFileId)
    {
        if (string.IsNullOrWhiteSpace(kind))
            return apiOperationId.HasValue ? "api" : videoFileId.HasValue ? "video" : "audio";

        return kind.Trim().ToLowerInvariant();
    }

    private static ScenarioStep ToEntity(
        Guid scenarioId, int order, Guid? roomId, Guid? audioFileId, int delayMs,
        Guid? translationAudioFileId, Guid? videoFileId, Guid? mediaHostId,
        string? displayKey, string? videoAudioMode, string? primaryLanguage,
        IReadOnlyList<ScenarioStepAudioTrackRequest>? audioTracks, Guid? apiOperationId, string? apiParametersJson, string? kind)
    {
        var step = new ScenarioStep
        {
            Id = Guid.NewGuid(), ScenarioId = scenarioId, Order = order,
            Kind = NormalizeStepKind(kind, apiOperationId, videoFileId),
            RoomId = roomId, AudioFileId = audioFileId,
            TranslationAudioFileId = translationAudioFileId,
            VideoFileId = videoFileId, MediaHostId = mediaHostId,
            DisplayKey = string.IsNullOrWhiteSpace(displayKey) ? null : displayKey.Trim(),
            VideoAudioMode = NormalizeVideoAudioMode(videoAudioMode, videoFileId.HasValue),
            PrimaryLanguage = NormalizeLanguageCode(primaryLanguage),
            ApiOperationId = apiOperationId,
            ApiParametersJson = string.IsNullOrWhiteSpace(apiParametersJson) ? null : apiParametersJson.Trim(),
            DelayMs = delayMs
        };

        step.AudioTracks = (audioTracks ?? []).Select(track => new ScenarioStepAudioTrack
        {
            Id = Guid.NewGuid(),
            ScenarioStepId = step.Id,
            LanguageCode = NormalizeLanguageCode(track.LanguageCode) ?? track.LanguageCode.Trim().ToLowerInvariant(),
            AudioFileId = track.AudioFileId
        }).ToList();

        return step;
    }

    private static ScenarioDto ToDto(Scenario scenario)
    {
        return new ScenarioDto(
            scenario.Id, scenario.Name, scenario.Description, scenario.Status,
            scenario.PlayMode, scenario.Repeat, scenario.StopPrevious,
            scenario.CreatedAt, scenario.UpdatedAt,
            scenario.Steps.OrderBy(x => x.Order).Select(x => new ScenarioStepDto(
                x.Id, x.Order, x.RoomId, x.AudioFileId, x.DelayMs,
                x.TranslationAudioFileId, x.VideoFileId, x.MediaHostId,
                x.DisplayKey, x.VideoAudioMode, x.PrimaryLanguage,
                x.AudioTracks.OrderBy(track => track.LanguageCode)
                    .Select(track => new ScenarioStepAudioTrackDto(track.LanguageCode, track.AudioFileId)).ToList(),
                x.ApiOperationId, x.ApiParametersJson, x.Kind)).ToList());
    }

    private static void ValidateApiParameters(string? json, int stepNumber, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(json)) return;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                errors.Add($"Step {stepNumber}: API parameters must be a JSON object.");
        }
        catch (JsonException)
        {
            errors.Add($"Step {stepNumber}: API parameters contain invalid JSON.");
        }
    }

    private sealed record ScenarioSettings(
        string Name,
        string Description,
        string Status,
        string PlayMode,
        string Repeat,
        bool StopPrevious);

    private static string? NormalizeLanguageCode(string? languageCode)
    {
        if (string.IsNullOrWhiteSpace(languageCode)) return null;
        var normalized = languageCode.Trim().ToLowerInvariant();
        return normalized is "ru" or "kk" or "en" ? normalized : null;
    }

    private sealed record StepInput(
        Guid? RoomId, Guid? AudioFileId, int DelayMs, Guid? TranslationAudioFileId,
        Guid? VideoFileId, Guid? MediaHostId, string? DisplayKey, string? VideoAudioMode,
        string? PrimaryLanguage, IReadOnlyList<ScenarioStepAudioTrackRequest>? AudioTracks,
        Guid? ApiOperationId, string? ApiParametersJson, string? Kind);
}

public sealed class ScenarioValidationException : Exception
{
    public ScenarioValidationException(
        string code,
        IReadOnlyList<string> errors)
        : base(string.Join(" ", errors))
    {
        Code = code;
        Errors = errors;
    }

    public string Code { get; }

    public IReadOnlyList<string> Errors { get; }
}