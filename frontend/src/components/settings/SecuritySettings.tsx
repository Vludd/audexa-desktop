import { useState, type SubmitEvent } from "react"
import { LockKeyhole } from "lucide-react"
import { API_BASE_URL } from "@/api/client"
import { Button } from "@/components/ui/button"

export default function SecuritySettings() {
  const [currentPin, setCurrentPin] = useState("")
  const [newPin, setNewPin] = useState("")
  const [confirmPin, setConfirmPin] = useState("")
  const [message, setMessage] = useState("")
  const [busy, setBusy] = useState(false)

  async function changePin(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault()
    setMessage("")
    if (newPin.length < 4 || newPin.length > 12 || !/^\d+$/.test(newPin)) {
      setMessage("Новый PIN должен содержать от 4 до 12 цифр.")
      return
    }
    if (newPin !== confirmPin) {
      setMessage("PIN-коды не совпадают.")
      return
    }
    setBusy(true)
    try {
      const token = sessionStorage.getItem("audexa.session.token")
      const response = await fetch(`${API_BASE_URL}/api/security/change-pin`, {
        method: "POST",
        headers: { "Content-Type": "application/json", Authorization: `Bearer ${token ?? ""}` },
        body: JSON.stringify({ currentPin, newPin }),
      })
      const body = await response.json().catch(() => ({}))
      if (!response.ok) throw new Error(body.message || "Не удалось изменить PIN.")
      setCurrentPin(""); setNewPin(""); setConfirmPin("")
      sessionStorage.removeItem("audexa.session.token")
      setMessage("PIN изменён. Выполните вход с новым PIN.")
      window.setTimeout(() => window.location.reload(), 900)
    } catch (error) {
      setMessage(error instanceof Error ? error.message : String(error))
    } finally { setBusy(false) }
  }

  return (
    <form onSubmit={changePin} className="rounded-xl border bg-card p-4">
      <div className="mb-4 flex items-center gap-2">
        <LockKeyhole className="size-4 text-muted-foreground" />
        <div>
          <h3 className="text-sm font-medium">PIN-код приложения</h3>
          <p className="text-xs text-muted-foreground">Изменение общего PIN для Desktop и Web.</p>
        </div>
      </div>
      <div className="grid gap-3 sm:grid-cols-3">
        <input type="password" inputMode="numeric" autoComplete="current-password" value={currentPin} onChange={e => setCurrentPin(e.target.value.replace(/\D/g, "").slice(0,12))} placeholder="Текущий PIN" className="h-10 rounded-md border bg-background px-3 text-sm" />
        <input type="password" inputMode="numeric" autoComplete="new-password" value={newPin} onChange={e => setNewPin(e.target.value.replace(/\D/g, "").slice(0,12))} placeholder="Новый PIN" className="h-10 rounded-md border bg-background px-3 text-sm" />
        <input type="password" inputMode="numeric" autoComplete="new-password" value={confirmPin} onChange={e => setConfirmPin(e.target.value.replace(/\D/g, "").slice(0,12))} placeholder="Повторите PIN" className="h-10 rounded-md border bg-background px-3 text-sm" />
      </div>
      {message && <p className="mt-3 text-xs text-muted-foreground">{message}</p>}
      <Button type="submit" disabled={busy || !currentPin || !newPin || !confirmPin} className="mt-4">
        {busy ? "Сохранение…" : "Изменить PIN"}
      </Button>
    </form>
  )
}
