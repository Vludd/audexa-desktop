using Audexa.Backend.Data;
using Audexa.Backend.DTOs.Playback;
using Audexa.Backend.Models;
using Microsoft.EntityFrameworkCore;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Audexa.Backend.Services;

public sealed class PlaybackEngine : IPlaybackEngine, IDisposable
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IAudioDeviceService _devices;
    private readonly ILogger<PlaybackEngine> _logger;
    private readonly MediaScenarioPlaybackService _mediaPlayback;
    private readonly object _sync = new();

    private readonly Dictionary<Guid, PlaybackSession> _sessions = [];
    private readonly Dictionary<Guid, Guid> _roomOwners = [];
    private readonly Dictionary<(Guid HostId, string DisplayKey), Guid> _displayOwners = [];
    private TaskCompletionSource<bool> _roomChanged = NewRoomSignal();
    private readonly AsyncLocal<PlaybackSession?> _currentSession = new();
    private PlaybackStateDto _legacyState = new("idle", null, null, 0, null, 0, null, null, [], [], null);

    // Existing playback helpers operate on the session flowing through AsyncLocal.
    private PlaybackRuntime? _active
    {
        get => _currentSession.Value?.Active;
        set { if (_currentSession.Value is { } session) session.Active = value; }
    }
    private PlaybackStateDto _state
    {
        get => _currentSession.Value?.State ?? _legacyState;
        set { if (_currentSession.Value is { } session) session.State = value; else _legacyState = value; }
    }

    public PlaybackEngine(
        IServiceScopeFactory scopeFactory,
        IAudioDeviceService devices,
        MediaScenarioPlaybackService mediaPlayback,
        ILogger<PlaybackEngine> logger)
    {
        _scopeFactory = scopeFactory;
        _devices = devices;
        _mediaPlayback = mediaPlayback;
        _logger = logger;
    }

    public PlaybackStateDto GetState()
    {
        lock (_sync)
        {
            var preferred = _sessions.Values
                .OrderByDescending(x => IsActive(x.State.Status))
                .ThenByDescending(x => x.State.StartedAt)
                .FirstOrDefault();
            return preferred?.State ?? _legacyState;
        }
    }

    public IReadOnlyList<PlaybackSessionDto> GetSessions()
    {
        lock (_sync)
            return _sessions.Values
                .OrderByDescending(x => x.State.StartedAt)
                .Select(x => new PlaybackSessionDto(x.Id, x.State))
                .ToList();
    }

    public async Task<PlaybackStateDto> StartScenarioAsync(Guid scenarioId, CancellationToken cancellationToken = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var scenario = await db.Scenarios.AsNoTracking()
            .Include(x => x.Steps).ThenInclude(x => x.Room)
            .Include(x => x.Steps).ThenInclude(x => x.AudioFile)
            .Include(x => x.Steps).ThenInclude(x => x.TranslationAudioFile)
            .Include(x => x.Steps).ThenInclude(x => x.VideoFile)
            .Include(x => x.Steps).ThenInclude(x => x.MediaHost)
            .Include(x => x.Steps).ThenInclude(x => x.AudioTracks).ThenInclude(x => x.AudioFile)
            .Include(x => x.Steps).ThenInclude(x => x.ApiOperation).ThenInclude(x => x!.Integration)
            .AsSplitQuery()
            .FirstOrDefaultAsync(x => x.Id == scenarioId, cancellationToken);

        if (scenario is null)
            throw new PlaybackException("SCENARIO_NOT_FOUND", "Scenario was not found.");
        if (!string.Equals(scenario.Status, "active", StringComparison.OrdinalIgnoreCase))
            throw new PlaybackException("SCENARIO_INACTIVE", "Scenario is inactive. Activate it before starting playback.");
        if (scenario.Steps.Count == 0)
            throw new PlaybackException("SCENARIO_EMPTY", "Scenario has no steps.");
        var steps = scenario.Steps.OrderBy(x => x.Order).ToList();
        var requiresAudioEngine = steps.Any(x =>
            x.AudioFileId.HasValue ||
            x.AudioTracks.Count > 0 ||
            x.TranslationAudioFileId.HasValue ||
            (x.VideoFileId.HasValue && string.Equals(x.VideoAudioMode, "RoomOutput", StringComparison.OrdinalIgnoreCase)));
        var settings = requiresAudioEngine
            ? await db.AudioConfigurations.AsNoTracking()
                .Include(x => x.Mappings)
                .Include(x => x.TranslationRoutes)
                .AsSplitQuery()
                .SingleOrDefaultAsync(cancellationToken)
            : null;

        string? deviceId = null;
        var mappings = new Dictionary<Guid, List<string>>();
        string? translationOutputId = null;
        var translationRoutes = new Dictionary<string, TranslationRoute>(StringComparer.OrdinalIgnoreCase);

        if (requiresAudioEngine)
        {
            if (settings?.DeviceId is null)
                throw new PlaybackException("DEVICE_NOT_CONFIGURED", "No audio device is configured.");

            var device = _devices.FindDevice(settings.DeviceId);
            if (device is null || !string.Equals(device.Status, "online", StringComparison.OrdinalIgnoreCase))
                throw new PlaybackException("DEVICE_UNAVAILABLE", "Configured audio device is unavailable.");

            deviceId = settings.DeviceId;
            mappings = settings.Mappings
                .Where(x => !string.IsNullOrWhiteSpace(x.OutputId))
                .GroupBy(x => x.RoomId)
                .ToDictionary(x => x.Key, x => x.Select(y => y.OutputId).Distinct(StringComparer.Ordinal).ToList());
            translationOutputId = settings.TranslationOutputId;
            translationRoutes = settings.TranslationRoutes
                .Where(x => x.IsEnabled && !string.IsNullOrWhiteSpace(x.OutputId))
                .ToDictionary(x => x.LanguageCode, StringComparer.OrdinalIgnoreCase);

            if (steps.Any(x => x.TranslationAudioFileId is not null))
            {
                if (string.IsNullOrWhiteSpace(translationOutputId))
                    throw new PlaybackException("TRANSLATION_OUTPUT_NOT_CONFIGURED", "Для синхронного перевода не настроен отдельный аудиовыход.");
                if (mappings.Values.Any(ids => ids.Contains(translationOutputId, StringComparer.Ordinal)))
                    throw new PlaybackException("TRANSLATION_OUTPUT_ASSIGNED_TO_ROOM", "Выход перевода не должен быть назначен комнате.");
                if (!_devices.HasOutput(deviceId, translationOutputId))
                    throw new PlaybackException("TRANSLATION_OUTPUT_UNAVAILABLE", $"Выход перевода '{translationOutputId}' недоступен.");
            }
        }

        foreach (var step in steps)
        {
            var hasAudioSource = step.AudioFileId.HasValue || step.AudioTracks.Count > 0;
            var hasVideoSource = step.VideoFileId.HasValue;
            var hasApiSource = step.ApiOperationId.HasValue;
            var stepKind = string.IsNullOrWhiteSpace(step.Kind)
                ? (hasApiSource ? "api" : hasVideoSource ? "video" : "audio")
                : step.Kind.Trim().ToLowerInvariant();

            if (stepKind is not ("audio" or "video" or "api"))
                throw new PlaybackException("INVALID_STEP_KIND", $"Unsupported scenario step type '{step.Kind}'.");
            if (stepKind == "audio" && (!hasAudioSource || hasVideoSource || hasApiSource))
                throw new PlaybackException("INVALID_STEP_SOURCE", "Audio steps require an audio source and cannot contain video or API sources.");
            if (stepKind == "video" && (!hasVideoSource || hasApiSource))
                throw new PlaybackException("INVALID_STEP_SOURCE", "Video steps require a video source and cannot contain an API operation.");
            if (stepKind == "api" && (!hasApiSource || hasAudioSource || hasVideoSource))
                throw new PlaybackException("INVALID_STEP_SOURCE", "API steps require an API operation and cannot contain media sources.");
            if (hasApiSource && stepKind != "api")
                throw new PlaybackException("INVALID_STEP_KIND", "API operation requires API step type.");

            if (stepKind == "api")
            {
                if (step.ApiOperation is null)
                    throw new PlaybackException("API_OPERATION_NOT_FOUND", $"API operation '{step.ApiOperationId}' was not found.");
                if (!step.ApiOperation.IsEnabled || !step.ApiOperation.Integration.IsEnabled)
                    throw new PlaybackException("API_OPERATION_DISABLED", $"API operation '{step.ApiOperation.Name}' or its integration is disabled.");
                if (step.RoomId.HasValue || step.AudioFileId.HasValue || step.VideoFileId.HasValue ||
                    step.TranslationAudioFileId.HasValue || step.MediaHostId.HasValue || step.AudioTracks.Count > 0)
                    throw new PlaybackException("INVALID_API_STEP", "API steps cannot contain media, room or audio-track settings.");
                continue;
            }
            if (step.VideoFileId.HasValue)
            {
                var videoMode = step.VideoAudioMode ?? "Muted";
                if (!new[] { "Muted", "HostOutput", "RoomOutput" }.Contains(videoMode, StringComparer.OrdinalIgnoreCase))
                    throw new PlaybackException("INVALID_VIDEO_AUDIO_MODE", $"Unsupported video audio mode '{videoMode}'.");
                if (step.TranslationAudioFileId.HasValue)
                    throw new PlaybackException("INVALID_VIDEO_TRANSLATION", "A video step cannot use a separate translation audio file.");
            }
            if (step.AudioFileId.HasValue || step.AudioTracks.Count > 0)
            {
                if (step.RoomId is null || step.Room is null)
                    throw new PlaybackException("ROOM_NOT_FOUND", $"Room '{step.RoomId}' was not found.");
                if (!mappings.TryGetValue(step.RoomId.Value, out var outputIds) || outputIds.Count == 0)
                    throw new PlaybackException("OUTPUT_NOT_MAPPED", $"Room '{step.Room.Name}' has no audio output mapping.");
                foreach (var outputId in outputIds)
                    if (!_devices.HasOutput(deviceId!, outputId))
                        throw new PlaybackException("OUTPUT_UNAVAILABLE", $"Output '{outputId}' is not available.");

                if (step.AudioFileId.HasValue)
                {
                    if (step.AudioFile is null)
                        throw new PlaybackException("AUDIO_FILE_NOT_FOUND", $"Audio file '{step.AudioFileId}' was not found.");
                    var path = GetAudioPath(step.AudioFile.StorageFileName);
                    if (!File.Exists(path))
                        throw new PlaybackException("AUDIO_FILE_MISSING", $"Audio file '{step.AudioFile.FileName}' is missing.");
                }
            }
            if (step.VideoFileId.HasValue &&
                string.Equals(step.VideoAudioMode, "RoomOutput", StringComparison.OrdinalIgnoreCase))
            {
                if (step.RoomId is null || step.Room is null)
                    throw new PlaybackException("ROOM_NOT_FOUND", $"Room '{step.RoomId}' was not found.");
                if (!mappings.TryGetValue(step.RoomId.Value, out var outputIds) || outputIds.Count == 0)
                    throw new PlaybackException("OUTPUT_NOT_MAPPED", $"Room '{step.Room.Name}' has no audio output mapping.");
                foreach (var outputId in outputIds)
                    if (!_devices.HasOutput(deviceId!, outputId))
                        throw new PlaybackException("OUTPUT_UNAVAILABLE", $"Output '{outputId}' is not available.");
            }

            if (step.TranslationAudioFile is not null)
            {
                if (step.TranslationAudioFileId == step.AudioFileId)
                    throw new PlaybackException("INVALID_TRANSLATION_AUDIO", "Основная дорожка и перевод должны быть разными аудиофайлами.");
                var translationPath = GetAudioPath(step.TranslationAudioFile.StorageFileName);
                if (!File.Exists(translationPath))
                    throw new PlaybackException("TRANSLATION_FILE_MISSING", $"Translation audio file '{step.TranslationAudioFile.FileName}' is missing.");
            }
            if (step.AudioTracks.Count > 0)
            {
                var primary = step.PrimaryLanguage?.Trim().ToLowerInvariant();
                if (primary is not ("ru" or "kk" or "en"))
                    throw new PlaybackException("PRIMARY_LANGUAGE_REQUIRED", $"Step {step.Order}: select RU, KZ or EN as the primary language.");
                if (step.AudioTracks.Count != 3 ||
                    !new[] { "ru", "kk", "en" }.All(code => step.AudioTracks.Any(t => t.LanguageCode.Equals(code, StringComparison.OrdinalIgnoreCase))))
                    throw new PlaybackException("MULTILINGUAL_TRACKS_INCOMPLETE", $"Step {step.Order}: RU, KZ and EN audio files are required.");
                var primaryTrack = step.AudioTracks.FirstOrDefault(t => t.LanguageCode.Equals(primary, StringComparison.OrdinalIgnoreCase));
                if (primaryTrack is null || step.AudioFileId != primaryTrack.AudioFileId)
                    throw new PlaybackException("PRIMARY_AUDIO_TRACK_MISMATCH", $"Step {step.Order}: the legacy AudioFileId field must reference the audio track selected as the primary language.");
                var trackIds = step.AudioTracks.Select(t => t.AudioFileId).ToArray();
                if (trackIds.Distinct().Count() != 3)
                    throw new PlaybackException("DUPLICATE_LANGUAGE_AUDIO", $"Step {step.Order}: each language must use its own prepared audio file.");
                foreach (var track in step.AudioTracks)
                {
                    if (track.AudioFile is null)
                        throw new PlaybackException("AUDIO_FILE_NOT_FOUND", $"Audio file for language '{track.LanguageCode}' was not found.");
                    if (!File.Exists(GetAudioPath(track.AudioFile.StorageFileName)))
                        throw new PlaybackException("AUDIO_FILE_MISSING", $"Audio file '{track.AudioFile.FileName}' is missing.");
                    if (!track.LanguageCode.Equals(primary, StringComparison.OrdinalIgnoreCase))
                    {
                        // No enabled route means this translation language is intentionally
                        // omitted. The primary track still plays to the room output.
                        if (!translationRoutes.TryGetValue(track.LanguageCode, out var route))
                            continue;
                        if (!_devices.HasOutput(deviceId!, route.OutputId))
                            throw new PlaybackException("TRANSLATION_OUTPUT_UNAVAILABLE", $"Translation output '{route.OutputId}' is unavailable.");
                        if (mappings.Values.Any(ids => ids.Contains(route.OutputId, StringComparer.Ordinal)))
                            throw new PlaybackException("TRANSLATION_OUTPUT_ASSIGNED_TO_ROOM", $"Translation output '{route.OutputId}' is also assigned to a room.");
                    }
                }
            }

            if (step.VideoFileId.HasValue)
            {
                if (step.VideoFile is null)
                    throw new PlaybackException("VIDEO_FILE_NOT_FOUND", $"Video file '{step.VideoFileId}' was not found.");
                if (step.MediaHost is null ||
                    !string.Equals(step.MediaHost.Status, "Online", StringComparison.OrdinalIgnoreCase))
                    throw new PlaybackException("MEDIA_HOST_UNAVAILABLE", $"Media Host '{step.MediaHost?.Name ?? step.MediaHostId?.ToString()}' is unavailable.");
                var videoPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Audexa", "Video", step.VideoFile.StorageFileName);
                if (!File.Exists(videoPath))
                    throw new PlaybackException("VIDEO_FILE_MISSING", $"Video file '{step.VideoFile.FileName}' is missing from storage.");
                if (string.IsNullOrWhiteSpace(step.DisplayKey))
                    throw new PlaybackException("DISPLAY_NOT_CONFIGURED", "A display must be selected for video playback.");
                var displayExists = await db.DisplayDevices.AsNoTracking().AnyAsync(
                    x => x.MediaHostId == step.MediaHostId && x.DisplayKey == step.DisplayKey,
                    cancellationToken);
                if (!displayExists)
                    throw new PlaybackException("DISPLAY_UNAVAILABLE", $"Display '{step.DisplayKey}' is not registered on the selected Media Host.");
            }
        }

        if (scenario.StopPrevious && HasActiveSessions())
            await StopAsync(cancellationToken);

        var cts = new CancellationTokenSource();
        var sessionId = Guid.NewGuid();
        var stepStates = steps.Select((step, index) => new PlaybackStepStateDto(
            index + 1,
            step.RoomId,
            step.Room?.Name,
            step.AudioFileId,
            step.AudioFile?.FileName,
            "pending",
            step.DelayMs,
            0,
            0,
            step.VideoFile?.DurationMs is long videoDuration
                ? Math.Max(0.001, videoDuration / 1000d)
                : step.AudioFile is not null
                    ? Math.Max(0.001, Math.Max(step.AudioFile.Duration.TotalSeconds, step.TranslationAudioFile?.Duration.TotalSeconds ?? 0))
                    : 0,
            step.AudioFile is not null && step.RoomId.HasValue && mappings.TryGetValue(step.RoomId.Value, out var outputs)
                ? step.TranslationAudioFile is null ? string.Join(",", outputs) : $"{string.Join(",", outputs)}; translation={translationOutputId}"
                : null,
            null,
            step.VideoFileId,
            step.VideoFile?.FileName,
            step.MediaHostId,
            step.DisplayKey,
            step.VideoAudioMode ?? (step.VideoFileId.HasValue ? "Muted" : null),
            step.ApiOperationId,
            step.ApiOperation?.Name,
            step.ApiOperation?.PathTemplate)).ToList();

        var session = new PlaybackSession(sessionId, cts, new PlaybackStateDto(
            "starting", scenario.Id, scenario.Name, 0, steps.Count > 0 ? 1 : null,
            steps.Count, DateTime.UtcNow, null, [], stepStates, null));

        lock (_sync)
        {
            PruneCompletedSessions();
            _sessions.Add(sessionId, session);
        }

        _logger.LogInformation(new EventId(7001, "scenario.started"),
            "Scenario started. ScenarioId={ScenarioId}; ScenarioName={ScenarioName}; SessionId={SessionId}; StepCount={StepCount}; DeviceId={DeviceId}",
            scenario.Id, scenario.Name, sessionId, steps.Count, deviceId ?? "none");

        var previous = _currentSession.Value;
        _currentSession.Value = session;
        try
        {
            session.Task = Task.Run(
                () => RunScenarioAsync(scenario, deviceId, mappings, translationOutputId, translationRoutes, cts.Token),
                CancellationToken.None);
        }
        finally { _currentSession.Value = previous; }

        return session.State;
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        PlaybackSession[] sessions;
        lock (_sync) sessions = _sessions.Values.Where(x => IsActive(x.State.Status)).ToArray();

        // Cancel every session before awaiting any worker. Otherwise releasing a
        // room while stopping session A could let waiting session B start briefly.
        foreach (var session in sessions)
        {
            _logger.LogInformation(new EventId(7002, "playback.stop_all_requested"), "Stop all requested. SessionId={SessionId}; ScenarioId={ScenarioId}; ScenarioName={ScenarioName}", session.Id, session.State.ScenarioId, session.State.ScenarioName);
            try { session.Cts.Cancel(); }
            catch (ObjectDisposedException) { }
            lock (_sync) session.Active?.Stop();
        }

        foreach (var session in sessions)
        {
            var previous = _currentSession.Value;
            _currentSession.Value = session;
            try
            {
                if (session.Task is not null)
                {
                    try { await session.Task; }
                    catch (OperationCanceledException) { }
                }
                NormalizeStoppedSteps();
            }
            finally { _currentSession.Value = previous; }
        }
    }

    public async Task StopSessionAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        PlaybackSession? session;
        lock (_sync) _sessions.TryGetValue(sessionId, out session);
        if (session is null) throw new PlaybackException("SESSION_NOT_FOUND", "Playback session was not found.");

        var previous = _currentSession.Value;
        _currentSession.Value = session;
        try
        {
            if (!IsActive(session.State.Status)) return;
            _logger.LogInformation(new EventId(7003, "scenario.stopped"), "Scenario stop requested. SessionId={SessionId}; ScenarioId={ScenarioId}; ScenarioName={ScenarioName}", session.Id, session.State.ScenarioId, session.State.ScenarioName);
            session.Cts.Cancel();
            lock (_sync) session.Active?.Stop();
            if (session.Task is not null)
            {
                try { await session.Task; }
                catch (OperationCanceledException) { }
            }
            NormalizeStoppedSteps();
        }
        finally { _currentSession.Value = previous; }
    }

    public Task PauseSessionAsync(Guid sessionId, CancellationToken cancellationToken = default) => ChangeSessionPauseAsync(sessionId, true);
    public Task ResumeSessionAsync(Guid sessionId, CancellationToken cancellationToken = default) => ChangeSessionPauseAsync(sessionId, false);

    private Task ChangeSessionPauseAsync(Guid sessionId, bool pause)
    {
        PlaybackSession? session;
        lock (_sync) _sessions.TryGetValue(sessionId, out session);
        if (session is null) throw new PlaybackException("SESSION_NOT_FOUND", "Playback session was not found.");
        lock (_sync)
        {
            if (pause)
            {
                if (session.State.Status == "playing" && session.ActiveVideo is not null)
                {
                    session.PauseRequested = true;
                    session.Active?.Pause();
                    var pausedSteps = session.State.Steps.ToList();
                    var pausedIndex = pausedSteps.FindIndex(x => x.Step == session.State.CurrentStep);
                    if (pausedIndex >= 0) pausedSteps[pausedIndex] = pausedSteps[pausedIndex] with { Status = "paused" };
                    session.State = session.State with { Status = "paused", Steps = pausedSteps };
                    return Task.CompletedTask;
                }

                if (session.State.Status == "playing" && session.Active is not null)
                {
                    session.Active.Pause();
                    session.State = session.State with { Status = "paused" };
                    return Task.CompletedTask;
                }

                // A session waiting for a room can be paused without acquiring
                // the room. It keeps waiting and resumes when explicitly asked.
                if (session.State.Status == "waiting" && session.Active is null)
                {
                    session.PauseRequested = true;
                    var steps = session.State.Steps.ToList();
                    var index = steps.FindIndex(x => x.Step == session.State.CurrentStep);
                    if (index >= 0) steps[index] = steps[index] with { Status = "paused" };
                    session.State = session.State with { Status = "paused", Steps = steps };
                }
                return Task.CompletedTask;
            }

            if (session.State.Status != "paused") return Task.CompletedTask;
            if (session.ActiveVideo is not null)
            {
                session.PauseRequested = false;
                session.Active?.Resume();
                var resumedSteps = session.State.Steps.ToList();
                var resumedIndex = resumedSteps.FindIndex(x => x.Step == session.State.CurrentStep);
                if (resumedIndex >= 0) resumedSteps[resumedIndex] = resumedSteps[resumedIndex] with { Status = "playing" };
                session.State = session.State with { Status = "playing", Steps = resumedSteps };
            }
            else if (session.Active is not null)
            {
                session.Active.Resume();
                session.State = session.State with { Status = "playing" };
            }
            else
            {
                session.PauseRequested = false;
                var steps = session.State.Steps.ToList();
                var index = steps.FindIndex(x => x.Step == session.State.CurrentStep);
                if (index >= 0) steps[index] = steps[index] with { Status = "waiting" };
                session.State = session.State with { Status = "waiting", Steps = steps };
            }
        }
        return Task.CompletedTask;
    }

    public Task SkipStepAsync(Guid sessionId, int stepNumber, CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            if (!_sessions.TryGetValue(sessionId, out var session) ||
                !IsActive(session.State.Status) ||
                stepNumber < 1 || stepNumber > session.State.TotalSteps ||
                session.State.CurrentStep != stepNumber)
            {
                throw new PlaybackException("NO_ACTIVE_STEP", "The selected scenario step is no longer active.");
            }

            var step = session.State.Steps.FirstOrDefault(x => x.Step == stepNumber);
            if (step is null || step.Status is not ("playing" or "paused" or "waiting" or "delaying"))
                throw new PlaybackException("NO_ACTIVE_STEP", "The selected scenario step is no longer active.");

            // Store the request on the session as well as the runtime. A step may
            // be waiting to reserve its room and therefore have no runtime yet.
            session.SkipRequestedStep = stepNumber;
            _logger.LogInformation(new EventId(7004, "scenario.step_skipped"), "Scenario step skip requested. SessionId={SessionId}; ScenarioId={ScenarioId}; StepNumber={StepNumber}", sessionId, session.State.ScenarioId, stepNumber);
            if (session.Active is { } active && step.RoomId.HasValue && active.RoomId == step.RoomId.Value)
                active.RequestSkip();
            if (session.ActiveVideo is { } activeVideo && activeVideo.StepNumber == stepNumber)
                activeVideo.RequestSkip();

            // Wake room waiters so a skipped step does not start later when its
            // room becomes free. The signal is shared, so all waiters re-check
            // their own session state before proceeding.
            var previous = _roomChanged;
            _roomChanged = NewRoomSignal();
            previous.TrySetResult(true);
        }
        return Task.CompletedTask;
    }

    public Task PauseAsync(CancellationToken cancellationToken = default)
    {
        var session = GetPreferredActiveSession();
        return session is null ? Task.CompletedTask : PauseSessionAsync(session.Id, cancellationToken);
    }

    public Task ResumeAsync(CancellationToken cancellationToken = default)
    {
        var session = GetPreferredActiveSession();
        return session is null ? Task.CompletedTask : ResumeSessionAsync(session.Id, cancellationToken);
    }

    private PlaybackSession? GetPreferredActiveSession()
    {
        lock (_sync)
            return _sessions.Values
                .Where(x => IsActive(x.State.Status))
                .OrderByDescending(x => x.State.StartedAt)
                .FirstOrDefault();
    }

    public async Task SetRoomVolumeAsync(Guid roomId, int volume, CancellationToken cancellationToken = default)
    {
        volume = Math.Clamp(volume, 0, 100);

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var room = await db.Rooms.FirstOrDefaultAsync(x => x.Id == roomId, cancellationToken);
        if (room is null) throw new PlaybackException("ROOM_NOT_FOUND", "Room was not found.");

        room.Volume = volume;
        await db.SaveChangesAsync(cancellationToken);

        lock (_sync)
        {
            foreach (var session in _sessions.Values)
                if (session.Active?.RoomId == roomId) session.Active.SetRoomVolume(volume);
        }
    }

    public async Task SetAudioGainAsync(Guid audioFileId, int gainDb, CancellationToken cancellationToken = default)
    {
        gainDb = Math.Clamp(gainDb, -24, 24);

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var audio = await db.AudioFiles.FirstOrDefaultAsync(x => x.Id == audioFileId, cancellationToken);
        if (audio is null) throw new PlaybackException("AUDIO_FILE_NOT_FOUND", "Audio file was not found.");

        audio.VolumeDb = gainDb;
        await db.SaveChangesAsync(cancellationToken);

        lock (_sync)
        {
            foreach (var session in _sessions.Values)
            {
                if (session.Active?.AudioFileId == audioFileId)
                    session.Active.SetAudioGainDb(gainDb);
                else if (session.Active?.TranslationAudioFileId == audioFileId)
                    session.Active.SetTranslationAudioGainDb(gainDb);
            }
        }
    }

    private bool HasActiveSessions()
    {
        lock (_sync) return _sessions.Values.Any(x => IsActive(x.State.Status));
    }

    private void PruneCompletedSessions()
    {
        var completed = _sessions.Values
            .Where(x => !IsActive(x.State.Status))
            .OrderByDescending(x => x.State.FinishedAt ?? x.State.StartedAt)
            .ToList();
        foreach (var stale in completed.Skip(25)) _sessions.Remove(stale.Id);
    }

    private static bool IsActive(string status) => status is "starting" or "playing" or "paused" or "waiting";

    private static TaskCompletionSource<bool> NewRoomSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private async Task<bool> ReserveRoomAsync(PlaybackSession session, Guid roomId, int stepNumber, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            bool isPaused;
            lock (_sync)
            {
                if (session.SkipRequestedStep == stepNumber)
                {
                    session.SkipRequestedStep = null;
                    return false;
                }
                isPaused = session.PauseRequested;
            }
            if (isPaused)
            {
                await Task.Delay(100, token);
                continue;
            }

            Task waitTask;
            lock (_sync)
            {
                if (session.SkipRequestedStep == stepNumber)
                {
                    session.SkipRequestedStep = null;
                    return false;
                }
                if (!_roomOwners.TryGetValue(roomId, out var owner) || owner == session.Id)
                {
                    _roomOwners[roomId] = session.Id;
                    return true;
                }
                waitTask = _roomChanged.Task;
            }

            SetStepState(stepNumber, "waiting", 0, 0);
            await waitTask.WaitAsync(token);
        }
    }

    private async Task<bool> ReserveDisplayAsync(
        PlaybackSession session,
        Guid hostId,
        string displayKey,
        int stepNumber,
        CancellationToken token)
    {
        var key = (hostId, displayKey.Trim().ToUpperInvariant());
        while (true)
        {
            token.ThrowIfCancellationRequested();
            lock (_sync)
            {
                if (session.SkipRequestedStep == stepNumber)
                {
                    session.SkipRequestedStep = null;
                    return false;
                }
                if (session.PauseRequested)
                {
                    // The session remains paused without claiming the display.
                }
                else if (!_displayOwners.TryGetValue(key, out var owner) || owner == session.Id)
                {
                    _displayOwners[key] = session.Id;
                    return true;
                }
            }

            SetStepState(stepNumber, session.PauseRequested ? "paused" : "waiting", 0, 0);
            Task waitTask;
            lock (_sync) waitTask = _roomChanged.Task;
            await Task.WhenAny(waitTask, Task.Delay(100, token));
        }
    }

    private void ReleaseDisplay(Guid hostId, string displayKey, Guid sessionId)
    {
        var key = (hostId, displayKey.Trim().ToUpperInvariant());
        lock (_sync)
        {
            if (_displayOwners.TryGetValue(key, out var owner) && owner == sessionId)
            {
                _displayOwners.Remove(key);
                var previous = _roomChanged;
                _roomChanged = NewRoomSignal();
                previous.TrySetResult(true);
            }
        }
    }

    private void ReleaseSessionDisplays(Guid sessionId)
    {
        lock (_sync)
        {
            var displays = _displayOwners.Where(x => x.Value == sessionId).Select(x => x.Key).ToList();
            if (displays.Count == 0) return;
            foreach (var display in displays) _displayOwners.Remove(display);
            var previous = _roomChanged;
            _roomChanged = NewRoomSignal();
            previous.TrySetResult(true);
        }
    }

    private void ReleaseRoom(Guid roomId, Guid sessionId)
    {
        lock (_sync)
        {
            if (_roomOwners.TryGetValue(roomId, out var owner) && owner == sessionId)
            {
                _roomOwners.Remove(roomId);
                var previous = _roomChanged;
                _roomChanged = NewRoomSignal();
                previous.TrySetResult(true);
            }
        }
    }

    private void ReleaseSessionRooms(Guid sessionId)
    {
        lock (_sync)
        {
            var rooms = _roomOwners.Where(x => x.Value == sessionId).Select(x => x.Key).ToList();
            if (rooms.Count == 0) return;
            foreach (var room in rooms) _roomOwners.Remove(room);
            var previous = _roomChanged;
            _roomChanged = NewRoomSignal();
            previous.TrySetResult(true);
        }
    }

    private sealed class PlaybackSession(Guid id, CancellationTokenSource cts, PlaybackStateDto state)
    {
        public Guid Id { get; } = id;
        public CancellationTokenSource Cts { get; set; } = cts;
        public Task? Task { get; set; }
        public PlaybackRuntime? Active { get; set; }
        public VideoPlaybackRuntime? ActiveVideo { get; set; }
        public bool PauseRequested { get; set; }
        public int? SkipRequestedStep { get; set; }
        public PlaybackStateDto State { get; set; } = state;
    }

    private async Task RunScenarioAsync(
        Scenario scenario,
        string? deviceId,
        Dictionary<Guid, List<string>> mappings,
        string? translationOutputId,
        IReadOnlyDictionary<string, TranslationRoute> translationRoutes,
        CancellationToken cancellationToken)
    {
        var session = _currentSession.Value ?? throw new InvalidOperationException("Playback session context is missing.");
        var previousSession = _currentSession.Value;
        _currentSession.Value = session;
        try
        {
            using var apiScope = _scopeFactory.CreateScope();
            var apiExecutor = apiScope.ServiceProvider.GetRequiredService<Audexa.Backend.Services.ApiGateway.ApiRequestExecutor>();
            var steps = scenario.Steps.OrderBy(x => x.Order).ToList();

            do
            {
                for (var i = 0; i < steps.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var step = steps[i];
                    var stepNumber = i + 1;
                    var roomReserved = false;
                    var isApiStep = step.ApiOperationId.HasValue;

                    var videoRoomOutput = step.VideoFileId.HasValue &&
                        string.Equals(step.VideoAudioMode, "RoomOutput", StringComparison.OrdinalIgnoreCase);
                    if (!isApiStep && (step.AudioFileId.HasValue || step.AudioTracks.Count > 0 || videoRoomOutput))
                    {
                        if (step.RoomId is not Guid roomId)
                            throw new PlaybackException("ROOM_NOT_FOUND", $"Room '{step.RoomId}' was not found.");
                        roomReserved = await ReserveRoomAsync(session, roomId, stepNumber, cancellationToken);
                        if (!roomReserved)
                        {
                            SetStepState(stepNumber, "stopped", 0, 0);
                            continue;
                        }
                    }

                    var displayReserved = false;
                    if (!isApiStep && step.VideoFileId.HasValue)
                    {
                        displayReserved = await ReserveDisplayAsync(
                            session,
                            step.MediaHostId!.Value,
                            step.DisplayKey!,
                            stepNumber,
                            cancellationToken);
                        if (!displayReserved)
                        {
                            SetStepState(stepNumber, "stopped", 0, 0);
                            if (roomReserved) ReleaseRoom(step.RoomId!.Value, session.Id);
                            continue;
                        }
                    }

                    PlaybackRuntime? runtime = null;
                    if (step.AudioFileId.HasValue || step.AudioTracks.Count > 0)
                    {
                        var primaryTrack = step.AudioTracks.FirstOrDefault(x =>
                            x.LanguageCode.Equals(step.PrimaryLanguage, StringComparison.OrdinalIgnoreCase));
                        runtime = new PlaybackRuntime(
                            deviceId!,
                            step.RoomId!.Value,
                            primaryTrack?.AudioFileId ?? step.AudioFileId!.Value,
                            step.Room!.Volume,
                            primaryTrack?.AudioFile.VolumeDb ?? step.AudioFile?.VolumeDb ?? 0,
                            step.TranslationAudioFileId,
                            step.TranslationAudioFile?.VolumeDb ?? 0);
                        lock (_sync) _active = runtime;
                    }
                    else if (videoRoomOutput)
                    {
                        runtime = new PlaybackRuntime(
                            deviceId!,
                            step.RoomId!.Value,
                            null,
                            step.Room!.Volume,
                            step.VideoFile!.GainDb);
                        lock (_sync) _active = runtime;
                    }

                    if (step.DelayMs > 0)
                    {
                        var remaining = step.DelayMs / 1000d;
                        SetStepState(stepNumber, "delaying", 0, remaining);
                        var delayStart = DateTime.UtcNow;
                        while (remaining > 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (runtime?.SkipRequested == true || session.SkipRequestedStep == stepNumber ||
                                (session.ActiveVideo?.StepNumber == stepNumber && session.ActiveVideo.SkipRequested))
                                break;
                            await Task.Delay(100, cancellationToken);
                            remaining = Math.Max(0, step.DelayMs / 1000d - (DateTime.UtcNow - delayStart).TotalSeconds);
                            SetStepState(stepNumber, "delaying", 0, remaining);
                        }

                        if (runtime?.SkipRequested == true || session.SkipRequestedStep == stepNumber ||
                                (session.ActiveVideo?.StepNumber == stepNumber && session.ActiveVideo.SkipRequested))
                        {
                            lock (_sync)
                            {
                                if (_active == runtime) _active = null;
                                if (session.SkipRequestedStep == stepNumber) session.SkipRequestedStep = null;
                            }
                            SetStepState(stepNumber, "stopped", 0, 0);
                            if (roomReserved) ReleaseRoom(step.RoomId!.Value, session.Id);
                            if (displayReserved) ReleaseDisplay(step.MediaHostId!.Value, step.DisplayKey!, session.Id);
                            continue;
                        }
                    }

                    SetStepState(stepNumber, "playing", 0, 0);
                    if (isApiStep)
                    {
                        if (step.ApiOperation is null)
                            throw new PlaybackException("API_OPERATION_NOT_FOUND", $"API operation '{step.ApiOperationId}' was not found.");
                        Dictionary<string, System.Text.Json.JsonElement>? parameters = null;
                        if (!string.IsNullOrWhiteSpace(step.ApiParametersJson))
                            parameters = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, System.Text.Json.JsonElement>>(step.ApiParametersJson);
                        var result = await apiExecutor.ExecuteAsync(
                            step.ApiOperation.Integration,
                            step.ApiOperation,
                            parameters,
                            cancellationToken);
                        if (!result.Success)
                            throw new PlaybackException("API_REQUEST_FAILED",
                                $"API operation '{step.ApiOperation.Name}' failed: {result.Error ?? "Unknown error"}");
                        SetStepState(stepNumber, "finished", 0, 0);
                        _logger.LogInformation("Scenario API step completed. ScenarioId={ScenarioId}; Step={Step}; OperationId={OperationId}; HttpStatus={HttpStatus}; DurationMs={DurationMs}",
                            scenario.Id, stepNumber, step.ApiOperationId, result.StatusCode, result.DurationMs);
                        continue;
                    }
                    if (step.VideoFileId.HasValue)
                    {
                        var videoRuntime = new VideoPlaybackRuntime(stepNumber);
                        lock (_sync) session.ActiveVideo = videoRuntime;
                        using var roomAudioCts = runtime is null
                            ? null
                            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        Task? roomAudioTask = null;
                        try
                        {
                            var mode = step.VideoAudioMode ?? "Muted";
                            var videoTask = _mediaPlayback.PlayAsync(
                                step.MediaHostId!.Value,
                                step.DisplayKey!,
                                step.VideoFile!,
                                mode,
                                () => session.PauseRequested,
                                () => videoRuntime.SkipRequested,
                                (position, duration) => SetStepState(
                                    stepNumber,
                                    session.PauseRequested ? "paused" : "playing",
                                    position,
                                    0,
                                    duration),
                                roomAudioCts?.Token ?? cancellationToken);
                            if (runtime is not null)
                            {
                                var roomOutputs = mappings[step.RoomId!.Value];
                                if (step.AudioTracks.Count > 0)
                                {
                                    roomAudioTask = PlayMultilingualFileAsync(
                                        deviceId!, roomOutputs, step, translationRoutes,
                                        stepNumber, runtime, roomAudioCts!.Token);
                                }
                                else if (step.AudioFile is not null)
                                {
                                    roomAudioTask = PlayFileAsync(
                                        deviceId!, roomOutputs, step.AudioFile,
                                        step.TranslationAudioFile, translationOutputId,
                                        scenario, step, stepNumber, steps.Count,
                                        runtime, roomAudioCts!.Token);
                                }
                                else
                                {
                                    roomAudioTask = PlayVideoAudioAsync(
                                        deviceId!, roomOutputs, step.VideoFile!, runtime,
                                        () => session.PauseRequested, roomAudioCts!.Token);
                                }
                            }
                            if (roomAudioTask is not null)
                                await Task.WhenAll(videoTask, roomAudioTask);
                            else
                                await videoTask;
                        }
                        catch
                        {
                            roomAudioCts?.Cancel();
                            throw;
                        }
                        finally
                        {
                            roomAudioCts?.Cancel();
                            if (roomAudioTask is not null)
                            {
                                try
                                {
                                    await roomAudioTask;
                                }
                                catch (OperationCanceledException) when (roomAudioCts?.IsCancellationRequested == true)
                                {
                                }
                            }
                            lock (_sync)
                            {
                                if (session.ActiveVideo == videoRuntime) session.ActiveVideo = null;
                                if (_active == runtime) _active = null;
                                if (session.SkipRequestedStep == stepNumber) session.SkipRequestedStep = null;
                            }
                        }

                        if (videoRuntime.SkipRequested)
                            SetStepState(stepNumber, "stopped", 0, 0);
                        else
                            SetStepState(stepNumber, "finished", step.VideoFile?.DurationMs is long duration ? duration / 1000d : 0, 0);
                        if (displayReserved) ReleaseDisplay(step.MediaHostId!.Value, step.DisplayKey!, session.Id);
                        if (roomReserved) ReleaseRoom(step.RoomId!.Value, session.Id);
                        continue;
                    }

                    if (runtime is null || deviceId is null)
                        throw new PlaybackException("INVALID_STEP", $"Scenario step {stepNumber} has no valid playback source.");

                    if (step.AudioTracks.Count > 0)
                    {
                        await PlayMultilingualFileAsync(
                            deviceId, mappings[step.RoomId!.Value], step, translationRoutes,
                            stepNumber, runtime, cancellationToken);
                    }
                    else
                    {
                        if (step.AudioFile is null)
                            throw new PlaybackException("INVALID_STEP", $"Scenario step {stepNumber} has no valid audio file.");
                        await PlayFileAsync(
                        deviceId,
                        mappings[step.RoomId!.Value],
                        step.AudioFile,
                        step.TranslationAudioFile,
                        translationOutputId,
                        scenario,
                        step,
                        stepNumber,
                        steps.Count,
                        runtime,
                        cancellationToken);
                    }

                    if (runtime.SkipRequested)
                    {
                        lock (_sync)
                        {
                            if (_active == runtime) _active = null;
                            if (session.SkipRequestedStep == stepNumber) session.SkipRequestedStep = null;
                        }
                        SetStepState(stepNumber, "stopped", 0, 0);
                        ReleaseRoom(step.RoomId!.Value, session.Id);
                        continue;
                    }

                    SetStepState(stepNumber, "finished", Math.Max(
                        step.AudioFile?.Duration.TotalSeconds ?? 0,
                        step.TranslationAudioFile?.Duration.TotalSeconds ?? 0), 0);

                    lock (_sync)
                    {
                        if (_active == runtime) _active = null;
                        if (session.SkipRequestedStep == stepNumber) session.SkipRequestedStep = null;
                    }
                    ReleaseRoom(step.RoomId!.Value, session.Id);
                }
            } while (string.Equals(scenario.Repeat, "loop", StringComparison.OrdinalIgnoreCase));

            SetStateTerminal("idle", scenario);
            _logger.LogInformation(new EventId(7005, "scenario.completed"), "Scenario completed. ScenarioId={ScenarioId}; ScenarioName={ScenarioName}; SessionId={SessionId}", scenario.Id, scenario.Name, session.Id);
        }
        catch (OperationCanceledException)
        {
            SetStateTerminal("stopped", scenario);
            _logger.LogInformation(new EventId(7006, "scenario.cancelled"), "Scenario cancelled or stopped. ScenarioId={ScenarioId}; ScenarioName={ScenarioName}; SessionId={SessionId}", scenario.Id, scenario.Name, session.Id);
        }
        catch (Exception ex)
        {
            SetStateTerminal("error", scenario, GetFriendlyPlaybackError(ex));
            var code = ex is PlaybackException playbackException ? playbackException.Code : "UNEXPECTED_PLAYBACK_ERROR";
            _logger.LogError(new EventId(7007, "playback.error"), ex, "Scenario playback failed. ErrorCode={ErrorCode}; ScenarioId={ScenarioId}; ScenarioName={ScenarioName}; SessionId={SessionId}; Message={Message}", code, scenario.Id, scenario.Name, session.Id, ex.Message);
        }
        finally
        {
            if (session.ActiveVideo is { } activeVideo)
            {
                activeVideo.RequestSkip();
                session.ActiveVideo = null;
            }
            ReleaseSessionRooms(session.Id);
            ReleaseSessionDisplays(session.Id);
            lock (_sync)
            {
                _active?.Stop();
                _active = null;
            }
            session.Cts.Dispose();
            session.Task = null;
            _currentSession.Value = previousSession;
        }
    }

    private async Task PlayMultilingualFileAsync(
        string deviceId,
        IReadOnlyList<string> roomOutputIds,
        ScenarioStep step,
        IReadOnlyDictionary<string, TranslationRoute> routes,
        int stepNumber,
        PlaybackRuntime runtime,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlaybackException("UNSUPPORTED_PLATFORM", "Audio playback is supported on Windows only.");

        var primaryLanguage = step.PrimaryLanguage!.Trim().ToLowerInvariant();
        var tracks = new List<RoutedTrackSource>();
        var ownedSources = new List<WaveStream>();
        try
        {
            foreach (var track in step.AudioTracks.OrderBy(x => x.LanguageCode, StringComparer.OrdinalIgnoreCase))
            {
                var isPrimaryTrack = track.LanguageCode.Equals(primaryLanguage, StringComparison.OrdinalIgnoreCase);
                if (!isPrimaryTrack && !routes.ContainsKey(track.LanguageCode))
                    continue;

                var source = OpenSource(GetAudioPath(track.AudioFile.StorageFileName));
                ownedSources.Add(source);
                IReadOnlyCollection<int> channels;
                double gain;
                if (isPrimaryTrack)
                {
                    channels = roomOutputIds.Select(ParseOutputIndex).Distinct().ToArray();
                    gain = Math.Clamp(step.Room!.Volume, 0, 100) / 100d *
                           Math.Pow(10d, Math.Clamp(track.AudioFile.VolumeDb, -24, 24) / 20d);
                }
                else
                {
                    var route = routes[track.LanguageCode];
                    channels = [ParseOutputIndex(route.OutputId)];
                    gain = Math.Pow(10d, Math.Clamp(track.AudioFile.VolumeDb, -24, 24) / 20d);
                }

                if (channels.Count == 0)
                    throw new PlaybackException("OUTPUT_NOT_MAPPED", $"No output is assigned to language '{track.LanguageCode}'.");
                tracks.Add(new RoutedTrackSource(source, channels, gain));
            }

            var flattened = tracks.SelectMany(x => x.Channels).ToArray();
            if (flattened.Distinct().Count() != flattened.Length)
                throw new PlaybackException("OUTPUT_CHANNEL_COLLISION", "Two multilingual tracks are assigned to the same physical output channel.");

            var duration = step.AudioTracks.Max(x => x.AudioFile.Duration.TotalSeconds);
            await PlayMultiRoutedSourceAsync(
                deviceId, tracks, runtime, Math.Max(0.001, duration),
                () => runtime.PauseRequested,
                (status, position) => SetStepState(stepNumber, status, position, 0),
                cancellationToken);
        }
        finally
        {
            foreach (var source in ownedSources)
                source.Dispose();
        }
    }

    private async Task PlayMultiRoutedSourceAsync(
        string deviceId,
        IReadOnlyList<RoutedTrackSource> tracks,
        PlaybackRuntime runtime,
        double duration,
        Func<bool> isPauseRequested,
        Action<string, double>? reportProgress,
        CancellationToken cancellationToken)
    {
        var allChannels = tracks.SelectMany(x => x.Channels).Distinct().ToArray();
        using var output = CreateOutput(deviceId, allChannels, out var targetFormat);
        using var provider = new MultiRoutedWaveProvider(tracks, targetFormat, runtime);
        runtime.Attach(output, null);
        output.PlaybackStopped += (_, args) =>
        {
            if (args.Exception is not null) runtime.MarkOutputError(args.Exception);
        };

        var started = DateTime.UtcNow;
        var lastDeviceCheck = DateTime.MinValue;
        try
        {
            output.Init(provider);
            output.Play();
            while (output.PlaybackState != PlaybackState.Stopped)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (runtime.OutputError is { } outputError)
                    throw CreateOutputFailure(outputError);

                var now = DateTime.UtcNow;
                if (now - lastDeviceCheck >= TimeSpan.FromMilliseconds(300))
                {
                    lastDeviceCheck = now;
                    if (!_devices.IsDeviceAvailable(deviceId))
                        throw new PlaybackException("DEVICE_UNAVAILABLE", "Аудиоустройство отключено или недоступно.");
                }

                if (runtime.SkipRequested)
                {
                    output.Stop();
                    break;
                }

                if (isPauseRequested() && output.PlaybackState == PlaybackState.Playing)
                {
                    output.Pause();
                    reportProgress?.Invoke("paused", runtime.PausedPosition);
                    while (isPauseRequested() && !runtime.SkipRequested)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (runtime.OutputError is { } pausedError) throw CreateOutputFailure(pausedError);
                        await Task.Delay(100, cancellationToken);
                    }
                    if (runtime.SkipRequested) { output.Stop(); break; }
                    output.Play();
                    started = DateTime.UtcNow - TimeSpan.FromSeconds(runtime.PausedPosition);
                }

                var position = Math.Min(duration, (DateTime.UtcNow - started).TotalSeconds);
                if (output.PlaybackState == PlaybackState.Playing)
                {
                    runtime.PausedPosition = position;
                    reportProgress?.Invoke("playing", position);
                }
                if (runtime.EndOfStream) { output.Stop(); break; }
                await Task.Delay(100, cancellationToken);
            }

            if (!cancellationToken.IsCancellationRequested)
            {
                if (runtime.OutputError is { } stoppedError) throw CreateOutputFailure(stoppedError);
                if (!_devices.IsDeviceAvailable(deviceId))
                    throw new PlaybackException("DEVICE_UNAVAILABLE", "Аудиоустройство отключено или недоступно.");
            }
        }
        finally { runtime.Detach(); }
    }

    private async Task PlayFileAsync(
        string deviceId,
        IReadOnlyList<string> outputIds,
        AudioFile audio,
        AudioFile? translationAudio,
        string? translationOutputId,
        Scenario scenario,
        ScenarioStep step,
        int stepNumber,
        int totalSteps,
        PlaybackRuntime runtime,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlaybackException("UNSUPPORTED_PLATFORM", "Audio playback is supported on Windows only.");

        using var source = OpenSource(GetAudioPath(audio.StorageFileName));
        WaveStream? translationSource = null;

        try
        {
            if (translationAudio is not null)
            {
                if (string.IsNullOrWhiteSpace(translationOutputId))
                    throw new PlaybackException("TRANSLATION_OUTPUT_NOT_CONFIGURED", "Translation output is not configured.");

                translationSource = OpenSource(GetAudioPath(translationAudio.StorageFileName));
            }

            var mainChannels = outputIds.Select(ParseOutputIndex).Distinct().ToArray();
            if (mainChannels.Length == 0)
                throw new PlaybackException("OUTPUT_NOT_MAPPED", "No audio output is assigned to this room.");

            var translationChannels = translationAudio is null
                ? Array.Empty<int>()
                : [ParseOutputIndex(translationOutputId!)];

            if (translationChannels.Intersect(mainChannels).Any())
                throw new PlaybackException("OUTPUT_CHANNEL_COLLISION", "Translation output overlaps a room output.");

            await PlayRoutedSourceAsync(
                deviceId,
                source,
                mainChannels,
                runtime,
                Math.Max(0.001, Math.Max(
                    audio.Duration.TotalSeconds,
                    translationAudio?.Duration.TotalSeconds ?? 0)),
                () => runtime.PauseRequested,
                (status, position) => SetStepState(stepNumber, status, position, 0),
                cancellationToken,
                translationSource,
                translationChannels);
        }
        finally
        {
            translationSource?.Dispose();
        }
    }

    private async Task PlayVideoAudioAsync(
        string deviceId,
        IReadOnlyList<string> outputIds,
        VideoFile video,
        PlaybackRuntime runtime,
        Func<bool> isPauseRequested,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlaybackException("UNSUPPORTED_PLATFORM", "Audio playback is supported on Windows only.");

        var path = GetVideoPath(video.StorageFileName);
        using var decoder = FfmpegAudioDecoder.Open(path);
        var channels = outputIds.Select(ParseOutputIndex).Distinct().ToArray();
        if (channels.Length == 0)
            throw new PlaybackException("OUTPUT_NOT_MAPPED", "No audio output is assigned to this room.");

        await PlayRoutedSourceAsync(
            deviceId,
            decoder.Source,
            channels,
            runtime,
            Math.Max(0.001, (video.DurationMs ?? 1) / 1000d),
            isPauseRequested,
            null,
            cancellationToken);
        await decoder.EnsureSuccessfulAsync(cancellationToken);
    }

    private async Task PlayRoutedSourceAsync(
        string deviceId,
        WaveStream mainSource,
        IReadOnlyCollection<int> mainChannels,
        PlaybackRuntime runtime,
        double duration,
        Func<bool> isPauseRequested,
        Action<string, double>? reportProgress,
        CancellationToken cancellationToken,
        WaveStream? translationSource = null,
        IReadOnlyCollection<int>? translationChannels = null)
    {
        var allChannels = mainChannels.Concat(translationChannels ?? Array.Empty<int>()).Distinct().ToArray();
        using var output = CreateOutput(deviceId, allChannels, out var targetFormat);
        using var provider = new RoutedWaveProvider(
            mainSource,
            targetFormat,
            mainChannels,
            runtime,
            translationSource,
            translationChannels);

        runtime.Attach(output, provider);
        output.PlaybackStopped += (_, args) =>
        {
            if (args.Exception is not null)
                runtime.MarkOutputError(args.Exception);
        };

        var started = DateTime.UtcNow;
        var lastDeviceCheck = DateTime.MinValue;

        try
        {
            output.Init(provider);
            output.Play();

            while (output.PlaybackState != PlaybackState.Stopped)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (runtime.OutputError is { } outputError)
                    throw CreateOutputFailure(outputError);

                var now = DateTime.UtcNow;
                if (now - lastDeviceCheck >= TimeSpan.FromMilliseconds(300))
                {
                    lastDeviceCheck = now;
                    if (!_devices.IsDeviceAvailable(deviceId))
                        throw new PlaybackException(
                            "DEVICE_UNAVAILABLE",
                            "Аудиоустройство отключено или недоступно. Подключите устройство и запустите сценарий повторно.");
                }

                if (runtime.SkipRequested)
                {
                    output.Stop();
                    break;
                }

                if (isPauseRequested() && output.PlaybackState == PlaybackState.Playing)
                {
                    output.Pause();
                    reportProgress?.Invoke("paused", runtime.PausedPosition);
                    while (isPauseRequested() && !runtime.SkipRequested)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        if (runtime.OutputError is { } pausedOutputError)
                            throw CreateOutputFailure(pausedOutputError);

                        var pausedNow = DateTime.UtcNow;
                        if (pausedNow - lastDeviceCheck >= TimeSpan.FromMilliseconds(300))
                        {
                            lastDeviceCheck = pausedNow;
                            if (!_devices.IsDeviceAvailable(deviceId))
                                throw new PlaybackException(
                                    "DEVICE_UNAVAILABLE",
                                    "Аудиоустройство отключено или недоступно. Подключите устройство и запустите сценарий повторно.");
                        }

                        await Task.Delay(100, cancellationToken);
                    }

                    if (runtime.SkipRequested)
                    {
                        output.Stop();
                        break;
                    }

                    output.Play();
                    started = DateTime.UtcNow - TimeSpan.FromSeconds(runtime.PausedPosition);
                }

                var position = Math.Min(duration, (DateTime.UtcNow - started).TotalSeconds);
                if (output.PlaybackState == PlaybackState.Playing)
                {
                    runtime.PausedPosition = position;
                    reportProgress?.Invoke("playing", position);
                }

                if (runtime.EndOfStream)
                {
                    output.Stop();
                    break;
                }

                await Task.Delay(100, cancellationToken);
                if (output.PlaybackState == PlaybackState.Stopped)
                    break;
            }

            if (!cancellationToken.IsCancellationRequested)
            {
                if (runtime.OutputError is { } stoppedOutputError)
                    throw CreateOutputFailure(stoppedOutputError);

                if (!_devices.IsDeviceAvailable(deviceId))
                    throw new PlaybackException(
                        "DEVICE_UNAVAILABLE",
                        "Аудиоустройство отключено или недоступно. Подключите устройство и запустите сценарий повторно.");
            }

            if (!runtime.EndOfStream && !runtime.SkipRequested && !cancellationToken.IsCancellationRequested)
            {
                throw new PlaybackException(
                    "AUDIO_OUTPUT_STOPPED",
                    "Аудиовыход остановился до завершения файла. Проверьте аудиоустройство и сопоставление выхода.");
            }
        }
        finally
        {
            try { output.Stop(); }
            catch (Exception ex) { runtime.MarkOutputError(ex); }
            runtime.Detach();
        }
    }

    private void SetStepState(
        int stepNumber,
        string status,
        double position,
        double delayRemaining,
        double? durationSeconds = null)
    {
        lock (_sync)
        {
            // A terminal playback snapshot must never be moved back to an
            // active step state by a delayed update.
            if (_state.Status is "idle" or "stopped" or "error") return;
            if (_state.Steps.Count == 0) return;
            var steps = _state.Steps.ToList();
            var index = Math.Clamp(stepNumber - 1, 0, steps.Count - 1);
            var current = steps[index];
            steps[index] = current with
            {
                Status = status,
                PositionSeconds = position,
                DelayRemainingSeconds = delayRemaining,
                DurationSeconds = durationSeconds ?? current.DurationSeconds
            };

            var next = status is "playing" or "waiting" or "delaying"
                ? (stepNumber < steps.Count ? stepNumber + 1 : null)
                : FindNextPending(steps, stepNumber);

            _state = _state with
            {
                Status = status switch
                {
                    "waiting" or "delaying" => "waiting",
                    "playing" => "playing",
                    "paused" => "paused",
                    _ => _state.Status
                },
                CurrentStep = stepNumber,
                NextStep = next,
                Rooms = BuildRoomStates(steps),
                Steps = steps
            };
        }
    }

    private void NormalizeStoppedSteps()
    {
        lock (_sync)
        {
            // Only normalize a stopped run. Another run may have started while
            // this StopAsync caller was awaiting the previous worker.
            if (_state.Status != "stopped") return;

            var steps = _state.Steps
                .Select(step => step with
                {
                    Status = step.Status is "playing" or "paused" or "waiting" or "delaying"
                        ? "stopped"
                        : step.Status,
                    DelayRemainingSeconds = 0
                })
                .ToList();

            _state = _state with
            {
                NextStep = null,
                Rooms = [],
                Steps = steps
            };
        }
    }

    private static int? FindNextPending(List<PlaybackStepStateDto> steps, int current)
    {
        return steps
            .Select((step, index) => new { step, index })
            .Where(x => x.index + 1 > current && x.step.Status == "pending")
            .Select(x => (int?)(x.index + 1))
            .FirstOrDefault();
    }

    private IReadOnlyList<PlaybackRoomStateDto> BuildRoomStates(List<PlaybackStepStateDto> steps)
    {
        lock (_sync)
        {
            var active = _active;
            if (active is null) return [];

            var current = steps.FirstOrDefault(x => x.Step == _state.CurrentStep);
            if (current?.RoomId is not Guid roomId) return [];

            return [new PlaybackRoomStateDto(
                roomId,
                ToRoomStatus(current.Status),
                _state.ScenarioId,
                _state.ScenarioName,
                current.AudioFileId,
                current.AudioFileName,
                current.OutputId,
                current.Step,
                steps.Count,
                current.PositionSeconds,
                current.DurationSeconds,
                active.RoomVolume,
                active.AudioGainDb,
                current.Error)];
        }
    }

    private static string ToRoomStatus(string stepStatus)
    {
        return stepStatus switch
        {
            "playing" => "playing",
            "waiting" or "delaying" => "waiting",
            "paused" => "paused",
            "stopped" or "finished" => "stopped",
            "pending" => "idle",
            "error" => "error",
            _ => throw new InvalidOperationException($"Unknown playback step status: '{stepStatus}'.")
        };
    }

    private void SetState(string status, Scenario scenario, int step)
    {
        lock (_sync)
        {
            _state = _state with
            {
                Status = status,
                ScenarioId = scenario.Id,
                ScenarioName = scenario.Name,
                CurrentStep = step,
                NextStep = step < _state.TotalSteps ? step + 1 : null,
                Rooms = BuildRoomStates(_state.Steps.ToList())
            };
        }
    }

    private void SetStateTerminal(string status, Scenario scenario, string? error = null)
    {
        lock (_sync)
        {
            var steps = _state.Steps.ToList();
            for (var i = 0; i < steps.Count; i++)
            {
                var step = steps[i];

                if (status == "idle" && (step.Status is "pending" or "playing" or "waiting" or "delaying"))
                {
                    // Reaching the end of the run is a normal completion.
                    steps[i] = step with
                    {
                        Status = "finished",
                        DelayRemainingSeconds = 0
                    };
                }
                else if (status == "stopped" && (step.Status is "playing" or "paused" or "waiting" or "delaying"))
                {
                    // A stopped scenario must not leave an active/waiting step
                    // (or its countdown) in the terminal snapshot.
                    steps[i] = step with
                    {
                        Status = "stopped",
                        DelayRemainingSeconds = 0
                    };
                }
                else if (status == "error" && step.Step == _state.CurrentStep &&
                         (step.Status is "playing" or "paused" or "waiting" or "delaying"))
                {
                    steps[i] = step with
                    {
                        Status = "error",
                        DelayRemainingSeconds = 0,
                        Error = error
                    };
                }
            }

            _state = _state with
            {
                Status = status,
                ScenarioId = scenario.Id,
                ScenarioName = scenario.Name,
                FinishedAt = DateTime.UtcNow,
                CurrentStep = Math.Min(_state.CurrentStep, steps.Count),
                NextStep = null,
                Rooms = [],
                Steps = steps,
                Error = error
            };
        }
    }

    private static Exception CreateOutputFailure(Exception exception)
    {
        var message = GetFriendlyPlaybackError(exception);
        return new PlaybackException("AUDIO_OUTPUT_ERROR", message);
    }

    private static string GetFriendlyPlaybackError(Exception exception)
    {
        // AUDCLNT_E_DEVICE_INVALIDATED: the WASAPI endpoint was removed or
        // invalidated while the stream was active. Avoid leaking a raw HRESULT
        // to the operator; the stable code remains available in the log/API.
        const int deviceInvalidated = unchecked((int)0x88890004);
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current.HResult == deviceInvalidated ||
                current.Message.Contains("0x88890004", StringComparison.OrdinalIgnoreCase) ||
                current.Message.Contains("AUDCLNT_E_DEVICE_INVALIDATED", StringComparison.OrdinalIgnoreCase))
            {
                return "Аудиоустройство отключено во время воспроизведения. Подключите устройство и запустите сценарий повторно.";
            }
        }

        if (exception is PlaybackException playbackException)
            return playbackException.Message;

        if (exception is COMException || exception.InnerException is COMException)
            return "Ошибка аудиоустройства во время воспроизведения. Проверьте подключение устройства и сопоставление выхода.";

        return exception.Message;
    }

    private static string GetAudioPath(string storageFileName)
    {
        var appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appDataPath, "Audexa", "Audio", storageFileName);
    }

    private static string GetVideoPath(string storageFileName)
    {
        var appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appDataPath, "Audexa", "Video", storageFileName);
    }

    private static WaveStream OpenSource(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".wav" => new WaveFileReader(path),
            ".mp3" => new Mp3FileReader(path),
            _ => throw new PlaybackException("UNSUPPORTED_AUDIO", $"Unsupported audio format '{ext}'.")
        };
    }

    private static IWavePlayer CreateOutput(string deviceId, IReadOnlyCollection<int> targetChannels, out WaveFormat targetFormat)
    {
        var maxChannel = targetChannels.Max();

        if (deviceId.StartsWith("asio:", StringComparison.Ordinal))
        {
            var driverName = deviceId[5..];
            using var probe = new AsioOut(driverName);
            var channels = Math.Max(probe.DriverOutputChannelCount, maxChannel + 1);
            targetFormat = WaveFormat.CreateIeeeFloatWaveFormat(48000, channels);
            return new AsioOut(driverName);
        }

        if (deviceId.StartsWith("wasapi:render:", StringComparison.Ordinal))
        {
            var endpointId = deviceId["wasapi:render:".Length..];
            using var enumerator = new MMDeviceEnumerator();
            var endpoint = enumerator.GetDevice(endpointId);
            var mixFormat = endpoint.AudioClient.MixFormat;
            targetFormat = mixFormat;
            if (maxChannel >= mixFormat.Channels)
                throw new PlaybackException("OUTPUT_CHANNEL_OUT_OF_RANGE", $"Requested output channel {maxChannel + 1} is outside the endpoint's {mixFormat.Channels} channels.");
            return new WasapiOut(endpoint, AudioClientShareMode.Shared, true, 100);
        }

        if (deviceId.StartsWith("waveout:", StringComparison.Ordinal) &&
            int.TryParse(deviceId["waveout:".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var deviceNumber))
        {
            targetFormat = new WaveFormat(48000, 16, Math.Max(2, maxChannel + 1));
            return new WaveOutEvent { DeviceNumber = deviceNumber, DesiredLatency = 100 };
        }

        throw new PlaybackException("UNSUPPORTED_DEVICE", $"Unsupported device '{deviceId}'.");
    }

    private static int ParseOutputIndex(string outputId)
    {
        var marker = outputId.LastIndexOf(":out:", StringComparison.Ordinal);
        if (marker >= 0 && int.TryParse(outputId[(marker + 5)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var asioIndex))
            return asioIndex;

        var outputMarker = outputId.LastIndexOf(":output:", StringComparison.Ordinal);
        if (outputMarker >= 0 && int.TryParse(outputId[(outputMarker + 8)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
            return index;

        throw new PlaybackException("INVALID_OUTPUT", $"Cannot determine output channel from '{outputId}'.");
    }

    private sealed class VideoPlaybackRuntime(int stepNumber)
    {
        public int StepNumber { get; } = stepNumber;
        public bool SkipRequested { get; private set; }
        public void RequestSkip() => SkipRequested = true;
    }

    private sealed class PlaybackRuntime
    {
        private readonly object _sync = new();
        private RoutedWaveProvider? _provider;
        private IWavePlayer? _output;
        private Exception? _outputError;
        private int _translationAudioGainDb;

        public PlaybackRuntime(
            string deviceId,
            Guid roomId,
            Guid? audioFileId,
            int roomVolume,
            int audioGainDb,
            Guid? translationAudioFileId = null,
            int translationAudioGainDb = 0)
        {
            DeviceId = deviceId;
            RoomId = roomId;
            AudioFileId = audioFileId;
            TranslationAudioFileId = translationAudioFileId;
            RoomVolume = Math.Clamp(roomVolume, 0, 100);
            AudioGainDb = Math.Clamp(audioGainDb, -24, 24);
            _translationAudioGainDb = Math.Clamp(translationAudioGainDb, -24, 24);
        }

        public string DeviceId { get; }
        public Guid RoomId { get; }
        public Guid? AudioFileId { get; }
        public Guid? TranslationAudioFileId { get; }
        public Exception? OutputError { get { lock (_sync) return _outputError; } }
        public int RoomVolume { get; private set; }
        public int AudioGainDb { get; private set; }
        public bool SkipRequested { get; private set; }
        public bool PauseRequested { get; private set; }
        public bool EndOfStream { get; private set; }
        public double PausedPosition { get; set; }

        public void Attach(IWavePlayer output, RoutedWaveProvider? provider)
        {
            lock (_sync) { _output = output; _provider = provider; }
        }

        public void Detach()
        {
            lock (_sync) { _output = null; _provider = null; }
        }

        public void SetRoomVolume(int volume)
        {
            lock (_sync) RoomVolume = Math.Clamp(volume, 0, 100);
        }

        public void SetAudioGainDb(int gainDb)
        {
            lock (_sync) AudioGainDb = Math.Clamp(gainDb, -24, 24);
        }

        public void SetTranslationAudioGainDb(int gainDb)
        {
            lock (_sync) _translationAudioGainDb = Math.Clamp(gainDb, -24, 24);
        }

        public void RequestSkip()
        {
            lock (_sync)
            {
                SkipRequested = true;
                try { _output?.Stop(); }
                catch (Exception ex) { _outputError ??= ex; }
            }
        }

        public void Pause() { lock (_sync) PauseRequested = true; }
        public void Resume() { lock (_sync) PauseRequested = false; }
        public void MarkEndOfStream() { lock (_sync) EndOfStream = true; }
        public void MarkOutputError(Exception exception) { lock (_sync) _outputError ??= exception; }

        public void Stop()
        {
            lock (_sync)
            {
                SkipRequested = true;
                try { _output?.Stop(); }
                catch (Exception ex) { _outputError ??= ex; }
            }
        }

        public double GetMainGain()
        {
            lock (_sync)
                return Math.Clamp(RoomVolume / 100d, 0d, 1d) * Math.Pow(10d, AudioGainDb / 20d);
        }

        public double GetTranslationGain()
        {
            lock (_sync)
                return Math.Pow(10d, _translationAudioGainDb / 20d);
        }
    }

    private sealed record RoutedTrackSource(WaveStream Source, IReadOnlyCollection<int> Channels, double Gain);

    private sealed class MultiRoutedWaveProvider : IWaveProvider, IDisposable
    {
        private sealed class TrackReader
        {
            public TrackReader(RoutedTrackSource track, int sampleRate)
            {
                Channels = track.Channels;
                Gain = track.Gain;
                Resampler = track.Source.WaveFormat.SampleRate != sampleRate ||
                            track.Source.WaveFormat.Channels != 1 ||
                            track.Source.WaveFormat.BitsPerSample != 16
                    ? new MediaFoundationResampler(track.Source, new WaveFormat(sampleRate, 16, 1)) { ResamplerQuality = 60 }
                    : null;
                Input = (IWaveProvider?)Resampler ?? track.Source;
            }

            public IReadOnlyCollection<int> Channels { get; }
            public double Gain { get; }
            public MediaFoundationResampler? Resampler { get; }
            public IWaveProvider Input { get; }
            public bool Ended;

            public int ReadFrames(byte[] buffer, int requestedFrames)
            {
                if (Ended) return 0;
                var requestedBytes = requestedFrames * 2;
                var totalBytes = 0;
                while (totalBytes < requestedBytes)
                {
                    var read = Input.Read(buffer, totalBytes, requestedBytes - totalBytes);
                    if (read <= 0)
                    {
                        Ended = true;
                        break;
                    }
                    totalBytes += read;
                }
                return totalBytes / 2;
            }
        }

        private readonly WaveFormat _target;
        private readonly TrackReader[] _tracks;
        private readonly PlaybackRuntime _runtime;

        public MultiRoutedWaveProvider(IReadOnlyList<RoutedTrackSource> tracks, WaveFormat target, PlaybackRuntime runtime)
        {
            if (!AudioSampleFormat.IsSupported(target))
                throw new PlaybackException("UNSUPPORTED_OUTPUT_FORMAT", $"The endpoint format '{target}' is not supported.");
            _target = target;
            _runtime = runtime;
            _tracks = tracks.Select(x => new TrackReader(x, target.SampleRate)).ToArray();
            if (_tracks.SelectMany(x => x.Channels).Any(x => x < 0 || x >= target.Channels))
                throw new PlaybackException("OUTPUT_CHANNEL_OUT_OF_RANGE", $"A requested output channel is outside the endpoint's {target.Channels} channels.");
        }

        public WaveFormat WaveFormat => _target;

        public int Read(byte[] buffer, int offset, int count)
        {
            var frameCount = count / _target.BlockAlign;
            if (frameCount <= 0) return 0;
            var bytesPerSample = AudioSampleFormat.BytesPerSample(_target);
            var maxFrames = 0;
            var buffers = new byte[_tracks.Length][];
            var readFrames = new int[_tracks.Length];

            for (var i = 0; i < _tracks.Length; i++)
            {
                var track = _tracks[i];
                if (track.Ended) continue;
                buffers[i] = new byte[frameCount * 2];
                readFrames[i] = track.ReadFrames(buffers[i], frameCount);
                maxFrames = Math.Max(maxFrames, readFrames[i]);
            }

            if (maxFrames == 0)
            {
                if (_tracks.All(x => x.Ended)) _runtime.MarkEndOfStream();
                return 0;
            }

            var bytesToWrite = maxFrames * _target.BlockAlign;
            Array.Clear(buffer, offset, bytesToWrite);
            for (var i = 0; i < _tracks.Length; i++)
            {
                var track = _tracks[i];
                var source = buffers[i];
                for (var frame = 0; frame < readFrames[i]; frame++)
                {
                    var sample = BitConverter.ToInt16(source, frame * 2) / 32768f * (float)track.Gain;
                    foreach (var channel in track.Channels)
                    {
                        var sampleOffset = offset + frame * _target.BlockAlign + channel * bytesPerSample;
                        AudioSampleFormat.WriteSample(buffer.AsSpan(sampleOffset, bytesPerSample), _target, sample);
                    }
                }
            }
            return bytesToWrite;
        }

        public void Dispose()
        {
            foreach (var track in _tracks) track.Resampler?.Dispose();
        }
    }

    private sealed class RoutedWaveProvider : IWaveProvider, IDisposable
    {
        private readonly WaveStream _mainSource;
        private readonly WaveStream? _translationSource;
        private readonly WaveFormat _target;
        private readonly int[] _mainChannels;
        private readonly int[] _translationChannels;
        private readonly PlaybackRuntime _runtime;
        private readonly MediaFoundationResampler? _mainResampler;
        private readonly MediaFoundationResampler? _translationResampler;
        private readonly IWaveProvider _mainInput;
        private readonly IWaveProvider? _translationInput;
        private bool _mainEnded;
        private bool _translationEnded;

        public RoutedWaveProvider(
            WaveStream mainSource,
            WaveFormat target,
            IReadOnlyCollection<int> mainChannels,
            PlaybackRuntime runtime,
            WaveStream? translationSource = null,
            IReadOnlyCollection<int>? translationChannels = null)
        {
            _mainSource = mainSource;
            _translationSource = translationSource;
            _target = target;
            _mainChannels = mainChannels.Distinct().ToArray();
            _translationChannels = (translationChannels ?? Array.Empty<int>()).Distinct().ToArray();

            if (_mainChannels.Concat(_translationChannels)
                .Any(channel => channel < 0 || channel >= target.Channels))
            {
                throw new PlaybackException(
                    "OUTPUT_CHANNEL_OUT_OF_RANGE",
                    $"A requested output channel is outside the endpoint's {target.Channels} channels.");
            }

            if (!AudioSampleFormat.IsSupported(target))
                throw new PlaybackException(
                    "UNSUPPORTED_OUTPUT_FORMAT",
                    $"The endpoint format '{target}' is not supported by the audio router.");

            _runtime = runtime;

            _mainInput = CreateMonoInput(mainSource, target.SampleRate, out var mainResampler);
            _mainResampler = mainResampler;
            if (translationSource is not null)
            {
                _translationInput = CreateMonoInput(translationSource, target.SampleRate, out var translationResampler);
                _translationResampler = translationResampler;
            }
        }

        private static IWaveProvider CreateMonoInput(
            WaveStream source,
            int sampleRate,
            out MediaFoundationResampler? resampler)
        {
            if (source.WaveFormat.SampleRate != sampleRate ||
                source.WaveFormat.Channels != 1 ||
                source.WaveFormat.BitsPerSample != 16)
            {
                resampler = new MediaFoundationResampler(source, new WaveFormat(sampleRate, 16, 1))
                {
                    ResamplerQuality = 60
                };
                return resampler;
            }

            resampler = null;
            return source;
        }

        public WaveFormat WaveFormat => _target;

        public int Read(byte[] buffer, int offset, int count)
        {
            var bytesPerFrame = _target.BlockAlign;
            var requestedFrames = count / bytesPerFrame;
            if (requestedFrames <= 0) return 0;

            var mainBuffer = new byte[requestedFrames * 2];
            var mainRead = _mainEnded ? 0 : _mainInput.Read(mainBuffer, 0, mainBuffer.Length);
            var mainFrames = mainRead / 2;
            if (mainFrames == 0) _mainEnded = true;

            var translationBuffer = new byte[requestedFrames * 2];
            var translationRead = 0;
            var translationFrames = 0;
            if (_translationInput is not null && !_translationEnded)
            {
                translationRead = _translationInput.Read(translationBuffer, 0, translationBuffer.Length);
                translationFrames = translationRead / 2;
                if (translationFrames == 0) _translationEnded = true;
            }
            else if (_translationInput is null)
            {
                _translationEnded = true;
            }

            var framesToWrite = Math.Max(mainFrames, translationFrames);
            if (framesToWrite == 0)
            {
                if (_mainEnded && _translationEnded)
                    _runtime.MarkEndOfStream();
                return 0;
            }

            var bytesToWrite = framesToWrite * bytesPerFrame;
            Array.Clear(buffer, offset, bytesToWrite);
            var mainGain = (float)_runtime.GetMainGain();
            var translationGain = (float)_runtime.GetTranslationGain();

            for (var frame = 0; frame < framesToWrite; frame++)
            {
                if (frame < mainFrames)
                {
                    var sample = BitConverter.ToInt16(mainBuffer, frame * 2) / 32768f * mainGain;
                    WriteSample(buffer, offset, frame, _mainChannels, sample);
                }

                if (frame < translationFrames)
                {
                    var sample = BitConverter.ToInt16(translationBuffer, frame * 2) / 32768f * translationGain;
                    WriteSample(buffer, offset, frame, _translationChannels, sample);
                }
            }

            return bytesToWrite;
        }

        private void WriteSample(byte[] buffer, int offset, int frame, IReadOnlyList<int> channels, float sample)
        {
            var bytesPerSample = AudioSampleFormat.BytesPerSample(_target);
            foreach (var channel in channels)
            {
                var sampleOffset = offset + frame * _target.BlockAlign + channel * bytesPerSample;
                AudioSampleFormat.WriteSample(
                    buffer.AsSpan(sampleOffset, bytesPerSample),
                    _target,
                    sample);
            }
        }

        public void Dispose()
        {
            _mainResampler?.Dispose();
            _translationResampler?.Dispose();
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            foreach (var session in _sessions.Values)
            {
                try { session.Cts.Cancel(); }
                catch (ObjectDisposedException) { }
            }
        }
    }
}

public sealed class PlaybackException : Exception
{
    public PlaybackException(string code, string message) : base(message) => Code = code;
    public string Code { get; }
}
