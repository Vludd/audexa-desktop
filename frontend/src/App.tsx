import { useEffect, useState } from "react";
import { useQueryClient } from "@tanstack/react-query";

import { subscribeBackendStatus } from "@/api/client";
import { useAudioSystem } from "@/context/useAudioSystem";

import { useLocale } from "@/i18n";
import { t } from "@/i18n";
import { toast } from "@/lib/toast";
import { logger } from "@/lib/logger";
import type { Page } from "./types";

import { useRooms } from "./hooks/useRooms";
import { useAudioFiles } from "./hooks/useAudioFiles";
import { useScenarios } from "./hooks/useScenarios";
import { useSchedule } from "./hooks/useSchedule";
import { usePlayback } from "./hooks/usePlayback";
import { playbackApi } from "./api/playback";
import { useLogs } from "./hooks/useLogs";
import { useMediaHosts } from "./hooks/useMediaHosts";
import { useVideoFiles, VIDEO_FILES_QUERY_KEY } from "./hooks/useVideoFiles";

import Sidebar from "./components/Sidebar";
import Toaster from "./components/ui/Toaster";
import StatusBar from "./components/StatusBar";
import GettingStartedDialog from "./components/onboarding/GettingStartedDialog";

import Dashboard from "./pages/Dashboard";
import Rooms from "./pages/Rooms";
import Scenarios from "./pages/Scenarios";
import Schedule from "./pages/Schedule";
import MediaLibrary from "./pages/MediaLibrary";
import Settings from "./pages/Settings";
import Logs from "./pages/Logs";
import MediaHosts from "./pages/MediaHosts";
import Integrations from "./pages/Integrations";

const ONBOARDING_SEEN_KEY = "audexa.onboarding.seen.v1";

function shouldShowOnboarding() {
  if (typeof window === "undefined") return false;

  try {
    return window.localStorage.getItem(ONBOARDING_SEEN_KEY) !== "true";
  } catch (error) {
    logger.warn(
      "APP",
      "onboarding.state.read_failed",
      "Failed to read onboarding state.",
      {
        error: error instanceof Error ? error.message : String(error),
      },
    );
    return true;
  }
}

