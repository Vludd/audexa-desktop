import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";

import { scenariosApi } from "@/api/scenarios";
import { audioSettingsApi } from "@/api/audioSettings";
import {
  playbackApi,
  type PlaybackSession,
  type PlaybackState,
} from "@/api/playback";
import type { AudioFile, Room, Scenario, ScenarioStep } from "@/types";
import type { VideoFile } from "@/api/video";
import type { MediaHost } from "@/api/mediaHosts";
import { t } from "@/i18n";
import { toast } from "@/lib/toast";

const SCENARIOS_QUERY_KEY = ["scenarios"] as const;
const AUDIO_SETTINGS_QUERY_KEY = ["audio-settings"] as const;

export interface ScenarioUpdate {
  name?: string;
  description?: string;
  status?: Scenario["status"];
  playMode?: Scenario["playMode"];
  repeat?: Scenario["repeat"];
  stopPrevious?: boolean;
}

export type ScenarioSaveStatus =
  | "scheduled"
  | "saving"
  | "saved"
  | "error"
  | "unsaved";

export interface ScenarioValidation {
  valid: boolean;
  errors: string[];
  warnings: string[];
}

interface ScenarioData {
  rooms: Room[];
  audioFiles: AudioFile[];
  videoFiles: VideoFile[];
  mediaHosts: MediaHost[];
}

const ACTIVE_PLAYBACK_STATUSES = new Set(["playing", "paused", "waiting"]);
const PLAYBACK_START_TIMEOUT_MS = 15_000;
const PLAYBACK_POLL_INTERVAL_MS = 200;

async function waitForScenarioActivation(
  scenarioId: string,
  initialState: PlaybackState,
  queryClient: ReturnType<typeof useQueryClient>,
): Promise<void> {
  const startedAt = Date.now();
  let state = initialState;

  while (Date.now() - startedAt < PLAYBACK_START_TIMEOUT_MS) {
    if (state.scenarioId === scenarioId) {
      if (state.status === "error") {
        throw new Error(state.error || t("scenarios.errors.playbackFailed"));
      }
      if (ACTIVE_PLAYBACK_STATUSES.has(state.status)) return;
    }

    const sessions: PlaybackSession[] = await playbackApi.getSessions();
    queryClient.setQueryData<PlaybackSession[]>(
      ["playback-sessions"],
      sessions,
    );
    const matchingSession = sessions.find(
      (session) => session.state.scenarioId === scenarioId,
    );

    if (matchingSession) {
      state = matchingSession.state;
      queryClient.setQueryData<PlaybackState>(["playback"], state);
      if (state.status === "error") {
        throw new Error(state.error || t("scenarios.errors.playbackFailed"));
      }
      if (ACTIVE_PLAYBACK_STATUSES.has(state.status)) return;
    } else {
      state = await playbackApi.getState();
      queryClient.setQueryData<PlaybackState>(["playback"], state);
      if (state.scenarioId === scenarioId) {
        if (state.status === "error") {
          throw new Error(state.error || t("scenarios.errors.playbackFailed"));
        }
        if (ACTIVE_PLAYBACK_STATUSES.has(state.status)) return;
      }
    }

    await new Promise<void>((resolve) =>
      setTimeout(resolve, PLAYBACK_POLL_INTERVAL_MS),
    );
  }

  throw new Error(t("scenarios.errors.activationTimeout"));
}

