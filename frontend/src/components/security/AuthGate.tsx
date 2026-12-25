import { useEffect, useState, type ReactNode, type SubmitEvent } from "react";
import { ShieldCheck, LogIn } from "lucide-react";
import { API_BASE_URL, AUTH_SESSION_EXPIRED_EVENT } from "@/api/client";
import { t } from "@/i18n";

const TOKEN_KEY = "audexa.session.token";
const USER_KEY = "audexa.session.user";
const CLIENT_KEY = "audexa.session.client";
type User = {
  id: string;
  username: string;
  displayName: string;
  role: string;
  isActive: boolean;
};
function getClientId() {
  let id = sessionStorage.getItem(CLIENT_KEY);
  if (!id) {
    id = crypto.randomUUID();
    sessionStorage.setItem(CLIENT_KEY, id);
  }
  return id;
}
async function jsonRequest(path: string, body?: unknown) {
  const response = await fetch(`${API_BASE_URL}${path}`, {
    method: body === undefined ? "GET" : "POST",
    headers: body === undefined ? {} : { "Content-Type": "application/json" },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  const data = await response.json().catch(() => ({}));
  if (!response.ok) throw new Error(data.message || `HTTP ${response.status}`);
  return data;
}
export default function AuthGate({ children }: { children: ReactNode }) {
  const isDesktop = window.location.hostname === "appassets.audexa";
  const isLocalDevelopment =
    import.meta.env.DEV &&
    ["localhost", "127.0.0.1", "[::1]"].includes(window.location.hostname);
  const [hasUsers, setHasUsers] = useState<boolean | null>(null);
  const [user, setUser] = useState<User | null>(null);
  const [mode, setMode] = useState<"login" | "bootstrap">("login");
  const [username, setUsername] = useState("");
  const [displayName, setDisplayName] = useState("");
  const [password, setPassword] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  useEffect(() => {
    let cancelled = false;
    void (async () => {
      const status = await jsonRequest("/api/auth/status");
      if (cancelled) return;
      setHasUsers(status.hasUsers);
      const token = sessionStorage.getItem(TOKEN_KEY);
      if (token) {
        const response = await fetch(`${API_BASE_URL}/api/auth/me`, {
          headers: { Authorization: `Bearer ${token}` },
        });
        if (response.ok) {
          const current = (await response.json()) as User;
          if (!cancelled) {
            setUser(current);
            sessionStorage.setItem(USER_KEY, JSON.stringify(current));
            return;
          }
        }
        sessionStorage.removeItem(TOKEN_KEY);
        sessionStorage.removeItem(USER_KEY);
      }
      if (!status.hasUsers && (isDesktop || isLocalDevelopment)) {
        setMode("bootstrap");
      }
    })().catch((e) => {
      if (!cancelled) setError(e instanceof Error ? e.message : String(e));
    });
    return () => {
      cancelled = true;
    };
  }, [isDesktop, isLocalDevelopment]);

  useEffect(() => {
    const handleSessionExpired = () => setUser(null);
    window.addEventListener(AUTH_SESSION_EXPIRED_EVENT, handleSessionExpired);
    return () =>
      window.removeEventListener(
        AUTH_SESSION_EXPIRED_EVENT,
        handleSessionExpired,
      );
  }, []);

  async function submit(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault();
    setBusy(true);
    setError("");
    try {
      const path =
        mode === "bootstrap" ? "/api/auth/bootstrap" : "/api/auth/login";
      const body =
        mode === "bootstrap"
          ? { username, displayName, password }
          : { username, password, clientId: getClientId() };
      const data = await jsonRequest(path, body);
      sessionStorage.setItem(TOKEN_KEY, data.token);
      sessionStorage.setItem(USER_KEY, JSON.stringify(data.user));
      setUser(data.user);
      setPassword("");
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  }

  if (user) return <>{children}</>;
  if (hasUsers === null)
    return (
      <div className="flex min-h-screen items-center justify-center text-muted-foreground">
        {t("auth.connecting")}
      </div>
    );

  const bootstrapAllowed = !hasUsers && (isDesktop || isLocalDevelopment);
  return (
    <div className="flex min-h-screen items-center justify-center bg-background px-4">
      <form
        onSubmit={submit}
        className="w-full max-w-md rounded-2xl border border-border bg-card p-8 shadow-xl"
      >
        <div className="mb-6 flex h-12 w-12 items-center justify-center rounded-xl bg-primary/10 text-primary">
          {bootstrapAllowed ? <ShieldCheck size={24} /> : <LogIn size={24} />}
        </div>
        <h1 className="text-2xl font-semibold">
          {bootstrapAllowed
            ? t("auth.setupTitle")
            : t("auth.loginTitle")}
        </h1>
        <p className="mt-2 text-sm text-muted-foreground">
          {bootstrapAllowed
            ? t("auth.setupDescription")
            : hasUsers
              ? t("auth.loginDescription")
              : t("auth.noUsersDescription")}
        </p>
        {(bootstrapAllowed || hasUsers) && (
          <>
            {bootstrapAllowed && (
              <input
                required
                value={displayName}
                onChange={(e) => setDisplayName(e.target.value)}
                placeholder={t("auth.displayName")}
                className="mt-5 h-11 w-full rounded-lg border bg-background px-3"
              />
            )}
            <input
              required
              autoFocus
              value={username}
              onChange={(e) => setUsername(e.target.value)}
              placeholder={t("auth.username")}
              autoComplete="username"
              className="mt-4 h-11 w-full rounded-lg border bg-background px-3"
            />
            <input
              required
              minLength={8}
              maxLength={128}
              type="password"
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              placeholder={t("auth.passwordPlaceholder", { min: 8 })}
              autoComplete={
                bootstrapAllowed ? "new-password" : "current-password"
              }
              className="mt-3 h-11 w-full rounded-lg border bg-background px-3"
            />
            {error && <p className="mt-3 text-sm text-destructive">{error}</p>}
            <button
              disabled={
                busy ||
                !username ||
                password.length < 8 ||
                (bootstrapAllowed && !displayName)
              }
              className="mt-5 h-11 w-full rounded-lg bg-primary font-medium text-primary-foreground disabled:opacity-50"
            >
              {busy
                ? t("auth.checking")
                : bootstrapAllowed
                  ? t("auth.createAdmin")
                  : t("auth.login")}
            </button>
          </>
        )}
        {!bootstrapAllowed && !hasUsers && (
          <p className="mt-4 text-sm text-muted-foreground">
            {t("auth.adminCreatedRefresh")}
          </p>
        )}
      </form>
    </div>
  );
}
