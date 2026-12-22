import { apiRequest } from "@/api/client"

export interface AudioOutputMapping {
  roomId: string
  outputId: string | null
}

export interface TranslationRouteConfig {
  id?: string
  languageCode: "ru" | "kk" | "en"
  name: string
  transmitterName: string
  rfChannel: string | null
  outputId: string
  isEnabled: boolean
}

export interface AudioSettingsConfig {
  version: 1
  deviceId: string | null
  mappings: AudioOutputMapping[]
  /** Legacy single-output route retained for existing scenario compatibility. */
  translationOutputId: string | null
  translationRoutes?: TranslationRouteConfig[]
}

export const audioSettingsApi = {
  async get(): Promise<AudioSettingsConfig> {
    return apiRequest<AudioSettingsConfig>(
      "/api/settings/audio",
    )
  },

  async save(
    config: AudioSettingsConfig,
  ): Promise<AudioSettingsConfig> {
    return apiRequest<AudioSettingsConfig>(
      "/api/settings/audio",
      {
        method: "PUT",
        body: JSON.stringify(config),
      },
    )
  },
}