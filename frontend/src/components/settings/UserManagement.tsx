import { useEffect, useState, type SubmitEvent } from "react";
import { apiRequest } from "@/api/client";
import { Button } from "@/components/ui/button";
import { Badge } from "@/components/ui/badge";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import {
  KeyRound,
  LogOut,
  Pencil,
  RefreshCw,
  Save,
  ShieldCheck,
  X,
} from "lucide-react";

type User = {
  id: string;
  username: string;
  displayName: string;
  role: string;
  isActive: boolean;
  createdAtUtc: string;
  lastLoginAtUtc: string | null;
};

const roles = [
  { value: "Administrator", label: "Администратор" },
  { value: "Operator", label: "Оператор" },
  { value: "Viewer", label: "Наблюдатель" },
];

function roleLabel(role: string) {
  return roles.find((item) => item.value === role)?.label ?? role;
}

function formatDate(value: string | null) {
  if (!value) return "Ещё не входил";
  return new Intl.DateTimeFormat("ru-RU", {
    dateStyle: "short",
    timeStyle: "short",
  }).format(new Date(value));
}

export default function UserManagement() {
  const [users, setUsers] = useState<User[]>([]);
  const [editingId, setEditingId] = useState<string | null>(null);
  const [editingName, setEditingName] = useState("");
  const [passwordUserId, setPasswordUserId] = useState<string | null>(null);
  const [newPassword, setNewPassword] = useState("");
  const [message, setMessage] = useState("");
  const [messageType, setMessageType] = useState<"success" | "error">(
    "success",
  );
  const [busy, setBusy] = useState(false);
  const [loading, setLoading] = useState(true);
  const currentUser = (() => {
    try {
      return JSON.parse(
        sessionStorage.getItem("audexa.session.user") ?? "null",
      ) as { role?: string } | null;
    } catch {
      return null;
    }
  })();

  function showError(error: unknown) {
    setMessage(error instanceof Error ? error.message : String(error));
    setMessageType("error");
  }

  async function load() {
    try {
      setUsers(await apiRequest<User[]>("/api/auth/users"));
    } catch (error) {
      showError(error);
    } finally {
      setLoading(false);
    }
  }

  async function reload() {
    setLoading(true);
    await load();
  }

  async function logout() {
    try {
      await apiRequest("/api/auth/logout", { method: "POST" });
    } catch {
      // Clear the local token even if the backend is unavailable.
    }
    sessionStorage.removeItem("audexa.session.token");
    sessionStorage.removeItem("audexa.session.user");
    sessionStorage.removeItem("audexa.session.client");
    window.location.reload();
  }

  useEffect(() => {
    if (currentUser?.role !== "Administrator") return;

    let cancelled = false;
    void apiRequest<User[]>("/api/auth/users")
      .then((loadedUsers) => {
        if (!cancelled) setUsers(loadedUsers);
      })
      .catch((error: unknown) => {
        if (cancelled) return;
        setMessage(error instanceof Error ? error.message : String(error));
        setMessageType("error");
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });

    return () => {
      cancelled = true;
    };
  }, [currentUser?.role]);

  if (currentUser?.role !== "Administrator") return null;

  async function updateUser(
    user: User,
    changes: Partial<Pick<User, "displayName" | "role" | "isActive">>,
  ) {
    setBusy(true);
    setMessage("");
    try {
      await apiRequest(`/api/auth/users/${user.id}`, {
        method: "PUT",
        body: JSON.stringify({
          displayName: changes.displayName ?? user.displayName,
          role: changes.role ?? user.role,
          isActive: changes.isActive ?? user.isActive,
        }),
      });
      setEditingId(null);
      setMessage("Изменения пользователя сохранены.");
      setMessageType("success");
      await reload();
    } catch (error) {
      showError(error);
    } finally {
      setBusy(false);
    }
  }

  async function resetPassword(
    event: SubmitEvent<HTMLFormElement>,
    user: User,
  ) {
    event.preventDefault();
    setBusy(true);
    setMessage("");
    try {
      await apiRequest(`/api/auth/users/${user.id}/password`, {
        method: "PUT",
        body: JSON.stringify({ password: newPassword }),
      });
      setNewPassword("");
      setPasswordUserId(null);
      setMessage(
        `Пароль пользователя ${user.username} изменён. Его активные сессии завершены.`,
      );
      setMessageType("success");
    } catch (error) {
      showError(error);
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="space-y-5 rounded-xl border bg-card p-4">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <div className="flex items-center gap-2">
            <ShieldCheck className="size-4 text-primary" />
            <h3 className="font-medium">Пользователи и доступ</h3>
          </div>
          <p className="mt-1 text-xs text-muted-foreground">
            Создание учётных записей, назначение ролей и управление доступом.
          </p>
        </div>
        <Button variant="outline" size="sm" onClick={() => void logout()}>
          <LogOut className="size-3.5" />
          Выйти
        </Button>
      </div>

      <div className="rounded-lg border border-dashed bg-muted/20 p-3">
        <p className="text-sm font-medium">
          Создание учётных записей временно отключено
        </p>
        <p className="mt-1 text-xs text-muted-foreground">
          Сейчас доступ в Audexa разрешён только администраторам. Первоначальная
          регистрация первого администратора сохранена.
        </p>
      </div>

      {message && (
        <div
          role="status"
          className={`rounded-md border px-3 py-2 text-sm ${
            messageType === "error"
              ? "border-destructive/30 bg-destructive/5 text-destructive"
              : "border-emerald-500/30 bg-emerald-500/5 text-foreground"
          }`}
        >
          {message}
        </div>
      )}

      <div className="space-y-3">
        <div className="flex items-center justify-between">
          <div>
            <h4 className="text-sm font-medium">Учётные записи</h4>
            <p className="text-xs text-muted-foreground">
              {users.length} пользователей
            </p>
          </div>
          <Button
            size="sm"
            variant="ghost"
            disabled={loading}
            onClick={() => void reload()}
          >
            <RefreshCw
              className={`size-3.5 ${loading ? "animate-spin" : ""}`}
            />
            Обновить
          </Button>
        </div>

        {loading && users.length === 0 ? (
          <p className="py-6 text-center text-sm text-muted-foreground">
            Загрузка пользователей…
          </p>
        ) : users.length === 0 ? (
          <p className="py-6 text-center text-sm text-muted-foreground">
            Пользователи не найдены.
          </p>
        ) : (
          <div className="space-y-2">
            {users.map((user) => (
              <div
                key={user.id}
                className={`rounded-lg border p-3 ${!user.isActive ? "opacity-70" : ""}`}
              >
                <div className="flex flex-wrap items-start justify-between gap-3">
                  <div className="min-w-0 flex-1">
                    {editingId === user.id ? (
                      <div className="flex flex-wrap gap-2">
                        <Input
                          autoFocus
                          value={editingName}
                          maxLength={120}
                          onChange={(event) =>
                            setEditingName(event.target.value)
                          }
                          className="h-8 min-w-48 flex-1"
                        />
                        <Button
                          size="sm"
                          disabled={busy || !editingName.trim()}
                          onClick={() =>
                            void updateUser(user, {
                              displayName: editingName.trim(),
                            })
                          }
                        >
                          <Save className="size-3.5" /> Сохранить
                        </Button>
                        <Button
                          size="sm"
                          variant="ghost"
                          onClick={() => setEditingId(null)}
                        >
                          <X className="size-3.5" /> Отмена
                        </Button>
                      </div>
                    ) : (
                      <div className="flex flex-wrap items-center gap-2">
                        <p className="text-sm font-medium">
                          {user.displayName}
                        </p>
                        <Button
                          size="icon-sm"
                          variant="ghost"
                          aria-label="Изменить отображаемое имя"
                          onClick={() => {
                            setEditingId(user.id);
                            setEditingName(user.displayName);
                          }}
                        >
                          <Pencil className="size-3.5" />
                        </Button>
                      </div>
                    )}
                    <p className="text-xs text-muted-foreground">
                      {user.username}
                    </p>
                    <p className="mt-1 text-xs text-muted-foreground">
                      Создан: {formatDate(user.createdAtUtc)} · Последний вход:{" "}
                      {formatDate(user.lastLoginAtUtc)}
                    </p>
                  </div>
                  <div className="flex flex-wrap items-center gap-2">
                    <Badge variant={user.isActive ? "secondary" : "outline"}>
                      {user.isActive ? "Активен" : "Отключён"}
                    </Badge>
                    <select
                      aria-label={`Роль пользователя ${user.username}`}
                      value={user.role}
                      disabled={busy}
                      onChange={(event) =>
                        void updateUser(user, { role: event.target.value })
                      }
                      className="h-8 rounded-md border border-input bg-background px-2 text-xs"
                    >
                      {roles.map((item) => (
                        <option key={item.value} value={item.value}>
                          {item.label}
                        </option>
                      ))}
                    </select>
                  </div>
                </div>

                <div className="mt-3 flex flex-wrap items-center gap-2 border-t pt-3">
                  <Button
                    size="sm"
                    variant="outline"
                    disabled={busy}
                    onClick={() =>
                      void updateUser(user, { isActive: !user.isActive })
                    }
                  >
                    {user.isActive ? "Отключить доступ" : "Включить доступ"}
                  </Button>
                  <Button
                    size="sm"
                    variant="ghost"
                    disabled={busy}
                    onClick={() => {
                      setPasswordUserId(
                        passwordUserId === user.id ? null : user.id,
                      );
                      setNewPassword("");
                    }}
                  >
                    <KeyRound className="size-3.5" /> Сбросить пароль
                  </Button>
                </div>

                {passwordUserId === user.id && (
                  <form
                    onSubmit={(event) => void resetPassword(event, user)}
                    className="mt-3 flex flex-wrap items-end gap-2 rounded-md bg-muted/40 p-3"
                  >
                    <div className="min-w-48 flex-1 space-y-1.5">
                      <Label htmlFor={`reset-password-${user.id}`}>
                        Новый пароль
                      </Label>
                      <Input
                        id={`reset-password-${user.id}`}
                        type="password"
                        required
                        minLength={12}
                        maxLength={128}
                        autoComplete="new-password"
                        value={newPassword}
                        onChange={(event) => setNewPassword(event.target.value)}
                        placeholder="Минимум 12 символов"
                      />
                    </div>
                    <Button
                      type="submit"
                      size="sm"
                      disabled={busy || newPassword.length < 12}
                    >
                      {busy ? "Сохранение…" : "Установить пароль"}
                    </Button>
                    <Button
                      size="sm"
                      type="button"
                      variant="ghost"
                      onClick={() => {
                        setPasswordUserId(null);
                        setNewPassword("");
                      }}
                    >
                      Отмена
                    </Button>
                  </form>
                )}
                <p className="mt-2 text-[11px] text-muted-foreground">
                  Роль: {roleLabel(user.role)}. Изменение роли или отключение
                  пользователя завершает его активные сессии.
                </p>
              </div>
            ))}
          </div>
        )}
      </div>
    </div>
  );
}
