import { useEffect, useState, type SubmitEvent } from "react";
import { apiRequest } from "@/api/client";
import { Button } from "@/components/ui/button";
import { Badge } from "@/components/ui/badge";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { t, useLocale, type Locale } from "@/i18n";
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
  { value: "Administrator", labelKey: "userManagement.roles.administrator" },
  { value: "Operator", labelKey: "userManagement.roles.operator" },
  { value: "Viewer", labelKey: "userManagement.roles.viewer" },
] as const;

function roleLabel(role: string) {
  const item = roles.find((candidate) => candidate.value === role);
  return item ? t(item.labelKey) : role;
}

function formatDate(value: string | null, locale: Locale) {
  if (!value) return t("userManagement.neverLoggedIn");
  const dateLocale =
    locale === "en" ? "en-US" : locale === "kz" ? "kk-KZ" : "ru-RU";
  return new Intl.DateTimeFormat(dateLocale, {
    dateStyle: "short",
    timeStyle: "short",
  }).format(new Date(value));
}

export default function UserManagement() {
  const { locale } = useLocale();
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
    if (!user.isActive && changes.isActive !== true) return;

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
      if (changes.isActive === false) {
        setPasswordUserId(null);
        setNewPassword("");
      }
      setMessage(t("userManagement.userUpdated"));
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
    if (!user.isActive) return;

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
        t("userManagement.passwordChanged", { username: user.username }),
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
            <h3 className="font-medium">{t("userManagement.title")}</h3>
          </div>
          <p className="mt-1 text-xs text-muted-foreground">
            {t("userManagement.description")}
          </p>
        </div>
        <Button variant="outline" size="sm" onClick={() => void logout()}>
          <LogOut className="size-3.5" />
          {t("userManagement.logout")}
        </Button>
      </div>

      <div className="rounded-lg border border-dashed bg-muted/20 p-3">
        <p className="text-sm font-medium">
          {t("userManagement.creationDisabledTitle")}
        </p>
        <p className="mt-1 text-xs text-muted-foreground">
          {t("userManagement.creationDisabledDescription")}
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
            <h4 className="text-sm font-medium">
              {t("userManagement.accounts")}
            </h4>
            <p className="text-xs text-muted-foreground">
              {t("userManagement.count", { count: users.length })}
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
            {t("userManagement.refresh")}
          </Button>
        </div>

        {loading && users.length === 0 ? (
          <p className="py-6 text-center text-sm text-muted-foreground">
            {t("userManagement.loading")}
          </p>
        ) : users.length === 0 ? (
          <p className="py-6 text-center text-sm text-muted-foreground">
            {t("userManagement.empty")}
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
                    {editingId === user.id && user.isActive ? (
                      <div className="flex flex-wrap gap-2">
                        <Input
                          autoFocus
                          disabled={busy || !user.isActive}
                          value={editingName}
                          maxLength={120}
                          onChange={(event) =>
                            setEditingName(event.target.value)
                          }
                          className="h-8 min-w-48 flex-1"
                        />
                        <Button
                          size="sm"
                          disabled={
                            busy || !user.isActive || !editingName.trim()
                          }
                          onClick={() =>
                            void updateUser(user, {
                              displayName: editingName.trim(),
                            })
                          }
                        >
                          <Save className="size-3.5" />{" "}
                          {t("userManagement.save")}
                        </Button>
                        <Button
                          size="sm"
                          variant="ghost"
                          disabled={busy || !user.isActive}
                          onClick={() => setEditingId(null)}
                        >
                          <X className="size-3.5" /> {t("userManagement.cancel")}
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
                          aria-label={t("userManagement.editDisplayName")}
                          disabled={busy || !user.isActive}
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
                      {t("userManagement.created", {
                        date: formatDate(user.createdAtUtc, locale),
                      })}{" "}
                      ·{" "}
                      {t("userManagement.lastLogin", {
                        date: formatDate(user.lastLoginAtUtc, locale),
                      })}
                    </p>
                  </div>
                  <div className="flex flex-wrap items-center gap-2">
                    <Badge variant={user.isActive ? "secondary" : "outline"}>
                      {user.isActive
                        ? t("userManagement.active")
                        : t("userManagement.inactive")}
                    </Badge>
                    <select
                      aria-label={t("userManagement.roleForUser", {
                        username: user.username,
                      })}
                      value={user.role}
                      disabled={busy || !user.isActive}
                      onChange={(event) =>
                        void updateUser(user, { role: event.target.value })
                      }
                      className="h-8 rounded-md border border-input bg-background px-2 text-xs"
                    >
                      {roles.map((item) => (
                        <option key={item.value} value={item.value}>
                          {t(item.labelKey)}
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
                    onClick={() => {
                      setEditingId(null);
                      setPasswordUserId(null);
                      setNewPassword("");
                      void updateUser(user, { isActive: !user.isActive });
                    }}
                  >
                    {user.isActive
                      ? t("userManagement.disableAccess")
                      : t("userManagement.enableAccess")}
                  </Button>
                  <Button
                    size="sm"
                    variant="ghost"
                    disabled={busy || !user.isActive}
                    onClick={() => {
                      setPasswordUserId(
                        passwordUserId === user.id ? null : user.id,
                      );
                      setNewPassword("");
                    }}
                  >
                    <KeyRound className="size-3.5" />{" "}
                    {t("userManagement.resetPassword")}
                  </Button>
                </div>

                {passwordUserId === user.id && user.isActive && (
                  <form
                    onSubmit={(event) => void resetPassword(event, user)}
                    className="mt-3 flex flex-wrap items-end gap-2 rounded-md bg-muted/40 p-3"
                  >
                    <div className="min-w-48 flex-1 space-y-1.5">
                      <Label htmlFor={`reset-password-${user.id}`}>
                        {t("userManagement.newPassword")}
                      </Label>
                      <Input
                        id={`reset-password-${user.id}`}
                        type="password"
                        required
                        minLength={8}
                        maxLength={128}
                        autoComplete="new-password"
                        value={newPassword}
                        onChange={(event) => setNewPassword(event.target.value)}
                        placeholder={t("userManagement.passwordMinLength")}
                      />
                    </div>
                    <Button
                      type="submit"
                      size="sm"
                      disabled={busy || newPassword.length < 8}
                    >
                      {busy
                        ? t("userManagement.saving")
                        : t("userManagement.setPassword")}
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
                      {t("userManagement.cancel")}
                    </Button>
                  </form>
                )}
                <p className="mt-2 text-[11px] text-muted-foreground">
                  {t("userManagement.role", { role: roleLabel(user.role) })}{" "}
                  {t("userManagement.accessChangeNotice")}
                </p>
              </div>
            ))}
          </div>
        )}
      </div>
    </div>
  );
}
