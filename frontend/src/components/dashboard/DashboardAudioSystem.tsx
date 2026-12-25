import { Badge } from "@/components/ui/badge";
import type { SystemStatus } from "@/types";
import type { BackendConnectionState } from "@/api/client";
import { formatTime, t } from "@/i18n";

interface DashboardAudioSystemProps {
  system: SystemStatus;
  connectionState: BackendConnectionState;
}

const stateLabel: Record<SystemStatus["state"], string> = {
  unconfigured: t("dashboard.unconfigured"),
  initializing: t("dashboard.initializing"),
  ready: t("common.online"),
  degraded: t("dashboard.degraded"),
  disconnected: t("dashboard.disconnected"),
  error: t("dashboard.error"),
};

export default function DashboardAudioSystem({
  system,
  connectionState,
}: DashboardAudioSystemProps) {
  const healthy = connectionState === "online" && system.state === "ready";
  const degraded =
    connectionState === "reconnecting" ||
    (connectionState === "online" && system.state === "degraded");
  const statusText =
    connectionState === "offline"
      ? t("dashboard.backendOffline")
      : connectionState === "reconnecting"
        ? t("dashboard.backendReconnecting")
        : stateLabel[system.state];
  const localizedError = system.error
    ? system.error.includes("назначены нескольким комнатам") ||
      system.error.includes("assigned to multiple rooms")
      ? t("dashboard.audioSystem.duplicateOutputs")
      : (() => {
          const match = system.error.match(
            /(?:Корректно сопоставлено комнат|Rooms configured correctly):\s*(\d+)\s*(?:из|of)\s*(\d+)/,
          );
          return match
            ? t("dashboard.audioSystem.roomsMapped", {
                mapped: match[1],
                total: match[2],
              })
            : system.error;
        })()
    : null;

  return (
    <div className="rounded-lg border bg-card text-card-foreground shadow-sm">
      <div className="flex items-center border-b px-4 py-3">
        <h3 className="text-sm font-semibold">
          {t("dashboard.audioSystem.title")}
        </h3>
      </div>

      <div className="grid grid-cols-2 gap-x-4 gap-y-3 p-4">
        <InfoRow
          label={t("dashboard.audioSystem.backend")}
          value={connectionState.toUpperCase()}
        />

        <InfoRow
          label={t("dashboard.audioSystem.device")}
          value={system.device ?? "—"}
        />

        <InfoRow
          label={t("dashboard.audioSystem.status")}
          value={
            <Badge
              variant={
                healthy ? "success" : degraded ? "warning" : "destructive"
              }
            >
              {statusText}
            </Badge>
          }
        />

        <InfoRow
          label={t("dashboard.audioEngine")}
          value={system.engine.toUpperCase()}
        />

        <InfoRow
          label={t("dashboard.audioSystem.outputs")}
          value={`${system.availableOutputs} / ${system.outputs}`}
        />

        <InfoRow
          label={t("dashboard.mapping")}
          value={`${system.mappedOutputs} / ${system.mappings}`}
        />

        <InfoRow
          label={t("dashboard.audioSystem.frequency")}
          value={
            system.sampleRate
              ? `${system.sampleRate / 1000} ${t("units.kilohertz")}`
              : "—"
          }
        />

        <InfoRow
          label={t("dashboard.audioSystem.buffer")}
          value={
            system.bufferSize
              ? `${system.bufferSize} ${t("dashboard.audioSystem.samples")}`
              : "—"
          }
        />
      </div>

      {(system.error || system.lastUpdated) && (
        <div className="border-t px-4 py-3 text-xs text-amber-700 dark:text-amber-300">
          {localizedError}
          {system.lastUpdated && (
            <div className="mt-1 text-muted-foreground">
              {t("dashboard.updated")}:{" "}
              {formatTime(new Date(system.lastUpdated))}
            </div>
          )}
        </div>
      )}
    </div>
  );
}

function InfoRow({ label, value }: { label: string; value: React.ReactNode }) {
  return (
    <div className="min-w-0">
      <div className="mb-0.5 text-[11px] text-muted-foreground">{label}</div>
      <div className="truncate text-sm font-medium">{value}</div>
    </div>
  );
}
