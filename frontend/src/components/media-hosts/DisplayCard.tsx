import { MonitorCheck, MonitorOff } from "lucide-react"

import type { DisplayDevice } from "@/api/mediaHosts"
import { t } from "@/i18n"

interface Props {
  display: DisplayDevice
  selected: boolean
  onSelectedChange: (displayKey: string, selected: boolean) => void
  disabled?: boolean
  previewUrl?: string | null
  previewError?: string | null
}

export default function DisplayCard({
  display,
  selected,
  onSelectedChange,
  disabled = false,
  previewUrl = null,
  previewError = null,
}: Props) {
  const displayNumber = display.displayKey.match(/DISPLAY(\d+)/i)?.[1]
  const displayLabel = displayNumber
    ? `${t("mediaHosts.display")} ${displayNumber}`
    : display.displayKey

  return (
    <div
      className={[
        "flex min-w-0 cursor-pointer flex-col items-stretch gap-3 rounded-lg border bg-card p-3 transition-colors",
        selected ? "border-primary/50 bg-primary/5" : "hover:bg-muted/40",
        disabled ? "cursor-not-allowed opacity-60" : "",
      ].join(" ")}
    >
      <div className="flex aspect-video w-full items-center justify-center overflow-hidden rounded-md bg-neutral-950">
        {previewUrl ? (
          <img src={previewUrl} alt={`${displayLabel} preview`} className="size-full object-contain" />
        ) : (
          <span className="px-3 text-center text-[11px] text-muted-foreground">
            {previewError || t("mediaHosts.previewNotLoaded")}
          </span>
        )}
      </div>
      <div className="flex min-w-0 items-center gap-3">
      <input
        type="checkbox"
        checked={selected}
        disabled={disabled}
        onChange={(event) => onSelectedChange(display.displayKey, event.target.checked)}
        className="size-4 shrink-0 accent-primary"
        aria-label={`${displayLabel}: ${display.friendlyName || display.deviceName}`}
      />
      <div className="flex size-9 shrink-0 items-center justify-center rounded-md bg-muted">
        {display.isPrimary ? (
          <MonitorCheck className="size-4 text-primary" />
        ) : (
          <MonitorOff className="size-4 text-muted-foreground" />
        )}
      </div>
      <div className="min-w-0 flex-1">
        <div className="flex min-w-0 items-center gap-2">
          <p className="truncate text-xs font-semibold">{displayLabel}</p>
          {display.isPrimary && (
            <span className="shrink-0 rounded bg-primary/10 px-1.5 py-0.5 text-[10px] font-medium text-primary">
              {t("mediaHosts.primary")}
            </span>
          )}
        </div>
        <p className="mt-0.5 truncate text-[11px] text-muted-foreground">
          {display.friendlyName || display.deviceName}
        </p>
        <p className="mt-0.5 text-[11px] text-muted-foreground">
          {display.width} × {display.height}
          {display.refreshRate > 0 ? ` · ${display.refreshRate} Hz` : ""}
        </p>
      </div>
      <span className={[
        "shrink-0 rounded px-2 py-1 text-[10px] font-medium",
        selected ? "bg-primary/10 text-primary" : "bg-muted text-muted-foreground",
      ].join(" ")}>
        {selected ? t("mediaHosts.selected") : t("mediaHosts.notSelected")}
      </span>
      </div>
    </div>
  )
}
