import { useCallback, useEffect, useState, type ReactNode, type SubmitEvent } from "react"
import { LockKeyhole, ShieldCheck } from "lucide-react"
import { API_BASE_URL } from "@/api/client"

const TOKEN_KEY = "audexa.session.token"
const CLIENT_KEY = "audexa.session.client"

function clientId() {
  let id = sessionStorage.getItem(CLIENT_KEY)
  if (!id) {
    id = crypto.randomUUID()
    sessionStorage.setItem(CLIENT_KEY, id)
  }
  return id
}

type SecurityStatus = { isConfigured: boolean }
type SecurityState = { configured: boolean; unlocked: boolean }

export default function AuthGate({ children }: { children: ReactNode }) {
  const [configured, setConfigured] = useState<boolean | null>(null)
  const [unlocked, setUnlocked] = useState(false)
  const [pin, setPin] = useState("")
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState("")

  const loadSecurityState = useCallback(async (): Promise<SecurityState> => {
    const response = await fetch(`${API_BASE_URL}/api/security/status`)
    if (!response.ok) throw new Error("Не удалось проверить состояние защиты.")
    const status = await response.json() as SecurityStatus
    const token = sessionStorage.getItem(TOKEN_KEY)
    if (status.isConfigured && token) {
      const check = await fetch(`${API_BASE_URL}/api/security/session`, {
        headers: { Authorization: `Bearer ${token}` },
      })
      return { configured: status.isConfigured, unlocked: check.ok }
    }
    return { configured: status.isConfigured, unlocked: !status.isConfigured }
  }, [])

  useEffect(() => {
    let cancelled = false
    void loadSecurityState().then(state => {
      if (cancelled) return
      setConfigured(state.configured)
      setUnlocked(state.unlocked)
    }).catch(e => {
      if (!cancelled) setError(e instanceof Error ? e.message : String(e))
    })
    return () => { cancelled = true }
  }, [loadSecurityState])

  async function submit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault()
    setBusy(true)
    setError("")
    try {
      const endpoint = configured ? "unlock" : "setup"
      const response = await fetch(`${API_BASE_URL}/api/security/${endpoint}`, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(configured ? { pin, clientId: clientId() } : { pin }),
      })
      const body = await response.json().catch(() => ({}))
      if (!response.ok) throw new Error(body.message || "Операция не выполнена.")
      if (configured) sessionStorage.setItem(TOKEN_KEY, body.token)
      else {
        const state = await loadSecurityState()
        setConfigured(state.configured)
        setUnlocked(state.unlocked)
        const unlock = await fetch(`${API_BASE_URL}/api/security/unlock`, {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ pin, clientId: clientId() }),
        })
        const session = await unlock.json()
        if (!unlock.ok) throw new Error(session.message || "Не удалось открыть сессию.")
        sessionStorage.setItem(TOKEN_KEY, session.token)
      }
      setPin("")
      setUnlocked(true)
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e))
    } finally {
      setBusy(false)
    }
  }

  if (configured === null) return <div className="flex h-screen items-center justify-center bg-background text-muted-foreground">Подключение к Audexa…</div>
  if (!configured || !unlocked) return (
    <div className="flex min-h-screen items-center justify-center bg-background px-4">
      <form onSubmit={submit} className="w-full max-w-sm rounded-2xl border border-border bg-card p-8 shadow-xl">
        <div className="mb-6 flex h-12 w-12 items-center justify-center rounded-xl bg-primary/10 text-primary">
          {configured ? <LockKeyhole size={24} /> : <ShieldCheck size={24} />}
        </div>
        <h1 className="text-2xl font-semibold">{configured ? "Audexa заблокирована" : "Настройка защиты Audexa"}</h1>
        <p className="mt-2 text-sm text-muted-foreground">
          {configured ? "Введите PIN-код, чтобы продолжить." : "Создайте PIN-код из 4–12 цифр для защиты приложения."}
        </p>
        <input autoFocus inputMode="numeric" pattern="[0-9]*" maxLength={12} minLength={4}
          type="password" value={pin} onChange={e => setPin(e.target.value.replace(/\D/g, ""))}
          placeholder="PIN-код" className="mt-6 h-12 w-full rounded-lg border border-input bg-background px-4 text-center text-xl tracking-[0.5em] outline-none focus:ring-2 focus:ring-ring" />
        {error && <p className="mt-3 text-sm text-destructive">{error}</p>}
        <button disabled={busy || pin.length < 4} className="mt-5 h-11 w-full rounded-lg bg-primary font-medium text-primary-foreground disabled:opacity-50">
          {busy ? "Проверка…" : configured ? "Разблокировать" : "Установить PIN"}
        </button>
      </form>
    </div>
  )
  return <>{children}</>
}
