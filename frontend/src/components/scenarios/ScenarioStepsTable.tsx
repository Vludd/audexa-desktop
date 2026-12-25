import { useEffect, useState, type ReactNode } from "react";
import { useQuery } from "@tanstack/react-query";
import {
  ChevronDown,
  ChevronUp,
  GripVertical,
  Trash2,
  Clock3,
  Film,
  Languages,
  Music,
  DoorOpen,
} from "lucide-react";

import { Button } from "@/components/ui/button";
import ConfirmDialog from "@/components/ui/confirm-dialog";
import { useConfirm } from "@/hooks/useConfirm";
import type { AudioFile, AudioLanguage, Room, ScenarioStep } from "@/types";
import type { VideoFile } from "@/api/video";
import type { MediaHost } from "@/api/mediaHosts";
import {
  integrationsApi,
  type ApiIntegration,
  type ApiOperation,
} from "@/api/integrations";
import { Textarea } from "@/components/ui/textarea";
import { t } from "@/i18n";
import { formatTime } from "@/lib/audio";
import { Input } from "@/components/ui/input";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "../ui/select";

interface Props {
  steps: ScenarioStep[];
  rooms: Room[];
  audioFiles: AudioFile[];
  videoFiles: VideoFile[];
  mediaHosts: MediaHost[];
  roomIdsWithoutOutputs: Set<string>;
  onUpdateStep: (stepId: string, patch: Partial<ScenarioStep>) => void;
  onRemoveStep: (stepId: string) => void;
  onMoveStep: (fromIndex: number, toIndex: number) => void;
}

function Field({
  label,
  children,
  className = "",
}: {
  label: string;
  children: ReactNode;
  className?: string;
}) {
  return (
    <label className={`block min-w-0 space-y-1.5 ${className}`}>
      <span className="block text-[11px] font-medium text-muted-foreground">
        {label}
      </span>
      {children}
    </label>
  );
}

function StepDelayInput({
  delay,
  onCommit,
}: {
  delay: number;
  onCommit: (delay: number) => void;
}) {
  const [draft, setDraft] = useState({ delay, value: String(delay) });
  const value = draft.delay === delay ? draft.value : String(delay);

  const commit = () => {
    const nextDelay = Number(value);
    if (value.trim() === "" || !Number.isFinite(nextDelay) || nextDelay < 0) {
      setDraft({ delay, value: String(delay) });
      return;
    }
    if (nextDelay !== delay) onCommit(nextDelay);
  };

  return (
    <Input
      type="number"
      min={0}
      step={1}
      value={value}
      onChange={(event) =>
        setDraft({ delay, value: event.currentTarget.value })
      }
      onBlur={commit}
      aria-label={t("scenarios.steps.delayBeforeStartSeconds")}
      className="h-9 w-full pr-7 text-xs tabular-nums"
    />
  );
}