export function useScenarios({
  rooms,
  audioFiles,
  videoFiles,
  mediaHosts,
}: ScenarioData) {
  const queryClient = useQueryClient();
  const saveTimers = useRef<Record<string, ReturnType<typeof setTimeout>>>({});
  const saveChains = useRef<Record<string, Promise<void>>>({});
  const latestScenarios = useRef<Scenario[]>([]);
  const [saveStatuses, setSaveStatuses] = useState<
    Record<string, ScenarioSaveStatus>
  >({});

  const audioSettingsQuery = useQuery({
    queryKey: AUDIO_SETTINGS_QUERY_KEY,
    queryFn: audioSettingsApi.get,
    staleTime: 30_000,
    retry: 1,
  });

  const roomIdsWithoutOutputs = useMemo(() => {
    if (!audioSettingsQuery.data) return new Set<string>();
    const mappedRoomIds = new Set(
      audioSettingsQuery.data.mappings
        .filter((mapping) => Boolean(mapping.outputId))
        .map((mapping) => mapping.roomId),
    );
    return new Set(
      rooms
        .filter((room) => !mappedRoomIds.has(room.id))
        .map((room) => room.id),
    );
  }, [audioSettingsQuery.data, rooms]);

  const context = useMemo(
    () => ({ rooms, audioFiles, videoFiles, mediaHosts }),
    [audioFiles, mediaHosts, rooms, videoFiles],
  );
  const contextKey = JSON.stringify({
    rooms: rooms.map(({ id, name }) => [id, name]),
    audioFiles: audioFiles.map(({ id, filename, duration }) => [
      id,
      filename,
      duration,
    ]),
    videoFiles: videoFiles.map(({ id, name, durationMs }) => [
      id,
      name,
      durationMs,
    ]),
    mediaHosts: mediaHosts.map(({ id, name, status, displays }) => [
      id,
      name,
      status,
      displays.map(({ displayKey }) => displayKey),
    ]),
  });
  const queryKey = useMemo(
    () => [...SCENARIOS_QUERY_KEY, contextKey] as const,
    [contextKey],
  );

  const {
    data: scenarios = [],
    isLoading,
    error,
    refetch,
  } = useQuery({
    queryKey,
    queryFn: () => scenariosApi.getAll(context),
  });

  useEffect(() => {
    latestScenarios.current = scenarios;
  }, [scenarios]);

  useEffect(() => {
    const timers = saveTimers.current;
    return () => {
      Object.values(timers).forEach(clearTimeout);
    };
  }, []);

  const updateCache = useCallback(
    (updater: (current: Scenario[]) => Scenario[]) => {
      queryClient.setQueryData<Scenario[]>(queryKey, (current = []) => {
        const next = updater(current);
        latestScenarios.current = next;
        return next;
      });
    },
    [queryClient, queryKey],
  );

  const saveMutation = useMutation({
    mutationFn: (scenario: Scenario) => {
      if (
        !canPersistScenario(scenario, rooms, audioFiles, videoFiles, mediaHosts)
      ) {
        throw new Error(t("scenarios.errors.invalidConfiguration"));
      }
      return scenariosApi.update(scenario, context);
    },
    onSuccess: (updated, submitted) => {
      const latestBeforeUpdate = latestScenarios.current.find(
        (item) => item.id === submitted.id,
      );
      const submittedIsCurrent = latestBeforeUpdate === submitted;

      updateCache((current) =>
        current.map((item) =>
          item.id === updated.id && item === submitted ? updated : item,
        ),
      );

      if (saveTimers.current[submitted.id]) {
        setSaveStatuses((current) => ({
          ...current,
          [submitted.id]: "scheduled",
        }));
      } else if (submittedIsCurrent) {
        setSaveStatuses((current) => ({ ...current, [submitted.id]: "saved" }));
      } else if (latestBeforeUpdate) {
        setSaveStatuses((current) => ({
          ...current,
          [submitted.id]: "unsaved",
        }));
      }
    },
    onError: (error, submitted) => {
      const latest = latestScenarios.current.find(
        (item) => item.id === submitted.id,
      );
      if (saveTimers.current[submitted.id]) {
        setSaveStatuses((current) => ({
          ...current,
          [submitted.id]: "scheduled",
        }));
        return;
      }

      if (latest !== submitted) {
        if (latest) {
          setSaveStatuses((current) => ({
            ...current,
            [submitted.id]: "unsaved",
          }));
        }
        return;
      }

      setSaveStatuses((current) => ({ ...current, [submitted.id]: "error" }));
      toast.error(t("scenarios.errors.saveFailed"), {
        description: error instanceof Error ? error.message : String(error),
      });
    },
  });

  const scheduleSave = useCallback(
    (scenario: Scenario) => {
      const id = scenario.id;
      if (
        !canPersistScenario(scenario, rooms, audioFiles, videoFiles, mediaHosts)
      ) {
        const existing = saveTimers.current[id];
        if (existing) clearTimeout(existing);
        delete saveTimers.current[id];
        setSaveStatuses((current) => ({ ...current, [id]: "unsaved" }));
        return;
      }

      setSaveStatuses((current) => ({ ...current, [id]: "scheduled" }));
      const existing = saveTimers.current[id];
      if (existing) clearTimeout(existing);

      saveTimers.current[id] = setTimeout(() => {
        delete saveTimers.current[id];
        const previousSave = saveChains.current[id] ?? Promise.resolve();
        const nextSave = previousSave
          .catch(() => undefined)
          .then(async () => {
            const latest = latestScenarios.current.find(
              (item) => item.id === id,
            );
            if (
              !latest ||
              !canPersistScenario(
                latest,
                rooms,
                audioFiles,
                videoFiles,
                mediaHosts,
              )
            ) {
              setSaveStatuses((current) => ({ ...current, [id]: "unsaved" }));
              return;
            }
            setSaveStatuses((current) => ({ ...current, [id]: "saving" }));
            await saveMutation.mutateAsync(latest);
          });

        saveChains.current[id] = nextSave;
        void nextSave
          .finally(() => {
            if (saveChains.current[id] === nextSave) {
              delete saveChains.current[id];
            }
          })
          .catch(() => undefined);
      }, 450);
    },
    [audioFiles, mediaHosts, rooms, saveMutation, videoFiles],
  );

  const updateLocalScenario = useCallback(
    (id: string, patch: ScenarioUpdate) => {
      updateCache((current) =>
        current.map((scenario) =>
          scenario.id === id ? { ...scenario, ...patch } : scenario,
        ),
      );

      const updated = latestScenarios.current.find((item) => item.id === id);
      if (updated) scheduleSave(updated);
    },
    [scheduleSave, updateCache],
  );

  const createMutation = useMutation({
    mutationFn: (scenario: Scenario) => scenariosApi.create(scenario, context),
    onMutate: async () => {
      await queryClient.cancelQueries({ queryKey });
    },
    onSuccess: (created) => {
      updateCache((current) => [...current, created]);
      setSaveStatuses((current) => ({ ...current, [created.id]: "saved" }));
    },
    onError: (error) => {
      toast.error(t("scenarios.errors.createFailed"), {
        description: error instanceof Error ? error.message : String(error),
      });
    },
  });

  const createScenario = useCallback(
    async (patch: ScenarioUpdate = {}): Promise<string> => {
      const draft: Scenario = {
        id: "",
        name: t("scenarios.notifications.newName"),
        description: "",
        steps: [],
        status: "inactive",
        playMode: "sequential",
        repeat: "once",
        stopPrevious: true,
        ...patch,
      };

      const created = await createMutation.mutateAsync(draft);
      return created.id;
    },
    [createMutation],
  );

  const updateScenario = useCallback(
    (id: string, patch: ScenarioUpdate) => {
      updateLocalScenario(id, patch);
    },
    [updateLocalScenario],
  );

  const retrySaveScenario = useCallback(
    (id: string) => {
      const latest = latestScenarios.current.find((item) => item.id === id);
      if (!latest) return;
      scheduleSave(latest);
    },
    [scheduleSave],
  );

  const deleteMutation = useMutation({
    mutationFn: (id: string) => scenariosApi.delete(id),
    onSuccess: (_, id) => {
      const timer = saveTimers.current[id];
      if (timer) clearTimeout(timer);
      delete saveTimers.current[id];
      setSaveStatuses((current) => {
        const next = { ...current };
        delete next[id];
        return next;
      });
      updateCache((current) =>
        current.filter((scenario) => scenario.id !== id),
      );
    },
    onError: (error) => {
      toast.error(t("scenarios.errors.deleteFailed"), {
        description: error instanceof Error ? error.message : String(error),
      });
    },
  });

  const deleteScenario = useCallback(
    async (id: string) => {
      await deleteMutation.mutateAsync(id);
    },
    [deleteMutation],
  );

  const duplicateScenario = useCallback(
    async (id: string): Promise<string> => {
      const source = latestScenarios.current.find((item) => item.id === id);
      if (!source) throw new Error(t("scenarios.errors.notFound"));

      const copy: Scenario = {
        ...structuredClone(source),
        id: "",
        name: `${source.name} ${t("scenarios.notifications.copySuffix")}`,
        status: "inactive",
        steps: source.steps.map((step) => ({ ...step, id: "" })),
      };

      const created = await createMutation.mutateAsync(copy);
      return created.id;
    },
    [createMutation],
  );

  const addStep = useCallback(
    (scenarioId: string, step?: Partial<ScenarioStep>) => {
      updateCache((current) =>
        current.map((scenario) => {
          if (scenario.id !== scenarioId) return scenario;

          const newStep: ScenarioStep = {
            id: crypto.randomUUID(),
            kind: step?.kind ?? "audio",
            apiOperationId: step?.apiOperationId ?? null,
            apiParametersJson: step?.apiParametersJson ?? "{}",
            roomId: step?.roomId ?? "",
            roomName: step?.roomName ?? "",
            audioFileId: step?.audioFileId ?? null,
            file: step?.file ?? "",
            delay: step?.delay ?? 0,
            duration: step?.duration ?? 0,
            translationAudioFileId: step?.translationAudioFileId ?? null,
            translationFile: step?.translationFile ?? "",
            translationDuration: step?.translationDuration ?? 0,
            primaryLanguage: step?.primaryLanguage ?? null,
            audioTracks: step?.audioTracks ?? [],
            videoFileId: step?.videoFileId ?? null,
            videoName: step?.videoName ?? "",
            mediaHostId: step?.mediaHostId ?? null,
            mediaHostName: step?.mediaHostName ?? "",
            displayKey: step?.displayKey ?? null,
            videoAudioMode: step?.videoAudioMode ?? null,
          };

          return { ...scenario, steps: [...scenario.steps, newStep] };
        }),
      );

      const updated = latestScenarios.current.find(
        (item) => item.id === scenarioId,
      );
      if (updated) scheduleSave(updated);
    },
    [scheduleSave, updateCache],
  );

  const updateStep = useCallback(
    (scenarioId: string, stepId: string, patch: Partial<ScenarioStep>) => {
      updateCache((current) =>
        current.map((scenario) =>
          scenario.id === scenarioId
            ? {
                ...scenario,
                steps: scenario.steps.map((step) =>
                  step.id === stepId ? { ...step, ...patch } : step,
                ),
              }
            : scenario,
        ),
      );

      const updated = latestScenarios.current.find(
        (item) => item.id === scenarioId,
      );
      if (updated) scheduleSave(updated);
    },
    [scheduleSave, updateCache],
  );

  const removeStep = useCallback(
    (scenarioId: string, stepId: string) => {
      updateCache((current) =>
        current.map((scenario) =>
          scenario.id === scenarioId
            ? {
                ...scenario,
                steps: scenario.steps.filter((step) => step.id !== stepId),
              }
            : scenario,
        ),
      );

      const updated = latestScenarios.current.find(
        (item) => item.id === scenarioId,
      );
      if (updated) scheduleSave(updated);
    },
    [scheduleSave, updateCache],
  );

  const moveStep = useCallback(
    (scenarioId: string, fromIndex: number, toIndex: number) => {
      updateCache((current) =>
        current.map((scenario) => {
          if (scenario.id !== scenarioId) return scenario;
          if (
            fromIndex < 0 ||
            toIndex < 0 ||
            fromIndex >= scenario.steps.length ||
            toIndex >= scenario.steps.length
          ) {
            return scenario;
          }

          const steps = [...scenario.steps];
          const [moved] = steps.splice(fromIndex, 1);
          steps.splice(toIndex, 0, moved);
          return { ...scenario, steps };
        }),
      );

      const updated = latestScenarios.current.find(
        (item) => item.id === scenarioId,
      );
      if (updated) scheduleSave(updated);
    },
    [scheduleSave, updateCache],
  );

  const runScenario = useCallback(
    async (id: string, isTestRun: boolean): Promise<void> => {
      try {
        const pendingTimer = saveTimers.current[id];

        if (pendingTimer) {
          clearTimeout(pendingTimer);
          delete saveTimers.current[id];
        }

        await saveChains.current[id]?.catch(() => undefined);

        const latest = latestScenarios.current.find((item) => item.id === id);

        if (!latest) {
          throw new Error(t("scenarios.errors.notFound"));
        }

        if (
          !canPersistScenario(latest, rooms, audioFiles, videoFiles, mediaHosts)
        ) {
          throw new Error(t("scenarios.errors.invalidConfiguration"));
        }

        setSaveStatuses((current) => ({ ...current, [id]: "saving" }));

        await saveMutation.mutateAsync(latest);

        const validation = await scenariosApi.validate(id);

        if (!validation.valid) {
          throw new Error(
            validation.errors.join("\n") ||
              t("scenarios.errors.validationFailed"),
          );
        }

        const startState = await playbackApi.startScenario(id);

        queryClient.setQueryData<PlaybackState>(["playback"], startState);

        await waitForScenarioActivation(id, startState, queryClient);

        if (isTestRun) {
          toast.info(t("scenarios.notifications.testRunStarted"));
        }
      } catch (error) {
        if (isTestRun) {
          toast.error(t("scenarios.errors.testRunFailed"), {
            description: error instanceof Error ? error.message : String(error),
          });

          return;
        }

        throw error;
      }
    },
    [audioFiles, mediaHosts, rooms, queryClient, saveMutation, videoFiles],
  );

  const playScenario = useCallback(
    async (id: string): Promise<void> => {
      await runScenario(id, false);
    },
    [runScenario],
  );

  const stopScenario = useCallback(async (scenarioId: string) => {
    try {
      const sessions = await playbackApi.getSessions();
      const matching = sessions.filter(
        (session) =>
          session.state.scenarioId === scenarioId &&
          ["starting", "playing", "paused", "waiting"].includes(
            session.state.status,
          ),
      );
      await Promise.all(
        matching.map((session) => playbackApi.stopSession(session.sessionId)),
      );
    } catch (error) {
      toast.error(t("scenarios.errors.stopFailed"), {
        description: error instanceof Error ? error.message : String(error),
      });
    }
  }, []);

  const validateScenario = useCallback(
    (scenario: Scenario): ScenarioValidation => {
      const errors: string[] = [];
      const warnings: string[] = [];

      if (!scenario.name.trim())
        errors.push(t("scenarios.validation.nameRequired"));
      if (scenario.steps.length === 0)
        errors.push(t("scenarios.validation.stepRequired"));

      scenario.steps.forEach((step, index) => {
        const number = index + 1;
        const hasAudio = Boolean(step.audioFileId);
        const hasVideo = Boolean(step.videoFileId);
        const isApiStep = step.kind === "api";
        const isVideoStep = step.kind === "video";

        if (isApiStep) {
          if (!step.apiOperationId)
            errors.push(`Шаг ${number}: выберите API-операцию.`);
          try {
            const parameters = JSON.parse(step.apiParametersJson || "{}");
            if (
              !parameters ||
              Array.isArray(parameters) ||
              typeof parameters !== "object"
            )
              throw new Error("JSON object expected");
          } catch {
            errors.push(
              `Шаг ${number}: параметры API должны быть корректным JSON-объектом.`,
            );
          }
          if (step.delay < 0)
            errors.push(t("scenarios.validation.delayNonnegative", { number }));
          return;
        }

        if (step.kind === "audio" && !hasAudio) {
          errors.push(
            `Шаг ${number}: ${t("scenarios.steps.audioUnavailableStep")}`,
          );
        }
        if (step.kind === "audio" && hasVideo) {
          errors.push(
            `Шаг ${number}: ${t("scenarios.steps.audioCannotContainVideo")}`,
          );
        }

        // Audio configuration is optional for Video steps, but if present it must be valid.
        if (hasAudio) {
          if (!step.roomId || !rooms.some((room) => room.id === step.roomId)) {
            errors.push(
              `Шаг ${number}: ${t("scenarios.steps.roomUnavailableStep")}`,
            );
          } else if (roomIdsWithoutOutputs.has(step.roomId)) {
            errors.push(
              `Шаг ${number}: ${t("scenarios.steps.roomOutputUnavailable")}`,
            );
          }
          if (!audioFiles.some((file) => file.id === step.audioFileId)) {
            errors.push(
              `Шаг ${number}: ${t("scenarios.steps.audioUnavailableStep")}`,
            );
          }
          if (
            step.translationAudioFileId &&
            !audioFiles.some((file) => file.id === step.translationAudioFileId)
          ) {
            errors.push(
              `Шаг ${number}: ${t("scenarios.steps.translationFileUnavailable")}`,
            );
          }
        }

        if (step.primaryLanguage !== null || step.audioTracks.length > 0) {
          const languages = new Set(
            step.audioTracks.map((track) => track.languageCode),
          );
          if (
            !step.primaryLanguage ||
            !["ru", "kk", "en"].every((language) =>
              languages.has(language as "ru" | "kk" | "en"),
            )
          ) {
            errors.push(
              `Шаг ${number}: необходимо назначить аудиофайлы для RU, KZ и EN и выбрать основной язык.`,
            );
          }
          if (
            !step.audioTracks.some(
              (track) =>
                track.languageCode === step.primaryLanguage &&
                track.audioFileId === step.audioFileId,
            )
          ) {
            errors.push(
              `Шаг ${number}: основной аудиофайл должен соответствовать выбранному основному языку.`,
            );
          }
          if (
            step.audioTracks.some(
              (track) =>
                !audioFiles.some((file) => file.id === track.audioFileId),
            )
          ) {
            errors.push(
              `Шаг ${number}: один или несколько языковых аудиофайлов недоступны.`,
            );
          }
          if (
            new Set(step.audioTracks.map((track) => track.audioFileId)).size !==
            step.audioTracks.length
          ) {
            errors.push(
              `Шаг ${number}: для каждого языка нужен отдельный аудиофайл.`,
            );
          }
          for (const track of step.audioTracks.filter(
            (item) => item.languageCode !== step.primaryLanguage,
          )) {
            const route = audioSettingsQuery.data?.translationRoutes?.find(
              (item) => item.languageCode === track.languageCode,
            );
            // An explicitly disabled translation route means that language is intentionally omitted.
            if (route?.isEnabled && !route.outputId) {
              errors.push(
                `Шаг ${number}: для включённого передатчика ${track.languageCode.toUpperCase()} не выбран ASIO-выход.`,
              );
            } else if (
              route?.isEnabled &&
              route.outputId &&
              audioSettingsQuery.data?.mappings.some(
                (mapping) => mapping.outputId === route.outputId,
              )
            ) {
              errors.push(
                `Шаг ${number}: выход ${route.outputId} одновременно назначен комнате и передатчику.`,
              );
            }
          }
        }

        if (isVideoStep) {
          const video = videoFiles.find((file) => file.id === step.videoFileId);
          const host = mediaHosts.find((item) => item.id === step.mediaHostId);
          if (!step.videoFileId)
            errors.push(`Шаг ${number}: ${t("scenarios.steps.videoRequired")}`);
          else if (!video)
            errors.push(
              `Шаг ${number}: ${t("scenarios.steps.videoUnavailable")}`,
            );
          if (!host)
            errors.push(`Шаг ${number}: ${t("scenarios.steps.hostRequired")}`);
          else {
            if (host.status.toLowerCase() !== "online")
              errors.push(
                `Шаг ${number}: ${t("scenarios.steps.hostOffline", { name: host.name })}`,
              );
            if (
              !step.displayKey ||
              !host.displays.some(
                (display) => display.displayKey === step.displayKey,
              )
            ) {
              errors.push(
                `Шаг ${number}: ${t("scenarios.steps.displayRequired")}`,
              );
            }
          }

          if (hasAudio && step.videoAudioMode !== "Muted") {
            errors.push(
              `Шаг ${number}: ${t("scenarios.steps.videoMustBeMutedWithSeparateAudio")}`,
            );
          }
          if (
            !["Muted", "HostOutput", "RoomOutput"].includes(
              step.videoAudioMode ?? "Muted",
            )
          ) {
            errors.push(`Шаг ${number}: неизвестный режим аудио видео.`);
          }
          if (step.videoAudioMode === "RoomOutput") {
            if (
              !step.roomId ||
              !rooms.some((room) => room.id === step.roomId)
            ) {
              errors.push(
                `Шаг ${number}: ${t("scenarios.steps.roomRequiredVideo")}`,
              );
            } else if (roomIdsWithoutOutputs.has(step.roomId)) {
              errors.push(
                `Шаг ${number}: ${t("scenarios.steps.roomOutputUnavailable")}`,
              );
            }
          }
          if (video?.durationMs == null || video.durationMs <= 0) {
            warnings.push(
              `Шаг ${number}: ${t("scenarios.steps.videoDurationUnknown")}`,
            );
          }
        }

        if (step.delay < 0)
          errors.push(t("scenarios.validation.delayNonnegative", { number }));
        if (step.duration <= 0 && hasAudio)
          warnings.push(t("scenarios.validation.durationRequired", { number }));
      });

      const requiresAudioEngine = scenario.steps.some(
        (step) =>
          Boolean(step.audioFileId) ||
          (Boolean(step.videoFileId) && step.videoAudioMode === "RoomOutput"),
      );
      if (requiresAudioEngine && !audioSettingsQuery.data) {
        errors.push(t("scenarios.validation.outputMappingUnavailable"));
      }

      return { valid: errors.length === 0, errors, warnings };
    },
    [
      audioSettingsQuery.data,
      audioFiles,
      mediaHosts,
      roomIdsWithoutOutputs,
      rooms,
      videoFiles,
    ],
  );

  return {
    scenarios,
    isLoading,
    error,
    refetch,
    saveStatuses,
    retrySaveScenario,
    playScenario,
    stopScenario,
    createScenario,
    updateScenario,
    deleteScenario,
    duplicateScenario,
    addStep,
    updateStep,
    removeStep,
    moveStep,
    validateScenario,
    roomIdsWithoutOutputs,
    audioSettingsLoading: audioSettingsQuery.isLoading,
  };
}