export default function App() {
  useLocale();

  const queryClient = useQueryClient();
  const [page, setPage] = useState<Page>("dashboard");
  const [currentRole] = useState(() => {
    try {
      const user = JSON.parse(
        sessionStorage.getItem("audexa.session.user") ?? "null",
      );
      return typeof user?.role === "string" ? user.role : "Viewer";
    } catch {
      return "Viewer";
    }
  });
  const [isOnboardingOpen, setIsOnboardingOpen] =
    useState(shouldShowOnboarding);
  const handleOnboardingOpenChange = (open: boolean) => {
    setIsOnboardingOpen(open);

    if (!open) {
      try {
        window.localStorage.setItem(ONBOARDING_SEEN_KEY, "true");
      } catch (error) {
        logger.warn(
          "APP",
          "onboarding.state.write_failed",
          "Failed to save onboarding state.",
          {
            error: error instanceof Error ? error.message : String(error),
          },
        );
      }
    }
  };

  useEffect(() => {
    const unsubscribe = subscribeBackendStatus((online) => {
      if (online) {
        toast.success(t("network.backendConnected"));
        // Invalidate active query caches after reconnection so stale data is
        // replaced by a fresh snapshot without restarting the desktop app.
        void queryClient.invalidateQueries();
      } else {
        // api/client.ts already records the connection transition in the log.
        toast.error(t("network.backendDisconnected"), { logError: false });
      }
    });

    return unsubscribe;
  }, [queryClient]);

  const { status, connectionState } = useAudioSystem();
  const { data: playback, sessions: playbackSessions } = usePlayback();

  const { files: audioFiles } = useAudioFiles({});
  const { data: mediaHosts = [] } = useMediaHosts();
  const { files: videoFiles } = useVideoFiles();

  const {
    rooms,
    operations,

    playRoom,
    stopRoom,
    pauseRoom,

    previewRoomVolume,
    saveRoomVolume,

    updateRoomFromForm,
    stopAllRooms,

    addRoom,
    deleteRoom,
    duplicateRoom,

    isLoading: roomsLoading,
    error: roomsError,
    refetch: refetchRooms,
  } = useRooms();

  const {
    scenarios,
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
    isLoading: scenariosLoading,
    error: scenariosError,
    refetch: refetchScenarios,
  } = useScenarios({
    rooms,
    audioFiles,
    videoFiles,
    mediaHosts,
  });

  const {
    schedule,
    addSchedule,
    updateSchedule,
    deleteSchedule,
    duplicateSchedule,
    toggleSchedule,
    isLoading: scheduleLoading,
    isSaving: scheduleSaving,
    error: scheduleError,
    refetch: refetchSchedule,
  } = useSchedule();

  const { logs, clearLogs } = useLogs();

  return (
    <div className="flex h-screen min-w-0 flex-col overflow-hidden bg-background">
      <div className="flex min-h-0 flex-1 overflow-hidden">
        <Sidebar current={page} onChange={setPage} role={currentRole} />

        <main className="flex min-w-0 flex-1 flex-col overflow-hidden bg-background">
          {page === "dashboard" && (
            <Dashboard
              rooms={rooms}
              schedule={schedule}
              system={status}
              connectionState={connectionState}
              logs={logs}
              playback={playback}
              playbackSessions={playbackSessions}
              onPauseSession={(sessionId) => {
                void playbackApi
                  .pauseSession(sessionId)
                  .then(() =>
                    queryClient.invalidateQueries({
                      queryKey: ["playback-sessions"],
                    }),
                  )
                  .catch((error) =>
                    toast.error(t("common.pauseScenarioFailed"), {
                      description:
                        error instanceof Error ? error.message : String(error),
                    }),
                  );
              }}
              onResumeSession={(sessionId) => {
                void playbackApi
                  .resumeSession(sessionId)
                  .then(() =>
                    queryClient.invalidateQueries({
                      queryKey: ["playback-sessions"],
                    }),
                  )
                  .catch((error) =>
                    toast.error(t("common.resumeScenarioFailed"), {
                      description:
                        error instanceof Error ? error.message : String(error),
                    }),
                  );
              }}
              onStopSession={(sessionId) => {
                void playbackApi
                  .stopSession(sessionId)
                  .then(() =>
                    queryClient.invalidateQueries({
                      queryKey: ["playback-sessions"],
                    }),
                  )
                  .catch((error) =>
                    toast.error(t("common.stopScenarioFailed"), {
                      description:
                        error instanceof Error ? error.message : String(error),
                    }),
                  );
              }}
              onPause={pauseRoom}
              onResume={() => {
                void playbackApi.resume().catch((error) =>
                  toast.error(t("common.resumePlaybackFailed"), {
                    description:
                      error instanceof Error ? error.message : String(error),
                  }),
                );
              }}
              onSkipStep={(sessionId, stepNumber) => {
                void playbackApi
                  .skipStep(sessionId, stepNumber)
                  .then(() =>
                    queryClient.invalidateQueries({
                      queryKey: ["playback-sessions"],
                    }),
                  )
                  .catch((error) =>
                    toast.error(t("common.skipStepFailed"), {
                      description:
                        error instanceof Error ? error.message : String(error),
                    }),
                  );
              }}
              onStopAll={stopAllRooms}
              onVolumeChange={async (roomId, volume) => {
                try {
                  const nextState = await playbackApi.setRoomVolume(
                    roomId,
                    volume,
                  );
                  queryClient.setQueryData(["playback"], nextState);
                } catch (error) {
                  toast.error(t("common.volumeChangeFailed"), {
                    description:
                      error instanceof Error ? error.message : String(error),
                  });
                  throw error;
                }
              }}
              onGainChange={async (audioFileId, gainDb) => {
                if (!audioFileId) return;
                try {
                  const nextState = await playbackApi.setAudioGain(
                    audioFileId,
                    gainDb,
                  );
                  queryClient.setQueryData(["playback"], nextState);
                } catch (error) {
                  toast.error(t("common.gainChangeFailed"), {
                    description:
                      error instanceof Error ? error.message : String(error),
                  });
                  throw error;
                }
              }}
              onNavigate={(nextPage) => setPage(nextPage as Page)}
            />
          )}

          {page === "rooms" && (
            <Rooms
              rooms={rooms}
              operations={operations}
              onPlay={playRoom}
              onStop={stopRoom}
              onPause={pauseRoom}
              onVolumePreview={previewRoomVolume}
              onVolumeCommit={saveRoomVolume}
              onAddRoom={addRoom}
              onUpdateRoom={updateRoomFromForm}
              onDeleteRoom={deleteRoom}
              onDuplicateRoom={duplicateRoom}
              isLoading={roomsLoading}
              connectionState={connectionState}
              error={
                roomsError instanceof Error
                  ? roomsError
                  : roomsError
                    ? new Error(String(roomsError))
                    : null
              }
              onRetry={() => {
                void refetchRooms();
              }}
            />
          )}

          {page === "scenarios" && (
            <Scenarios
              scenarios={scenarios}
              saveStatuses={saveStatuses}
              onRetrySave={retrySaveScenario}
              rooms={rooms}
              audioFiles={audioFiles}
              videoFiles={videoFiles}
              mediaHosts={mediaHosts}
              onPlay={playScenario}
              onStop={stopScenario}
              onPause={pauseRoom}
              onResume={() => {
                void playbackApi.resume().catch((error) =>
                  toast.error(t("common.resumePlaybackFailed"), {
                    description:
                      error instanceof Error ? error.message : String(error),
                  }),
                );
              }}
              playback={playback}
              playbackSessions={playbackSessions}
              onPauseSession={(sessionId) => {
                void playbackApi
                  .pauseSession(sessionId)
                  .then(() =>
                    queryClient.invalidateQueries({
                      queryKey: ["playback-sessions"],
                    }),
                  )
                  .catch((error) =>
                    toast.error(t("common.pauseScenarioFailed"), {
                      description:
                        error instanceof Error ? error.message : String(error),
                    }),
                  );
              }}
              onResumeSession={(sessionId) => {
                void playbackApi
                  .resumeSession(sessionId)
                  .then(() =>
                    queryClient.invalidateQueries({
                      queryKey: ["playback-sessions"],
                    }),
                  )
                  .catch((error) =>
                    toast.error(t("common.resumeScenarioFailed"), {
                      description:
                        error instanceof Error ? error.message : String(error),
                    }),
                  );
              }}
              onCreate={createScenario}
              onUpdate={updateScenario}
              onDelete={deleteScenario}
              onDuplicate={duplicateScenario}
              onAddStep={addStep}
              onUpdateStep={updateStep}
              onRemoveStep={removeStep}
              onMoveStep={moveStep}
              onValidate={validateScenario}
              roomIdsWithoutOutputs={roomIdsWithoutOutputs}
              isLoading={scenariosLoading}
              connectionState={connectionState}
              error={scenariosError}
              onRetry={() => {
                void refetchScenarios();
              }}
              onNavigate={(nextPage) => setPage(nextPage as Page)}
            />
          )}

          {page === "schedule" && (
            <Schedule
              schedule={schedule}
              scenarios={scenarios}
              onAdd={addSchedule}
              onUpdate={updateSchedule}
              onDelete={deleteSchedule}
              onDuplicate={duplicateSchedule}
              onToggle={toggleSchedule}
              isLoading={scheduleLoading}
              isSaving={scheduleSaving}
              connectionState={connectionState}
              error={scheduleError}
              onRetry={() => {
                void refetchSchedule();
              }}
            />
          )}

          {page === "medialibrary" && (
            <MediaLibrary
              audioFileCount={audioFiles.length}
              connectionState={connectionState}
              onRetry={() => {
                void queryClient.invalidateQueries({
                  queryKey: ["audio-files"],
                });
                void queryClient.invalidateQueries({
                  queryKey: VIDEO_FILES_QUERY_KEY,
                });
              }}
            />
          )}

          {page === "integrations" && currentRole === "Administrator" && (
            <Integrations />
          )}

          {page === "mediahosts" && currentRole === "Administrator" && (
            <MediaHosts
              connectionState={connectionState}
              onRetry={() => {
                void queryClient.invalidateQueries({
                  queryKey: ["media-hosts"],
                });
              }}
            />
          )}

          {page === "settings" && currentRole === "Administrator" && (
            <Settings
              rooms={rooms}
              onOpenOnboarding={() => setIsOnboardingOpen(true)}
            />
          )}

          {page === "logs" && currentRole === "Administrator" && (
            <Logs logs={logs} onClear={clearLogs} />
          )}
        </main>
      </div>

      <StatusBar
        status={status}
        connectionState={connectionState}
        onNavigate={(nextPage) => setPage(nextPage as Page)}
      />

      <GettingStartedDialog
        open={isOnboardingOpen}
        onOpenChange={handleOnboardingOpenChange}
      />

      <Toaster />
    </div>
  );
}