export default function ScenarioStepsTable({
  steps,
  rooms,
  audioFiles,
  videoFiles,
  mediaHosts,
  roomIdsWithoutOutputs,
  onUpdateStep,
  onRemoveStep,
  onMoveStep,
}: Props) {
  const confirmation = useConfirm();
  const [draggedIndex, setDraggedIndex] = useState<number | null>(null);
  const {
    data: apiOptions = [],
    isLoading: apiOptionsLoading,
    error: apiOptionsError,
  } = useQuery({
    queryKey: ["scenario-api-operations"],
    queryFn: async () => {
      const integrations = await integrationsApi.list();
      const enabled = integrations.filter(
        (item: ApiIntegration) => item.isEnabled,
      );
      const groups = await Promise.all(
        enabled.map(async (integration) => ({
          integration,
          operations: await integrationsApi.operations(integration.id),
        })),
      );
      return groups.flatMap(({ integration, operations }) =>
        operations
          .filter((operation: ApiOperation) => operation.isEnabled)
          .map((operation: ApiOperation) => ({ integration, operation })),
      );
    },
    staleTime: 15_000,
    retry: 1,
  });

  // Keep scenario routing aligned with the displays currently selected in the Agent.
  // If the configured display disappears or is deselected, move to another selected
  // display; if none remain, clear the routing target.
  useEffect(() => {
    for (const step of steps) {
      if (!step.videoFileId || !step.mediaHostId) continue;

      const host = mediaHosts.find((item) => item.id === step.mediaHostId);
      if (!host) continue;

      // A null key is an intentional "not selected" state. Do not override it.
      if (!step.displayKey) continue;

      const selectedDisplays = host.displays.filter(
        (display) => display.isSelected,
      );
      const currentIsSelected = selectedDisplays.some(
        (display) => display.displayKey === step.displayKey,
      );

      if (currentIsSelected) continue;

      onUpdateStep(step.id, {
        displayKey: selectedDisplays[0]?.displayKey ?? null,
      });
    }
  }, [steps, mediaHosts, onUpdateStep]);

  const handleRoomChange = (step: ScenarioStep, roomId: string) => {
    if (roomId === "__clear__") {
      onUpdateStep(step.id, { roomId: "", roomName: "" });
      return;
    }

    const room = rooms.find((item) => item.id === roomId);
    onUpdateStep(step.id, { roomId, roomName: room?.name ?? "" });
  };

  const handleAudioChange = (step: ScenarioStep, fileId: string) => {
    if (fileId === "__clear__") {
      const videoDuration = step.videoFileId
        ? (videoFiles.find((item) => item.id === step.videoFileId)
            ?.durationMs ?? 0) / 1000
        : 0;
      onUpdateStep(step.id, {
        audioFileId: null,
        file: "",
        primaryLanguage: null,
        audioTracks: [],
        translationAudioFileId: null,
        translationFile: "",
        translationDuration: 0,
        duration: videoDuration,
      });
      return;
    }

    const file = audioFiles.find((item) => item.id === fileId);
    onUpdateStep(step.id, {
      audioFileId: file?.id ?? null,
      file: file?.filename ?? "",
      duration: Math.max(
        file?.duration ?? 0,
        step.videoFileId
          ? (videoFiles.find((item) => item.id === step.videoFileId)
              ?.durationMs ?? 0) / 1000
          : 0,
      ),
      primaryLanguage: null,
      audioTracks: [],
      ...(step.videoFileId ? { videoAudioMode: "Muted" as const } : {}),
    });
  };

  const handleLanguageTrackChange = (
    step: ScenarioStep,
    languageCode: AudioLanguage,
    fileId: string,
  ) => {
    const nextTracks = step.audioTracks.filter(
      (track) => track.languageCode !== languageCode,
    );
    if (fileId !== "__none__")
      nextTracks.push({ languageCode, audioFileId: fileId });
    const primaryTrack = nextTracks.find(
      (track) => track.languageCode === step.primaryLanguage,
    );
    const primaryFile = audioFiles.find(
      (file) => file.id === primaryTrack?.audioFileId,
    );
    const trackDuration = Math.max(
      0,
      ...nextTracks.map(
        (track) =>
          audioFiles.find((file) => file.id === track.audioFileId)?.duration ??
          0,
      ),
    );

    onUpdateStep(step.id, {
      audioTracks: nextTracks,
      audioFileId: primaryFile?.id ?? null,
      file: primaryFile?.filename ?? "",
      duration: Math.max(
        trackDuration,
        step.videoFileId
          ? (videoFiles.find((item) => item.id === step.videoFileId)
              ?.durationMs ?? 0) / 1000
          : 0,
      ),
      translationAudioFileId: null,
      translationFile: "",
      translationDuration: 0,
      ...(step.videoFileId ? { videoAudioMode: "Muted" as const } : {}),
    });
  };

  const handlePrimaryLanguageChange = (
    step: ScenarioStep,
    languageCode: AudioLanguage,
  ) => {
    const primaryTrack = step.audioTracks.find(
      (track) => track.languageCode === languageCode,
    );
    const primaryFile = audioFiles.find(
      (file) => file.id === primaryTrack?.audioFileId,
    );
    const trackDuration = Math.max(
      0,
      ...step.audioTracks.map(
        (track) =>
          audioFiles.find((file) => file.id === track.audioFileId)?.duration ??
          0,
      ),
    );
    onUpdateStep(step.id, {
      primaryLanguage: languageCode,
      audioFileId: primaryFile?.id ?? null,
      file: primaryFile?.filename ?? "",
      duration: Math.max(
        trackDuration,
        step.videoFileId
          ? (videoFiles.find((item) => item.id === step.videoFileId)
              ?.durationMs ?? 0) / 1000
          : 0,
      ),
      ...(step.videoFileId ? { videoAudioMode: "Muted" as const } : {}),
    });
  };

  if (steps.length === 0) {
    return (
      <div className="rounded-lg border border-dashed bg-card p-8 text-center">
        <p className="text-sm font-medium">{t("scenarios.steps.emptyTitle")}</p>
        <p className="mt-1 text-xs text-muted-foreground">
          {t("scenarios.steps.emptyDescription")}
        </p>
      </div>
    );
  }

  return (
    <>
      <div className="min-w-0 space-y-3">
        {steps.map((step, index) => {
          const selectedAudioId =
            step.audioFileId ??
            audioFiles.find((file) => file.filename === step.file)?.id ??
            "";
          const selectedHost = mediaHosts.find(
            (host) => host.id === step.mediaHostId,
          );
          const selectedDisplays =
            selectedHost?.displays.filter((display) => display.isSelected) ??
            [];
          const selectedDisplayIndex = selectedDisplays.findIndex(
            (display) => display.displayKey === step.displayKey,
          );
          const selectedDisplay =
            selectedDisplayIndex >= 0
              ? selectedDisplays[selectedDisplayIndex]
              : undefined;
          const stepKind =
            step.kind ??
            (step.apiOperationId
              ? "api"
              : step.videoFileId
                ? "video"
                : "audio");
          const isApiStep = stepKind === "api";
          const isVideoStep = stepKind === "video";
          const isMultilingualStep =
            step.audioTracks.length > 0 || step.primaryLanguage !== null;
          const videoAudioMode = step.videoAudioMode ?? "Muted";
          const videoAudioModeLabel = {
            Muted: t("scenarios.steps.videoAudioMuted"),
            HostOutput: t("scenarios.steps.videoAudioHostOutput"),
            RoomOutput: t("scenarios.steps.videoAudioRoomOutput"),
          }[videoAudioMode];
          const requiresRoomOutput =
            !isVideoStep ||
            step.videoAudioMode === "RoomOutput" ||
            Boolean(step.audioFileId || step.audioTracks.length > 0);
          const hasRoomOutputIssue =
            Boolean(step.roomId) &&
            !isApiStep &&
            requiresRoomOutput &&
            roomIdsWithoutOutputs.has(step.roomId);

          return (
            <article
              key={step.id}
              onDragOver={(event) => event.preventDefault()}
              onDrop={(event) => {
                event.preventDefault();
                if (draggedIndex === null || draggedIndex === index) return;
                onMoveStep(draggedIndex, index);
                setDraggedIndex(null);
              }}
              className={[
                "min-w-0 overflow-hidden rounded-lg border bg-card transition-colors",
                draggedIndex === index
                  ? "border-primary bg-muted/40"
                  : "border-border",
              ].join(" ")}
            >
              <header className="flex min-w-0 items-center gap-2 border-b bg-muted/30 px-3 py-2">
                <div
                  draggable
                  onDragStart={(event) => {
                    setDraggedIndex(index);
                    event.dataTransfer.effectAllowed = "move";
                    event.dataTransfer.setData("text/plain", String(index));
                  }}
                  onDragEnd={() => setDraggedIndex(null)}
                  className="flex size-7 shrink-0 cursor-grab items-center justify-center rounded-md text-muted-foreground hover:bg-muted hover:text-foreground active:cursor-grabbing"
                  title={t("scenarios.steps.dragHandle")}
                  aria-label={t("scenarios.steps.dragHandle")}
                >
                  <GripVertical className="size-4" />
                </div>

                <div className="flex size-7 shrink-0 items-center justify-center rounded-md bg-primary/10 text-xs font-bold text-primary">
                  {String(index + 1).padStart(2, "0")}
                </div>

                <div className="min-w-0 flex-1">
                  <div className="truncate text-xs font-semibold">
                    {(isApiStep
                      ? apiOptions.find(
                          (item) => item.operation.id === step.apiOperationId,
                        )?.operation.name
                      : null) ||
                      rooms.find((room) => room.id === step.roomId)?.name ||
                      (isVideoStep ? step.videoName : step.file) ||
                      `${t("scenarios.steps.step")} ${index + 1}`}
                  </div>
                  <div className="text-[10px] text-muted-foreground">
                    {formatTime(step.duration)}
                    {step.delay > 0
                      ? ` · +${step.delay} ${t("scenarios.steps.delayBeforeStartSeconds")}`
                      : ""}
                  </div>
                </div>

                <div className="flex shrink-0 items-center gap-0.5">
                  <Button
                    type="button"
                    variant="ghost"
                    size="icon"
                    className="size-7"
                    disabled={index === 0}
                    onClick={() => onMoveStep(index, index - 1)}
                  >
                    <ChevronUp className="size-3.5" />
                  </Button>
                  <Button
                    type="button"
                    variant="ghost"
                    size="icon"
                    className="size-7"
                    disabled={index === steps.length - 1}
                    onClick={() => onMoveStep(index, index + 1)}
                  >
                    <ChevronDown className="size-3.5" />
                  </Button>
                  <Button
                    type="button"
                    variant="ghost"
                    size="icon"
                    className="size-7 text-destructive hover:text-destructive"
                    onClick={() =>
                      confirmation.confirm({
                        title: t("scenarios.steps.deleteTitle"),
                        description: t("scenarios.steps.deleteDescription", {
                          number: index + 1,
                        }),
                        variant: "destructive",
                        onConfirm: () => onRemoveStep(step.id),
                      })
                    }
                    aria-label={t("scenarios.steps.deleteTitle")}
                  >
                    <Trash2 className="size-3.5" />
                  </Button>
                </div>
              </header>

              <div className="min-w-0 space-y-3 p-3">
                <Field label={t("scenarios.steps.stepType")}>
                  <Select
                    value={stepKind}
                    onValueChange={(kind) => {
                      if (kind === "api")
                        onUpdateStep(step.id, {
                          kind: "api",
                          roomId: "",
                          roomName: "",
                          audioFileId: null,
                          file: "",
                          translationAudioFileId: null,
                          translationFile: "",
                          translationDuration: 0,
                          primaryLanguage: null,
                          audioTracks: [],
                          videoFileId: null,
                          videoName: "",
                          mediaHostId: null,
                          mediaHostName: "",
                          displayKey: null,
                          videoAudioMode: null,
                          apiOperationId: null,
                          apiParametersJson: step.apiParametersJson || "{}",
                          duration: 0,
                        });
                      else
                        onUpdateStep(step.id, {
                          kind: kind as "audio" | "video",
                          apiOperationId: null,
                          apiParametersJson: "{}",
                          ...(kind === "audio"
                            ? {
                                videoFileId: null,
                                videoName: "",
                                mediaHostId: null,
                                mediaHostName: "",
                                displayKey: null,
                                videoAudioMode: null,
                              }
                            : step.audioFileId || step.audioTracks.length > 0
                              ? { videoAudioMode: "Muted" as const }
                              : {}),
                        });
                    }}
                  >
                    <SelectTrigger className="h-9 w-full text-xs">
                      <SelectValue>
                        {isApiStep
                          ? t("scenarios.steps.kindApi")
                          : isVideoStep
                            ? t("scenarios.steps.kindVideo")
                            : t("scenarios.steps.kindAudio")}
                      </SelectValue>
                    </SelectTrigger>
                    <SelectContent>
                      <SelectItem value="audio">
                        {t("scenarios.steps.kindAudio")}
                      </SelectItem>
                      <SelectItem value="video">
                        {t("scenarios.steps.kindVideo")}
                      </SelectItem>
                      <SelectItem value="api">
                        {t("scenarios.steps.kindApi")}
                      </SelectItem>
                    </SelectContent>
                  </Select>
                </Field>

                {isApiStep ? (
                  <div className="space-y-3 rounded-md border border-primary/20 bg-primary/5 p-3">
                    <div className="flex items-center gap-2 text-xs font-semibold">
                      <span className="rounded bg-primary/10 px-2 py-1 text-primary">
                        API
                      </span>{" "}
                      {t("scenarios.steps.apiCall")}
                    </div>
                    <Field label={t("scenarios.steps.apiOperation")}>
                      <Select
                        value={step.apiOperationId ?? "__none__"}
                        onValueChange={(id) => {
                          const selected = apiOptions.find(
                            (item) => item.operation.id === id,
                          );
                          onUpdateStep(step.id, {
                            apiOperationId: selected?.operation.id ?? null,
                            apiParametersJson: step.apiParametersJson || "{}",
                          });
                        }}
                      >
                        <SelectTrigger className="h-9 w-full text-xs">
                          <SelectValue
                            placeholder={t(
                              "scenarios.steps.chooseApiOperation",
                            )}
                          >
                            {(() => {
                              const item = apiOptions.find(
                                (option) =>
                                  option.operation.id === step.apiOperationId,
                              );
                              return item
                                ? `${item.integration.name} · ${item.operation.name}`
                                : t("scenarios.steps.chooseApiOperation");
                            })()}
                          </SelectValue>
                        </SelectTrigger>
                        <SelectContent>
                          <SelectItem value="__none__">
                            {t("scenarios.steps.chooseApiOperation")}
                          </SelectItem>
                          {apiOptions.map(({ integration, operation }) => (
                            <SelectItem key={operation.id} value={operation.id}>
                              {integration.name} · {operation.name} (
                              {operation.method})
                            </SelectItem>
                          ))}
                        </SelectContent>
                      </Select>
                      {apiOptionsLoading && (
                        <span className="text-[10px] text-muted-foreground">
                          {t("scenarios.steps.apiOperationsLoading")}
                        </span>
                      )}
                      {apiOptionsError && (
                        <span className="text-[10px] text-destructive">
                          {t("scenarios.steps.apiOperationsLoadFailed")}
                        </span>
                      )}
                      {!apiOptionsLoading && apiOptions.length === 0 && (
                        <span className="text-[10px] text-amber-600">
                          {t("scenarios.steps.apiOperationsEmpty")}
                        </span>
                      )}
                    </Field>
                    {step.apiOperationId &&
                      (() => {
                        const selected = apiOptions.find(
                          (item) => item.operation.id === step.apiOperationId,
                        );
                        return selected ? (
                          <div className="rounded-md bg-background/70 px-3 py-2 text-[11px] text-muted-foreground">
                            <span className="font-semibold text-foreground">
                              {selected.operation.method}
                            </span>{" "}
                            {selected.integration.baseUrl}
                            {selected.operation.pathTemplate}
                            <br />
                            {selected.operation.description ||
                              selected.integration.description ||
                              t("scenarios.steps.apiNoDescription")}
                          </div>
                        ) : (
                          <div className="text-[11px] text-amber-600">
                            {t("scenarios.steps.apiOperationUnavailable")}
                          </div>
                        );
                      })()}
                    <Field label={t("scenarios.steps.delayBeforeStartSeconds")}>
                      <div className="relative max-w-xs">
                        <StepDelayInput
                          delay={step.delay}
                          onCommit={(delay) => onUpdateStep(step.id, { delay })}
                        />
                        <span className="pointer-events-none absolute right-3 top-1/2 -translate-y-1/2 text-[10px] text-muted-foreground">
                          {t("common.secondsShort")}
                        </span>
                      </div>
                    </Field>
                    <Field label={t("scenarios.steps.apiParametersJson")}>
                      <Textarea
                        value={step.apiParametersJson || "{}"}
                        rows={5}
                        className="font-mono text-xs"
                        placeholder={`{\n  "value": 0.65\n}`}
                        onChange={(event) =>
                          onUpdateStep(step.id, {
                            apiParametersJson: event.currentTarget.value,
                          })
                        }
                      />
                    </Field>
                    <p className="text-[10px] text-muted-foreground">
                      {t("scenarios.steps.apiParametersHint")}
                    </p>
                  </div>
                ) : (
                  <>
                    <div className="mb-2 flex items-center gap-2 text-[11px] font-semibold text-muted-foreground">
                      <DoorOpen className="size-3.5" />
                      {t("scenarios.steps.room")}
                    </div>

                    <Field label={t("scenarios.steps.room")}>
                      <Select
                        value={step.roomId || undefined}
                        disabled={
                          isVideoStep &&
                          step.videoAudioMode !== "RoomOutput" &&
                          !step.audioFileId &&
                          step.audioTracks.length === 0 &&
                          !step.roomId
                        }
                        onValueChange={(roomId) => {
                          if (roomId != null) handleRoomChange(step, roomId);
                        }}
                      >
                        <SelectTrigger
                          className="h-9 w-full min-w-0 text-xs"
                          aria-label={t("scenarios.steps.room")}
                        >
                          <SelectValue
                            placeholder={t("scenarios.steps.chooseRoom")}
                          >
                            {rooms.find((room) => room.id === step.roomId)
                              ?.name ?? t("scenarios.steps.chooseRoom")}
                          </SelectValue>
                        </SelectTrigger>
                        <SelectContent>
                          <SelectItem value="__clear__">
                            {t("scenarios.steps.chooseRoom")}
                          </SelectItem>
                          {rooms.map((room) => (
                            <SelectItem key={room.id} value={room.id}>
                              {room.name}
                            </SelectItem>
                          ))}
                        </SelectContent>
                      </Select>
                      {isVideoStep &&
                      step.videoAudioMode !== "RoomOutput" &&
                      !step.audioFileId &&
                      step.audioTracks.length === 0 ? (
                        <span className="block text-[10px] text-muted-foreground">
                          {t("scenarios.steps.roomNotRequired")}
                        </span>
                      ) : null}
                      {hasRoomOutputIssue && (
                        <span
                          className="block text-[10px] text-destructive"
                          role="status"
                        >
                          {t("scenarios.validation.roomOutputHint")}
                        </span>
                      )}
                    </Field>

                    <div className="border-t pt-3">
                      <div className="mb-2 flex items-center gap-2 text-[11px] font-semibold text-muted-foreground">
                        <Music className="size-3.5" />
                        {t("scenarios.steps.audioFile")}
                      </div>
                      <div className="grid min-w-0 grid-cols-1 gap-3 md:grid-cols-2">
                        {!isMultilingualStep && (
                          <Field label={t("scenarios.steps.audioFile")}>
                            <Select
                              value={selectedAudioId || undefined}
                              disabled={isMultilingualStep}
                              onValueChange={(fileId) => {
                                if (fileId != null)
                                  handleAudioChange(step, fileId);
                              }}
                            >
                              <SelectTrigger
                                className="h-9 w-full min-w-0 text-xs"
                                aria-label={t("scenarios.steps.audioFile")}
                              >
                                <SelectValue
                                  placeholder={t(
                                    "scenarios.steps.chooseAudioFile",
                                  )}
                                >
                                  {audioFiles.find(
                                    (file) => file.id === selectedAudioId,
                                  )?.name ??
                                    t("scenarios.steps.chooseAudioFile")}
                                </SelectValue>
                              </SelectTrigger>
                              <SelectContent>
                                <SelectItem value="__clear__">
                                  {t("scenarios.steps.chooseAudioFile")}
                                </SelectItem>
                                {audioFiles.map((file) => (
                                  <SelectItem key={file.id} value={file.id}>
                                    {file.name}
                                  </SelectItem>
                                ))}
                              </SelectContent>
                            </Select>
                          </Field>
                        )}
                      </div>
                    </div>

                    {!isVideoStep && (
                      <Field label={t("scenarios.steps.audioMode")}>
                        <Select
                          value={isMultilingualStep ? "multilingual" : "single"}
                          onValueChange={(value) => {
                            if (value === "multilingual") {
                              onUpdateStep(step.id, {
                                primaryLanguage: step.primaryLanguage ?? "ru",
                                audioTracks: step.audioTracks,
                                audioFileId: null,
                                file: "",
                                duration: 0,
                                translationAudioFileId: null,
                                translationFile: "",
                                translationDuration: 0,
                              });
                            } else {
                              onUpdateStep(step.id, {
                                primaryLanguage: null,
                                audioTracks: [],
                                audioFileId: null,
                                file: "",
                                duration: 0,
                              });
                            }
                          }}
                        >
                          <SelectTrigger className="h-9 w-full text-xs">
                            <SelectValue>
                              {isMultilingualStep
                                ? t("scenarios.steps.threeTracks")
                                : t("scenarios.steps.singleTrack")}
                            </SelectValue>
                          </SelectTrigger>
                          <SelectContent>
                            <SelectItem value="single">
                              {t("scenarios.steps.singleTrack")}
                            </SelectItem>
                            <SelectItem value="multilingual">
                              {t("scenarios.steps.singleTrack")} + {t("scenarios.steps.threeTracks")}
                            </SelectItem>
                          </SelectContent>
                        </Select>
                      </Field>
                    )}

                    {isMultilingualStep && (
                      <div className="space-y-3 rounded-md border border-primary/20 bg-primary/5 p-3">
                        <div className="flex items-center gap-2 text-xs font-semibold">
                          <Languages className="size-3.5" />
                          {t("scenarios.steps.languageVersions")}
                        </div>
                        <Field label={t("scenarios.steps.primaryRoomLanguage")}>
                          <Select
                            value={step.primaryLanguage ?? "ru"}
                            onValueChange={(value) => {
                              if (
                                value === "ru" ||
                                value === "kk" ||
                                value === "en"
                              )
                                handlePrimaryLanguageChange(step, value);
                            }}
                          >
                            <SelectTrigger className="h-9 w-full text-xs">
                              <SelectValue>
                                {step.primaryLanguage === "kk"
                                  ? t("common.languageKazakh")
                                  : step.primaryLanguage === "en"
                                    ? t("common.languageEnglish")
                                    : t("common.languageRussian")}
                              </SelectValue>
                            </SelectTrigger>
                            <SelectContent>
                              <SelectItem value="ru">
                                {t("scenarios.steps.languageRoomLabel", {
                                  language: t("common.languageRussian"),
                                })}
                              </SelectItem>
                              <SelectItem value="kk">
                                {t("scenarios.steps.languageRoomLabel", {
                                  language: t("common.languageKazakh"),
                                })}
                              </SelectItem>
                              <SelectItem value="en">
                                {t("scenarios.steps.languageRoomLabel", {
                                  language: t("common.languageEnglish"),
                                })}
                              </SelectItem>
                            </SelectContent>
                          </Select>
                        </Field>
                        <div className="grid min-w-0 grid-cols-1 gap-2 md:grid-cols-3">
                          {(
                            [
                              [
                                "ru",
                                t("common.languageRussian"),
                                "Transmitter RU",
                              ],
                              [
                                "kk",
                                t("common.languageKazakh"),
                                "Transmitter KZ",
                              ],
                              [
                                "en",
                                t("common.languageEnglish"),
                                "Transmitter EN",
                              ],
                            ] as const
                          ).map(([languageCode, label, route]) => {
                            const selectedTrack = step.audioTracks.find(
                              (track) => track.languageCode === languageCode,
                            );
                            const isPrimary =
                              step.primaryLanguage === languageCode;
                            return (
                              <Field
                                key={languageCode}
                                label={`${label} · ${isPrimary ? t("scenarios.steps.primaryAudio") : route}`}
                              >
                                <Select
                                  value={
                                    selectedTrack?.audioFileId ?? "__none__"
                                  }
                                  onValueChange={(fileId) =>
                                    handleLanguageTrackChange(
                                      step,
                                      languageCode,
                                      fileId ?? "__none__",
                                    )
                                  }
                                >
                                  <SelectTrigger className="h-9 w-full text-xs">
                                    <SelectValue>
                                      {audioFiles.find(
                                        (file) =>
                                          file.id ===
                                          selectedTrack?.audioFileId,
                                      )?.name ??
                                        t("scenarios.steps.chooseAudioFile")}
                                    </SelectValue>
                                  </SelectTrigger>
                                  <SelectContent>
                                    <SelectItem value="__none__">
                                      {t("scenarios.steps.notSelected")}
                                    </SelectItem>
                                    {audioFiles.map((file) => (
                                      <SelectItem
                                        key={file.id}
                                        value={file.id}
                                        disabled={step.audioTracks.some(
                                          (track) =>
                                            track.languageCode !==
                                              languageCode &&
                                            track.audioFileId === file.id,
                                        )}
                                      >
                                        {file.name}
                                      </SelectItem>
                                    ))}
                                  </SelectContent>
                                </Select>
                              </Field>
                            );
                          })}
                        </div>
                        <p className="text-[11px] text-muted-foreground">
                          {t("scenarios.steps.languageRoutingHint")}
                        </p>
                      </div>
                    )}

                    {isVideoStep && (
                      <div className="border-t pt-3">
                        <div className="mb-2 flex items-center gap-2 text-[11px] font-semibold text-muted-foreground">
                          <Film className="size-3.5" />
                          {t("scenarios.steps.videoFile")}
                        </div>
                        <div className="grid min-w-0 grid-cols-1 gap-3 md:grid-cols-2">
                          <Field label={t("scenarios.steps.videoFile")}>
                            <Select
                              value={step.videoFileId ?? "__none__"}
                              onValueChange={(videoId) => {
                                if (videoId == null) return;
                                if (videoId === "__none__") {
                                  if (!step.videoFileId) return;
                                  onUpdateStep(step.id, {
                                    videoFileId: null,
                                    videoName: "",
                                    duration: step.audioFileId
                                      ? (audioFiles.find(
                                          (item) =>
                                            item.id === step.audioFileId,
                                        )?.duration ?? 0)
                                      : 0,
                                    mediaHostId: null,
                                    mediaHostName: "",
                                    displayKey: null,
                                    videoAudioMode: null,
                                  });
                                  return;
                                }
                                const video = videoFiles.find(
                                  (item) => item.id === videoId,
                                );
                                onUpdateStep(step.id, {
                                  videoFileId: video?.id ?? null,
                                  videoName: video?.name ?? "",
                                  duration: Math.max(
                                    video?.durationMs
                                      ? video.durationMs / 1000
                                      : 0,
                                    step.audioFileId
                                      ? (audioFiles.find(
                                          (item) =>
                                            item.id === step.audioFileId,
                                        )?.duration ?? 0)
                                      : 0,
                                  ),
                                  videoAudioMode: video
                                    ? step.audioFileId ||
                                      step.audioTracks.length > 0
                                      ? "Muted"
                                      : (step.videoAudioMode ?? "Muted")
                                    : null,
                                });
                              }}
                            >
                              <SelectTrigger
                                className="h-9 w-full min-w-0 text-xs"
                                aria-label={t("scenarios.steps.videoFile")}
                              >
                                <SelectValue>
                                  {videoFiles.find(
                                    (file) => file.id === step.videoFileId,
                                  )?.name ??
                                    t("scenarios.steps.chooseVideoFile")}
                                </SelectValue>
                              </SelectTrigger>
                              <SelectContent>
                                <SelectItem value="__none__">
                                  {t("scenarios.steps.noVideo")}
                                </SelectItem>
                                {videoFiles.map((file) => (
                                  <SelectItem key={file.id} value={file.id}>
                                    {file.name}
                                  </SelectItem>
                                ))}
                              </SelectContent>
                            </Select>
                          </Field>

                          <Field label={t("scenarios.steps.videoAudioMode")}>
                            <Select
                              value={videoAudioMode}
                              disabled={
                                !isVideoStep ||
                                Boolean(
                                  step.audioFileId ||
                                  step.audioTracks.length > 0,
                                )
                              }
                              onValueChange={(mode) => {
                                if (mode != null)
                                  onUpdateStep(step.id, {
                                    videoAudioMode:
                                      mode as ScenarioStep["videoAudioMode"],
                                  });
                              }}
                            >
                              <SelectTrigger
                                className="h-9 w-full min-w-0 text-xs"
                                aria-label={t("scenarios.steps.videoAudioMode")}
                              >
                                <SelectValue>{videoAudioModeLabel}</SelectValue>
                              </SelectTrigger>
                              <SelectContent>
                                <SelectItem value="Muted">
                                  {t("scenarios.steps.videoAudioMuted")}
                                </SelectItem>
                                <SelectItem value="HostOutput">
                                  {t("scenarios.steps.videoAudioHostOutput")}
                                </SelectItem>
                                <SelectItem value="RoomOutput">
                                  {t("scenarios.steps.videoAudioRoomOutput")}
                                </SelectItem>
                              </SelectContent>
                            </Select>
                            {(step.audioFileId ||
                              step.audioTracks.length > 0) && (
                              <span className="block text-[10px] text-muted-foreground">
                                {t(
                                  "scenarios.steps.videoAudioSeparateSourceHint",
                                )}
                              </span>
                            )}
                          </Field>

                          <Field label={t("scenarios.steps.mediaHost")}>
                            <Select
                              value={step.mediaHostId ?? "__none__"}
                              disabled={!isVideoStep}
                              onValueChange={(hostId) => {
                                if (hostId == null) return;
                                const host = mediaHosts.find(
                                  (item) => item.id === hostId,
                                );
                                onUpdateStep(step.id, {
                                  mediaHostId: host?.id ?? null,
                                  mediaHostName: host?.name ?? "",
                                  displayKey:
                                    host?.displays.find(
                                      (display) => display.isSelected,
                                    )?.displayKey ?? null,
                                });
                              }}
                            >
                              <SelectTrigger
                                className="h-9 w-full min-w-0 text-xs"
                                aria-label={t("scenarios.steps.mediaHost")}
                              >
                                <SelectValue>
                                  {selectedHost?.name ??
                                    t("scenarios.steps.chooseMediaHost")}
                                </SelectValue>
                              </SelectTrigger>
                              <SelectContent>
                                <SelectItem value="__none__">
                                  {t("scenarios.steps.chooseMediaHost")}
                                </SelectItem>
                                {mediaHosts.map((host) => (
                                  <SelectItem key={host.id} value={host.id}>
                                    {host.name} · {host.status}
                                  </SelectItem>
                                ))}
                              </SelectContent>
                            </Select>
                          </Field>

                          <Field label={t("scenarios.steps.display")}>
                            <Select
                              value={step.displayKey ?? "__none__"}
                              disabled={!isVideoStep || !step.mediaHostId}
                              onValueChange={(displayKey) => {
                                onUpdateStep(step.id, {
                                  displayKey:
                                    displayKey === "__none__"
                                      ? null
                                      : displayKey,
                                });
                              }}
                            >
                              <SelectTrigger
                                className="h-9 w-full min-w-0 text-xs"
                                aria-label={t("scenarios.steps.display")}
                              >
                                <SelectValue>
                                  {selectedDisplay
                                    ? `${t("mediaHosts.display")} ${selectedDisplayIndex + 1}`
                                    : t("scenarios.steps.chooseDisplay")}
                                </SelectValue>
                              </SelectTrigger>
                              <SelectContent>
                                <SelectItem value="__none__">
                                  {t("scenarios.steps.chooseDisplay")}
                                </SelectItem>
                                {selectedDisplays.map(
                                  (display, displayIndex) => (
                                    <SelectItem
                                      key={display.id}
                                      value={display.displayKey}
                                    >
                                      {t("mediaHosts.display")}{" "}
                                      {displayIndex + 1} · {display.width}×
                                      {display.height}
                                    </SelectItem>
                                  ),
                                )}
                              </SelectContent>
                            </Select>
                          </Field>
                        </div>
                      </div>
                    )}

                    <div className="border-t pt-3">
                      <div className="mb-2 flex items-center gap-2 text-[11px] font-semibold text-muted-foreground">
                        <Languages className="size-3.5" />
                        {t("scenarios.steps.translationAudio")}
                      </div>

                      <div className="grid min-w-0 grid-cols-1 gap-3 sm:grid-cols-3">
                        {!isMultilingualStep && (
                          <Field
                            label={t("scenarios.steps.translationAudio")}
                            className="sm:col-span-1"
                          >
                            <Select
                              value={step.translationAudioFileId ?? "__none__"}
                              disabled={!step.audioFileId || isMultilingualStep}
                              onValueChange={(fileId) => {
                                if (fileId == null) return;
                                const selected =
                                  fileId === "__none__"
                                    ? undefined
                                    : audioFiles.find(
                                        (file) => file.id === fileId,
                                      );
                                onUpdateStep(step.id, {
                                  translationAudioFileId: selected?.id ?? null,
                                  translationFile: selected?.filename ?? "",
                                  translationDuration: selected?.duration ?? 0,
                                });
                              }}
                            >
                              <SelectTrigger
                                className="h-9 w-full min-w-0 text-xs"
                                aria-label={t(
                                  "scenarios.steps.translationAudio",
                                )}
                              >
                                <SelectValue>
                                  {step.translationAudioFileId
                                    ? (audioFiles.find(
                                        (file) =>
                                          file.id ===
                                          step.translationAudioFileId,
                                      )?.name ??
                                      t(
                                        "scenarios.steps.translationFileUnavailable",
                                      ))
                                    : t("scenarios.steps.noTranslation")}
                                </SelectValue>
                              </SelectTrigger>
                              <SelectContent>
                                <SelectItem value="__none__">
                                  {t("scenarios.steps.noTranslation")}
                                </SelectItem>
                                {audioFiles.map((file) => (
                                  <SelectItem key={file.id} value={file.id}>
                                    {file.name}
                                  </SelectItem>
                                ))}
                              </SelectContent>
                            </Select>
                            {step.translationAudioFileId &&
                              step.duration > 0 &&
                              step.translationDuration > 0 &&
                              Math.abs(
                                step.duration - step.translationDuration,
                              ) >= 1 && (
                                <span
                                  className="block text-[10px] text-amber-600 dark:text-amber-400"
                                  role="status"
                                >
                                  ⚠{" "}
                                  {t("scenarios.steps.durationMismatch", {
                                    seconds: Math.round(
                                      Math.abs(
                                        step.duration -
                                          step.translationDuration,
                                      ),
                                    ),
                                  })}
                                </span>
                              )}
                          </Field>
                        )}

                        <Field
                          label={t("scenarios.steps.delayBeforeStartSeconds")}
                        >
                          <div className="relative">
                            <StepDelayInput
                              delay={step.delay}
                              onCommit={(delay) =>
                                onUpdateStep(step.id, { delay })
                              }
                            />
                            <span className="pointer-events-none absolute right-3 top-1/2 -translate-y-1/2 text-[10px] text-muted-foreground">
                              {t("common.secondsShort")}
                            </span>
                          </div>
                        </Field>

                        <div className="min-w-0">
                          <div className="mb-1.5 text-[11px] font-medium text-muted-foreground">
                            {t("scenarios.steps.duration")}
                          </div>
                          <div className="flex h-9 items-center gap-2 rounded-md border bg-muted/30 px-3 text-xs tabular-nums">
                            <Clock3 className="size-3.5 text-muted-foreground" />
                            <span className="font-semibold">
                              {formatTime(step.duration)}
                            </span>
                          </div>
                        </div>
                      </div>
                    </div>
                  </>
                )}
              </div>
            </article>
          );
        })}
      </div>

      <ConfirmDialog
        open={confirmation.open}
        onOpenChange={(open) => {
          if (!open) confirmation.close();
        }}
        title={confirmation.options?.title ?? ""}
        description={confirmation.options?.description}
        confirmLabel={confirmation.options?.confirmLabel}
        cancelLabel={confirmation.options?.cancelLabel}
        variant={confirmation.options?.variant}
        loading={confirmation.loading}
        onConfirm={confirmation.handleConfirm}
      />
    </>
  );
}
