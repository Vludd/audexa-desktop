import { useEffect, useState, type SubmitEvent } from "react"
import { apiRequest } from "@/api/client"
import { Button } from "@/components/ui/button"

type User = { id: string; username: string; displayName: string; role: string; isActive: boolean; createdAtUtc: string }
const roles = [
  { value: "Administrator", label: "Администратор" },
  { value: "Operator", label: "Оператор" },
  { value: "Viewer", label: "Наблюдатель" },
]
export default function UserManagement() {
  const [users, setUsers] = useState<User[]>([])
  const [username, setUsername] = useState("")
  const [displayName, setDisplayName] = useState("")
  const [password, setPassword] = useState("")
  const [role, setRole] = useState("Operator")
  const [message, setMessage] = useState("")
  const [busy, setBusy] = useState(false)
  async function load() { setUsers(await apiRequest<User[]>("/api/auth/users")) }
  async function logout() {
    try { await apiRequest("/api/auth/logout", { method: "POST" }) } catch { /* local session is cleared regardless */ }
    sessionStorage.removeItem("audexa.session.token")
    sessionStorage.removeItem("audexa.session.user")
    window.location.reload()
  }
  useEffect(() => { void load().catch(e => setMessage(String(e))) }, [])
  async function create(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault(); setBusy(true); setMessage("")
    try {
      await apiRequest("/api/auth/users", { method: "POST", body: JSON.stringify({ username, displayName, password, role }) })
      setUsername(""); setDisplayName(""); setPassword(""); await load(); setMessage("Пользователь создан.")
    } catch(e) { setMessage(e instanceof Error ? e.message : String(e)) }
    finally { setBusy(false) }
  }
  async function update(user: User, nextRole: string, isActive: boolean) {
    try { await apiRequest(`/api/auth/users/${user.id}`, { method: "PUT", body: JSON.stringify({ displayName: user.displayName, role: nextRole, isActive }) }); await load() }
    catch(e) { setMessage(e instanceof Error ? e.message : String(e)) }
  }
  return <div className="space-y-5 rounded-xl border bg-card p-4">
    <div className="flex items-start justify-between gap-3"><div><h3 className="font-medium">Пользователи</h3><p className="text-xs text-muted-foreground">Создание учётных записей и назначение предустановленных ролей.</p></div><Button variant="outline" size="sm" onClick={()=>void logout()}>Выйти</Button></div>
    <form onSubmit={create} className="grid gap-2 md:grid-cols-2">
      <input required minLength={3} value={username} onChange={e=>setUsername(e.target.value)} placeholder="Логин" className="h-10 rounded-md border bg-background px-3 text-sm"/>
      <input required value={displayName} onChange={e=>setDisplayName(e.target.value)} placeholder="Отображаемое имя" className="h-10 rounded-md border bg-background px-3 text-sm"/>
      <input required minLength={12} maxLength={128} type="password" value={password} onChange={e=>setPassword(e.target.value)} placeholder="Пароль (минимум 12 символов)" className="h-10 rounded-md border bg-background px-3 text-sm"/>
      <select value={role} onChange={e=>setRole(e.target.value)} className="h-10 rounded-md border bg-background px-3 text-sm">{roles.map(r=><option key={r.value} value={r.value}>{r.label}</option>)}</select>
      <div className="md:col-span-2"><Button disabled={busy || password.length < 12}> {busy ? "Создание…" : "Создать пользователя"}</Button></div>
    </form>
    {message && <p className="text-sm text-muted-foreground">{message}</p>}
    <div className="divide-y">{users.map(user=><div key={user.id} className="flex flex-wrap items-center gap-3 py-3">
      <div className="min-w-40 flex-1"><p className="text-sm font-medium">{user.displayName}</p><p className="text-xs text-muted-foreground">{user.username} · {user.isActive ? "Активен" : "Отключён"}</p></div>
      <select value={user.role} onChange={e=>void update(user,e.target.value,user.isActive)} className="h-9 rounded-md border bg-background px-2 text-sm">{roles.map(r=><option key={r.value} value={r.value}>{r.label}</option>)}</select>
      <Button size="sm" variant="outline" onClick={()=>void update(user,user.role,!user.isActive)}>{user.isActive ? "Отключить" : "Включить"}</Button>
    </div>)}</div>
  </div>
}