function canPersistScenario(
  scenario: Scenario,
  rooms: Room[],
  audioFiles: AudioFile[],
  videoFiles: VideoFile[],
  mediaHosts: MediaHost[],
): boolean {
  if (!scenario.name.trim()) return false;
  if (scenario.status === "active" && scenario.steps.length === 0) return false;

  const isValidAudioConfiguration = (step: ScenarioStep): boolean => {
    if (
      !step.audioFileId ||
      !audioFiles.some((file) => file.id === step.audioFileId)
    )
      return false;
    if (!step.roomId || !rooms.some((room) => room.id === step.roomId))
      return false;

    const validTracks =
      (step.primaryLanguage === null && step.audioTracks.length === 0) ||
      (Boolean(step.primaryLanguage) &&
        ["ru", "kk", "en"].every((language) =>
          step.audioTracks.some((track) => track.languageCode === language),
        ) &&
        step.audioTracks.every((track) =>
          audioFiles.some((file) => file.id === track.audioFileId),
        ) &&
        new Set(step.audioTracks.map((track) => track.audioFileId)).size ===
          step.audioTracks.length &&
        step.audioTracks.some(
          (track) =>
            track.languageCode === step.primaryLanguage &&
            track.audioFileId === step.audioFileId,
        ));

    return (
      validTracks &&
      (step.translationAudioFileId === null ||
        audioFiles.some((file) => file.id === step.translationAudioFileId))
    );
  };

  return scenario.steps.every((step) => {
    if (!Number.isFinite(step.delay) || step.delay < 0) return false;

    if (step.kind === "api") {
      if (!step.apiOperationId || step.audioFileId || step.videoFileId)
        return false;
      try {
        const value = JSON.parse(step.apiParametersJson || "{}");
        return (
          Boolean(value) && typeof value === "object" && !Array.isArray(value)
        );
      } catch {
        return false;
      }
    }

    if (step.kind === "audio") {
      return !step.videoFileId && isValidAudioConfiguration(step);
    }

    if (step.kind === "video") {
      const videoExists =
        Boolean(step.videoFileId) &&
        videoFiles.some((file) => file.id === step.videoFileId);
      const host = mediaHosts.find((item) => item.id === step.mediaHostId);
      const validHost =
        Boolean(host) &&
        Boolean(step.displayKey) &&
        host!.displays.some(
          (display) => display.displayKey === step.displayKey,
        );
      const hasAnyAudioConfiguration = Boolean(
        step.audioFileId ||
        step.translationAudioFileId ||
        step.audioTracks.length > 0,
      );
      const validAudio =
        !hasAnyAudioConfiguration || isValidAudioConfiguration(step);
      const validRoomOutput =
        step.videoAudioMode !== "RoomOutput" ||
        (Boolean(step.roomId) && rooms.some((room) => room.id === step.roomId));
      const separateAudioModeValid =
        !step.audioFileId || step.videoAudioMode === "Muted";

      return (
        videoExists &&
        validHost &&
        validAudio &&
        validRoomOutput &&
        separateAudioModeValid &&
        ["Muted", "HostOutput", "RoomOutput"].includes(
          step.videoAudioMode ?? "Muted",
        )
      );
    }

    return false;
  });
}
