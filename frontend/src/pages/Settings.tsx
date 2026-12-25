import { useEffect, useMemo, useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";

import Header from "@/components/Header";
import { Button } from "@/components/ui/button";
import { t } from "@/i18n";

import AudioDeviceSettings from "@/components/settings/AudioDeviceSettings";
import LineMappingSettings from "@/components/settings/LineMappingSettings";
import LoggingSettings from "@/components/settings/LoggingSettings";
import StartupSettings from "@/components/settings/StartupSettings";
import ThemeSettings from "@/components/settings/ThemeSettings";
import UpdateSettings from "@/components/settings/UpdateSettings";
import UserManagement from "@/components/settings/UserManagement";
import LanguageSwitcher from "@/components/LanguageSwitcher";

import {
  audioDevicesApi,
  type AudioChannel,
  type AudioDevice,
  type AudioDevicesResponse,
} from "@/api/audioDevices";
import {
  audioSettingsApi,
  type AudioSettingsConfig,
} from "@/api/audioSettings";
import type { Room } from "@/types";
import { toast } from "@/lib/toast";
import { logger } from "@/lib/logger";
import { BookOpen } from "lucide-react";

const AUDIO_DEVICES_QUERY_KEY = ["audio-devices"] as const;
const AUDIO_SETTINGS_QUERY_KEY = ["audio-settings"] as const;
const SETTINGS_CACHE_KEY = "audexa.settings.cache.v1";

interface SettingsCache {
  audioDevices?: AudioDevicesResponse;
  audioConfig?: AudioSettingsConfig;
}

function isAudioChannel(value: unknown): value is AudioChannel {
  if (!value || typeof value !== "object") return false;
  const channel = value as Record<string, unknown>;

  return (
    typeof channel.id === "string" &&
    typeof channel.index === "number" &&
    typeof channel.name === "string" &&
    (channel.direction === "input" || channel.direction === "output")
  );
}

function isAudioDevice(value: unknown): value is AudioDevice {
  if (!value || typeof value !== "object") return false;
  const device = value as Record<string, unknown>;

  return (
    typeof device.id === "string" &&
    typeof device.name === "string" &&
    typeof device.type === "string" &&
    typeof device.driver === "string" &&
    (device.status === "online" || device.status === "offline") &&
    typeof device.outputCount === "number" &&
    typeof device.inputCount === "number" &&
    Array.isArray(device.outputs) &&
    device.outputs.every(isAudioChannel) &&
    Array.isArray(device.inputs) &&
    device.inputs.every(isAudioChannel) &&
    (device.sampleRate === null || typeof device.sampleRate === "number") &&
    (device.bufferSize === null || typeof device.bufferSize === "number")
  );
}

function isAudioDevicesResponse(value: unknown): value is AudioDevicesResponse {
  if (!value || typeof value !== "object") return false;
  const response = value as Record<string, unknown>;

  return (
    typeof response.supported === "boolean" &&
    Array.isArray(response.devices) &&
    response.devices.every(isAudioDevice) &&
    (response.error === undefined ||
      response.error === null ||
      typeof response.error === "string")
  );
}

function isAudioSettingsConfig(value: unknown): value is AudioSettingsConfig {
  if (!value || typeof value !== "object") return false;
  const config = value as Record<string, unknown>;

  return (
    config.version === 1 &&
    (config.deviceId === null || typeof config.deviceId === "string") &&
    Array.isArray(config.mappings) &&
    config.mappings.every((mapping) => {
      if (!mapping || typeof mapping !== "object") return false;
      const item = mapping as Record<string, unknown>;
      return (
        typeof item.roomId === "string" &&
        (item.outputId === null || typeof item.outputId === "string")
      );
    }) &&
    (config.translationOutputId === null ||
      typeof config.translationOutputId === "string") &&
    (config.translationRoutes === undefined ||
      (Array.isArray(config.translationRoutes) &&
        config.translationRoutes.every((route) => {
          if (!route || typeof route !== "object") return false;
          const item = route as Record<string, unknown>;
          return (
            (item.languageCode === "ru" ||
              item.languageCode === "kk" ||
              item.languageCode === "en") &&
            typeof item.name === "string" &&
            typeof item.transmitterName === "string" &&
            (item.rfChannel === null || typeof item.rfChannel === "string") &&
            typeof item.outputId === "string" &&
            typeof item.isEnabled === "boolean"
          );
        })))
  );
}

function readSettingsCache(): SettingsCache {
  if (typeof window === "undefined") return {};

  try {
    const stored = window.localStorage.getItem(SETTINGS_CACHE_KEY);
    if (!stored) return {};

    const parsed: unknown = JSON.parse(stored);
    if (!parsed || typeof parsed !== "object") return {};

    const cache = parsed as Record<string, unknown>;
    return {
      ...(isAudioDevicesResponse(cache.audioDevices)
        ? { audioDevices: cache.audioDevices }
        : {}),
      ...(isAudioSettingsConfig(cache.audioConfig)
        ? { audioConfig: cache.audioConfig }
        : {}),
    };
  } catch (error) {
    logger.warn(
      "APP",
      "settings.cache.read_failed",
      "Failed to read cached settings.",
      {
        error: error instanceof Error ? error.message : String(error),
      },
    );
    return {};
  }
}

function writeSettingsCache(update: Partial<SettingsCache>) {
  if (typeof window === "undefined") return;

  try {
    const current = readSettingsCache();
    window.localStorage.setItem(
      SETTINGS_CACHE_KEY,
      JSON.stringify({ ...current, ...update }),
    );
  } catch (error) {
    logger.warn(
      "APP",
      "settings.cache.write_failed",
      "Failed to cache settings.",
      {
        error: error instanceof Error ? error.message : String(error),
      },
    );
  }
}

interface SettingsProps {
  rooms: Room[];
  onOpenOnboarding: () => void;
}

function SettingsSection({
  id,
  title,
  description,
  children,
  className = "",
}: {
  id?: string;
  title: string;
  description?: string;
  children: React.ReactNode;
  className?: string;
}) {
  return (
    <section id={id} className={`space-y-2 ${className}`}>
      <div>
        <h2 className="text-sm font-semibold tracking-tight">{title}</h2>
        {description && (
          <p className="mt-0.5 text-xs text-muted-foreground">{description}</p>
        )}
      </div>
      {children}
    </section>
  );
}

export default function Settings({ rooms, onOpenOnboarding }: SettingsProps) {
  const queryClient = useQueryClient();
  const [cachedSettings] = useState(readSettingsCache);
  const [selectedDeviceId, setSelectedDeviceId] = useState("");
  const [isSavingAudioConfig, setIsSavingAudioConfig] = useState(false);

  const devicesQuery = useQuery({
    queryKey: AUDIO_DEVICES_QUERY_KEY,
    queryFn: audioDevicesApi.getAll,
    initialData: cachedSettings.audioDevices,
    initialDataUpdatedAt: 0,
    // Keep device availability current while Settings is mounted.
    // The saved device ID remains authoritative; polling only refreshes discovery state.
    refetchInterval: (query) =>
      query.state.status === "error" ? 5_000 : 3_000,
    refetchIntervalInBackground: true,
  });
  const audioConfigQuery = useQuery({
    queryKey: AUDIO_SETTINGS_QUERY_KEY,
    queryFn: audioSettingsApi.get,
    initialData: cachedSettings.audioConfig,
    initialDataUpdatedAt: 0,
    refetchInterval: (query) =>
      query.state.status === "error" ? 5_000 : false,
    refetchIntervalInBackground: true,
  });
  const savedAudioConfig = audioConfigQuery.data ?? null;

  useEffect(() => {
    if (devicesQuery.data) {
      writeSettingsCache({ audioDevices: devicesQuery.data });
    }
  }, [devicesQuery.data]);

  useEffect(() => {
    if (audioConfigQuery.data) {
      writeSettingsCache({ audioConfig: audioConfigQuery.data });
    }
  }, [audioConfigQuery.data]);

  const devices = useMemo(() => {
    const response = devicesQuery.data;
    const outputDevices =
      response?.devices.filter(
        (device) => device.outputCount > 0 && device.outputs.length > 0,
      ) ?? [];

    const configuredDeviceId = savedAudioConfig?.deviceId;
    if (
      !configuredDeviceId ||
      outputDevices.some((device) => device.id === configuredDeviceId)
    ) {
      return outputDevices;
    }

    // Keep the configured device visible even when Windows no longer reports it.
    // Prefer the last known device metadata from the local settings cache; if the
    // app was restarted while the device was disconnected, retain its identity
    // and clearly mark its capabilities as unavailable.
    const cachedDevice = cachedSettings.audioDevices?.devices.find(
      (device) => device.id === configuredDeviceId,
    );
    const unavailableDevice: AudioDevice = cachedDevice
      ? { ...cachedDevice, status: "offline" }
      : {
          id: configuredDeviceId,
          name: t("settings.audioDevice.configuredUnavailable"),
          type: configuredDeviceId.startsWith("wasapi:render:")
            ? "WASAPI"
            : configuredDeviceId.startsWith("asio:")
              ? "ASIO"
              : configuredDeviceId.startsWith("waveout:")
                ? "WaveOut"
                : t("settings.audioDevice.unknownType"),
          driver: "",
          status: "offline",
          outputCount: 0,
          inputCount: 0,
          outputs: [],
          inputs: [],
          sampleRate: null,
          bufferSize: null,
        };

    return [unavailableDevice, ...outputDevices];
  }, [devicesQuery.data, savedAudioConfig, cachedSettings]);

  const devicesSupported = devicesQuery.data?.supported ?? true;
  const devicesError =
    devicesQuery.error instanceof Error
      ? devicesQuery.error.message
      : devicesQuery.data?.error && devicesQuery.data.devices.length === 0
        ? devicesQuery.data.error
        : null;
  const settingsQueryError = devicesQuery.error ?? audioConfigQuery.error;
  const settingsQueryErrorMessage = settingsQueryError
    ? settingsQueryError instanceof Error
      ? settingsQueryError.message
      : String(settingsQueryError)
    : null;
  const selectedDeviceIdForView =
    (selectedDeviceId &&
    devices.some((device) => device.id === selectedDeviceId)
      ? selectedDeviceId
      : null) ??
    (savedAudioConfig?.deviceId &&
    devices.some((device) => device.id === savedAudioConfig.deviceId)
      ? savedAudioConfig.deviceId
      : null) ??
    devices.find((device) => device.status === "online")?.id ??
    devices[0]?.id ??
    "";

  useEffect(() => {
    if (window.location.hash !== "#audio-device-settings") return;

    document
      .getElementById("audio-device-settings")
      ?.scrollIntoView({ behavior: "smooth", block: "start" });

    const url = new URL(window.location.href);
    url.hash = "";
    window.history.replaceState(window.history.state, "", url);
  }, []);

  const selectedDevice = useMemo(
    () =>
      devices.find((device) => device.id === selectedDeviceIdForView) ?? null,
    [devices, selectedDeviceIdForView],
  );

  const handleDeviceChange = (deviceId: string) => {
    setSelectedDeviceId(deviceId);
  };

  const handleRefreshSettings = () => {
    void Promise.all([devicesQuery.refetch(), audioConfigQuery.refetch()]);
  };

  const handleSaveAudioConfig = async (config: AudioSettingsConfig) => {
    setIsSavingAudioConfig(true);

    try {
      const saved = await audioSettingsApi.save(config);
      queryClient.setQueryData(AUDIO_SETTINGS_QUERY_KEY, saved);
      setSelectedDeviceId(saved.deviceId ?? "");
      toast.success(t("settings.lineMapping.saveSuccess"));
    } catch (error) {
      toast.error(t("settings.lineMapping.saveFailed"), {
        description:
          error instanceof Error
            ? error.message
            : t("settings.lineMapping.saveFailedDescription"),
      });
      throw error;
    } finally {
      setIsSavingAudioConfig(false);
    }
  };

  return (
    <div className="flex min-h-0 flex-1 flex-col overflow-hidden">
      <Header
        title={t("pages.settings.title")}
        subtitle={t("pages.settings.subtitle")}
      />

      <main className="min-h-0 flex-1 overflow-auto p-4">
        <div className="mx-auto max-w-6xl space-y-6">
          <SettingsSection
            title={t("onboarding.title")}
            description={t("onboarding.subtitle")}
          >
            <div className="flex flex-col gap-3 rounded-xl border bg-card p-4 sm:flex-row sm:items-center sm:justify-between">
              <div className="space-y-1">
                <h3 className="text-sm font-medium">{t("onboarding.title")}</h3>
                <p className="text-xs text-muted-foreground">
                  {t("onboarding.subtitle")}
                </p>
              </div>
              <Button onClick={onOpenOnboarding}>
                <BookOpen className="size-3.5" />
                {t("onboarding.start")}
              </Button>
            </div>
          </SettingsSection>

          <SettingsSection
            title="Безопасность"
            description="Защита доступа к Audexa"
          >
            <UserManagement />
          </SettingsSection>

          <SettingsSection
            title={t("settings.updates.title")}
            description={t("settings.updates.description")}
          >
            <UpdateSettings />
          </SettingsSection>

          <SettingsSection
            title={t("settings.sections.general.title")}
            description={t("settings.sections.general.description")}
          >
            <div className="grid grid-cols-1 gap-3 xl:grid-cols-2">
              <LanguageSwitcher />
              <ThemeSettings />
            </div>
          </SettingsSection>

          <SettingsSection
            title={t("settings.sections.application.title")}
            description={t("settings.sections.application.description")}
          >
            <div className="grid grid-cols-1 gap-3 xl:grid-cols-2">
              <StartupSettings />
              <LoggingSettings />
            </div>
          </SettingsSection>

          <SettingsSection
            id="audio-device-settings"
            title={t("settings.sections.audio.title")}
            description={t("settings.sections.audio.description")}
          >
            <AudioDeviceSettings
              devices={devices}
              selectedDeviceId={selectedDeviceIdForView}
              onDeviceChange={handleDeviceChange}
              isLoading={devicesQuery.isLoading || audioConfigQuery.isLoading}
              isRefreshing={devicesQuery.isFetching && !devicesQuery.isLoading}
              supported={devicesSupported}
              error={devicesError}
              onRefresh={() => void devicesQuery.refetch()}
            />
          </SettingsSection>

          <SettingsSection
            title={t("settings.sections.outputMapping.title")}
            description={t("settings.sections.outputMapping.description")}
          >
            <LineMappingSettings
              key={JSON.stringify({
                deviceId: selectedDevice?.id ?? null,
                outputIds:
                  selectedDevice?.outputs.map((output) => output.id) ?? [],
                roomIds: rooms.map((room) => room.id),
                savedConfig: savedAudioConfig,
              })}
              rooms={rooms}
              selectedDevice={selectedDevice}
              configuredDevice={
                devices.find(
                  (device) => device.id === savedAudioConfig?.deviceId,
                ) ?? null
              }
              savedConfig={savedAudioConfig}
              isSaving={isSavingAudioConfig}
              backendError={settingsQueryErrorMessage}
              isRefreshing={
                devicesQuery.isFetching || audioConfigQuery.isFetching
              }
              onRefresh={handleRefreshSettings}
              onSave={handleSaveAudioConfig}
            />
          </SettingsSection>
        </div>
      </main>
    </div>
  );
}
