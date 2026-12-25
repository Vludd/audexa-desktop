import { useEffect, useMemo, useState } from "react";
import {
  Activity,
  Cable,
  ChevronRight,
  Code2,
  Plus,
  RefreshCw,
  Save,
  Trash2,
  X,
} from "lucide-react";
import Header from "@/components/Header";
import { Button } from "@/components/ui/button";
import ConfirmDialog from "@/components/ui/confirm-dialog";
import { Input } from "@/components/ui/input";
import { useConfirm } from "@/hooks/useConfirm";
import { t } from "@/i18n";
import {
  integrationsApi,
  type ApiExecutionResult,
  type ApiIntegration,
  type ApiOperation,
} from "@/api/integrations";

const METHODS = ["GET", "POST", "PUT", "PATCH", "DELETE"];
const fieldClass = "grid gap-1.5 text-xs font-medium text-muted-foreground";
const areaClass =
  "min-h-24 w-full rounded-lg border border-input bg-background px-3 py-2 font-mono text-xs text-foreground outline-none focus-visible:ring-2 focus-visible:ring-ring";

export default function Integrations() {
  const [items, setItems] = useState<ApiIntegration[]>([]);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [operations, setOperations] = useState<ApiOperation[]>([]);
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [editingIntegration, setEditingIntegration] = useState(false);
  const [editingIntegrationId, setEditingIntegrationId] = useState<
    string | null
  >(null);
  const [editingOperation, setEditingOperation] = useState(false);
  const [integrationDraft, setIntegrationDraft] = useState({
    name: "",
    baseUrl: "http://",
    description: "",
    isEnabled: true,
    timeoutMs: 5000,
  });
  const [operationDraft, setOperationDraft] = useState({
    name: "",
    description: "",
    method: "GET",
    pathTemplate: "/",
    headersJson: "{}",
    bodyTemplateJson: "",
    timeoutMs: "",
    isEnabled: true,
  });
  const [parametersText, setParametersText] = useState("{}");
  const [result, setResult] = useState<ApiExecutionResult | null>(null);
  const [selectedOperationId, setSelectedOperationId] = useState<string | null>(
    null,
  );
  const confirmation = useConfirm();

  const selected = useMemo(
    () => items.find((x) => x.id === selectedId) ?? null,
    [items, selectedId],
  );
  const selectedOperation = useMemo(
    () => operations.find((x) => x.id === selectedOperationId) ?? null,
    [operations, selectedOperationId],
  );

  async function loadIntegrations(preferredId?: string) {
    try {
      const data = await integrationsApi.list();
      setItems(data);
      const nextId = preferredId ?? selectedId ?? data[0]?.id ?? null;
      setSelectedId(
        nextId && data.some((x) => x.id === nextId)
          ? nextId
          : (data[0]?.id ?? null),
      );
    } catch (e) {
      setError(messageOf(e));
    } finally {
      setLoading(false);
    }
  }

  function refreshIntegrations(preferredId?: string) {
    setLoading(true);
    setError(null);
    void loadIntegrations(preferredId);
  }

  async function loadOperations(id: string) {
    try {
      setOperations(await integrationsApi.operations(id));
      setSelectedOperationId(null);
      setResult(null);
    } catch (e) {
      setError(messageOf(e));
      setOperations([]);
    }
  }

  useEffect(() => {
    let active = true;
    integrationsApi
      .list()
      .then((data) => {
        if (!active) return;
        setItems(data);
        setSelectedId(data[0]?.id ?? null);
      })
      .catch((e) => {
        if (active) setError(messageOf(e));
      })
      .finally(() => {
        if (active) setLoading(false);
      });
    return () => {
      active = false;
    };
  }, []);
  useEffect(() => {
    if (!selectedId) return;
    let active = true;
    integrationsApi
      .operations(selectedId)
      .then((data) => {
        if (!active) return;
        setOperations(data);
        setSelectedOperationId(null);
        setResult(null);
      })
      .catch((e) => {
        if (!active) return;
        setError(messageOf(e));
        setOperations([]);
      });
    return () => {
      active = false;
    };
  }, [selectedId]);

  function messageOf(e: unknown) {
    return e instanceof Error ? e.message : String(e);
  }
  function openNewIntegration() {
    setIntegrationDraft({
      name: "",
      baseUrl: "http://",
      description: "",
      isEnabled: true,
      timeoutMs: 5000,
    });
    setEditingIntegrationId(null);
    setEditingIntegration(true);
  }
  function openEditIntegration() {
    if (!selected) return;
    setIntegrationDraft({
      name: selected.name,
      baseUrl: selected.baseUrl,
      description: selected.description ?? "",
      isEnabled: selected.isEnabled,
      timeoutMs: selected.timeoutMs,
    });
    setEditingIntegrationId(selected.id);
    setEditingIntegration(true);
  }
  function openNewOperation() {
    setSelectedOperationId(null);
    setResult(null);
    setOperationDraft({
      name: "",
      description: "",
      method: "GET",
      pathTemplate: "/",
      headersJson: "{}",
      bodyTemplateJson: "",
      timeoutMs: "",
      isEnabled: true,
    });
    setEditingOperation(true);
  }
  function openEditOperation(op: ApiOperation) {
    setSelectedOperationId(op.id);
    setResult(null);
    setOperationDraft({
      name: op.name,
      description: op.description ?? "",
      method: op.method,
      pathTemplate: op.pathTemplate,
      headersJson: op.headersJson || "{}",
      bodyTemplateJson: op.bodyTemplateJson ?? "",
      timeoutMs: op.timeoutMs?.toString() ?? "",
      isEnabled: op.isEnabled,
    });
    setEditingOperation(true);
  }

  async function saveIntegration(event: React.FormEvent) {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const payload = {
        ...integrationDraft,
        name: integrationDraft.name.trim(),
        baseUrl: integrationDraft.baseUrl.trim(),
        description: integrationDraft.description.trim() || null,
      };
      const saved = editingIntegrationId
        ? await integrationsApi.update(editingIntegrationId, payload)
        : await integrationsApi.create(payload);
      setEditingIntegration(false);
      refreshIntegrations(saved.id);
    } catch (e) {
      setError(messageOf(e));
    } finally {
      setBusy(false);
    }
  }

  async function saveOperation(event: React.FormEvent) {
    event.preventDefault();
    if (!selected) return;
    setBusy(true);
    setError(null);
    try {
      JSON.parse(operationDraft.headersJson || "{}");
      if (operationDraft.bodyTemplateJson.trim())
        JSON.parse(operationDraft.bodyTemplateJson);
      const payload = {
        ...operationDraft,
        description: operationDraft.description.trim() || null,
        headersJson: operationDraft.headersJson || "{}",
        bodyTemplateJson: operationDraft.bodyTemplateJson.trim() || null,
        timeoutMs: operationDraft.timeoutMs
          ? Number(operationDraft.timeoutMs)
          : null,
      };
      if (selectedOperationId)
        await integrationsApi.updateOperation(selectedOperationId, payload);
      else await integrationsApi.createOperation(selected.id, payload);
      setEditingOperation(false);
      await loadOperations(selected.id);
    } catch (e) {
      setError(messageOf(e));
    } finally {
      setBusy(false);
    }
  }

  function deleteIntegration() {
    if (!selected || busy) return;
    const integration = selected;
    confirmation.confirm({
      title: t("integrations.deleteIntegrationConfirm.title"),
      description: t("integrations.deleteIntegrationConfirm.description", {
        name: integration.name,
      }),
      confirmLabel: t("common.delete"),
      cancelLabel: t("common.cancel"),
      variant: "destructive",
      onConfirm: async () => {
        setBusy(true);
        setError(null);
        try {
          await integrationsApi.remove(integration.id);
          setSelectedId(null);
          refreshIntegrations();
        } catch (e) {
          setError(messageOf(e));
        } finally {
          setBusy(false);
        }
      },
    });
  }
  function deleteOperation(op: ApiOperation) {
    const integrationId = selectedId;
    if (!integrationId || busy) return;
    confirmation.confirm({
      title: t("integrations.deleteOperationConfirm.title"),
      description: t("integrations.deleteOperationConfirm.description", {
        name: op.name,
      }),
      confirmLabel: t("common.delete"),
      cancelLabel: t("common.cancel"),
      variant: "destructive",
      onConfirm: async () => {
        setBusy(true);
        setError(null);
        try {
          await integrationsApi.removeOperation(op.id);
          await loadOperations(integrationId);
        } catch (e) {
          setError(messageOf(e));
        } finally {
          setBusy(false);
        }
      },
    });
  }
  async function executeOperation() {
    if (!selectedOperation) return;
    setBusy(true);
    setError(null);
    setResult(null);
    try {
      const parsed: unknown = JSON.parse(parametersText || "{}");
      if (!parsed || typeof parsed !== "object" || Array.isArray(parsed))
        throw new Error(t("integrations.parametersMustBeObject"));
      setResult(
        await integrationsApi.execute(
          selectedOperation.id,
          parsed as Record<string, unknown>,
        ),
      );
    } catch (e) {
      setError(messageOf(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="flex min-h-0 flex-1 flex-col overflow-hidden">
      <Header
        title={t("pages.integrations.title")}
        subtitle={t("pages.integrations.subtitle")}
      />
      <main className="min-h-0 flex-1 overflow-y-auto p-4 lg:p-5">
        <div className="mx-auto grid max-w-[1500px] gap-4 xl:grid-cols-[320px_minmax(0,1fr)]">
          <section className="min-w-0 rounded-xl border bg-card">
            <div className="flex items-center justify-between border-b p-3">
              <div>
                <h2 className="text-sm font-semibold">
                  {t("integrations.connections")}
                </h2>
                <p className="text-xs text-muted-foreground">
                  {t("integrations.count", { count: items.length })}
                </p>
              </div>
              <div className="flex gap-1">
                <Button
                  size="icon"
                  variant="ghost"
                  onClick={() => refreshIntegrations()}
                  title={t("integrations.refresh")}
                >
                  <RefreshCw className="size-4" />
                </Button>
                <Button
                  size="icon"
                  onClick={openNewIntegration}
                  title={t("integrations.add")}
                >
                  <Plus className="size-4" />
                </Button>
              </div>
            </div>
            <div className="space-y-1 p-2">
              {loading ? (
                <p className="p-4 text-sm text-muted-foreground">
                  {t("integrations.loading")}
                </p>
              ) : items.length === 0 ? (
                <div className="p-5 text-center">
                  <Cable className="mx-auto mb-2 size-7 text-muted-foreground" />
                  <p className="text-sm font-medium">
                    {t("integrations.emptyTitle")}
                  </p>
                  <p className="mt-1 text-xs text-muted-foreground">
                    {t("integrations.emptyDescription")}
                  </p>
                  <Button
                    className="mt-3"
                    size="sm"
                    onClick={openNewIntegration}
                  >
                    <Plus className="size-3.5" />
                    {t("integrations.addIntegration")}
                  </Button>
                </div>
              ) : (
                items.map((item) => (
                  <button
                    key={item.id}
                    onClick={() => {
                      setSelectedId(item.id);
                      setEditingIntegration(false);
                      setEditingOperation(false);
                    }}
                    className={`flex w-full items-center gap-3 rounded-lg p-3 text-left transition-colors ${selectedId === item.id ? "bg-primary/10 text-foreground" : "hover:bg-muted"}`}
                  >
                    <span className="flex size-9 shrink-0 items-center justify-center rounded-lg border bg-background">
                      <Cable className="size-4" />
                    </span>
                    <span className="min-w-0 flex-1">
                      <span className="block truncate text-sm font-medium">
                        {item.name}
                      </span>
                      <span className="block truncate text-xs text-muted-foreground">
                        {item.baseUrl}
                      </span>
                    </span>
                    <span
                      className={`size-2 rounded-full ${item.isEnabled ? "bg-emerald-500" : "bg-muted-foreground/40"}`}
                    />
                    <ChevronRight className="size-4 text-muted-foreground" />
                  </button>
                ))
              )}
            </div>
          </section>

          <section className="min-w-0 space-y-4">
            {error && (
              <div className="flex items-start justify-between gap-3 rounded-lg border border-destructive/30 bg-destructive/5 px-3 py-2 text-sm text-destructive">
                <span>{error}</span>
                <button onClick={() => setError(null)}>
                  <X className="size-4" />
                </button>
              </div>
            )}
            {editingIntegration ? (
              <form
                onSubmit={saveIntegration}
                className="space-y-3 rounded-xl border bg-card p-4"
              >
                <div className="flex items-center justify-between">
                  <h2 className="font-semibold">
                    {editingIntegrationId
                      ? t("integrations.editIntegration")
                      : t("integrations.newIntegration")}
                  </h2>
                  <Button
                    size="icon"
                    variant="ghost"
                    type="button"
                    onClick={() => setEditingIntegration(false)}
                  >
                    <X className="size-4" />
                  </Button>
                </div>
                <div className="grid gap-3 md:grid-cols-2">
                  <label className={fieldClass}>
                    {t("integrations.name")}
                    <Input
                      required
                      value={integrationDraft.name}
                      onChange={(e) =>
                        setIntegrationDraft((v) => ({
                          ...v,
                          name: e.target.value,
                        }))
                      }
                      placeholder="Museum Node-RED"
                    />
                  </label>
                  <label className={fieldClass}>
                    {t("integrations.baseUrl")}
                    <Input
                      required
                      value={integrationDraft.baseUrl}
                      onChange={(e) =>
                        setIntegrationDraft((v) => ({
                          ...v,
                          baseUrl: e.target.value,
                        }))
                      }
                      placeholder="http://192.168.1.100:1880"
                    />
                  </label>
                  <label className={fieldClass}>
                    {t("integrations.defaultTimeout")}
                    <Input
                      type="number"
                      min={250}
                      max={120000}
                      value={integrationDraft.timeoutMs}
                      onChange={(e) =>
                        setIntegrationDraft((v) => ({
                          ...v,
                          timeoutMs: Number(e.target.value),
                        }))
                      }
                    />
                  </label>
                  <label className="flex items-center gap-2 self-end pb-2 text-sm">
                    <input
                      type="checkbox"
                      checked={integrationDraft.isEnabled}
                      onChange={(e) =>
                        setIntegrationDraft((v) => ({
                          ...v,
                          isEnabled: e.target.checked,
                        }))
                      }
                    />
                    {t("integrations.integrationEnabled")}
                  </label>
                </div>
                <label className={fieldClass}>
                  {t("integrations.description")}
                  <Input
                    value={integrationDraft.description}
                    onChange={(e) =>
                      setIntegrationDraft((v) => ({
                        ...v,
                        description: e.target.value,
                      }))
                    }
                    placeholder={t("integrations.descriptionPlaceholder")}
                  />
                </label>
                <div className="flex justify-end gap-2">
                  <Button
                    type="button"
                    variant="outline"
                    onClick={() => setEditingIntegration(false)}
                  >
                    {t("integrations.cancel")}
                  </Button>
                  <Button type="submit" disabled={busy}>
                    <Save className="size-4" />
                    {t("integrations.save")}
                  </Button>
                </div>
              </form>
            ) : selected ? (
              <>
                <div className="flex flex-wrap items-start justify-between gap-3 rounded-xl border bg-card p-4">
                  <div className="min-w-0">
                    <div className="flex items-center gap-2">
                      <h2 className="truncate text-base font-semibold">
                        {selected.name}
                      </h2>
                      <span
                        className={`rounded-full px-2 py-0.5 text-[10px] font-semibold ${selected.isEnabled ? "bg-emerald-500/10 text-emerald-600" : "bg-muted text-muted-foreground"}`}
                      >
                        {selected.isEnabled
                          ? t("integrations.enabled")
                          : t("integrations.disabled")}
                      </span>
                    </div>
                    <p className="mt-1 break-all font-mono text-xs text-muted-foreground">
                      {selected.baseUrl}
                    </p>
                    {selected.description && (
                      <p className="mt-2 text-sm text-muted-foreground">
                        {selected.description}
                      </p>
                    )}
                    <p className="mt-2 text-xs text-muted-foreground">
                      {t("integrations.timeout", {
                        timeout: selected.timeoutMs,
                      })}{" "}
                      ·{" "}
                      {t("integrations.operationCount", {
                        count: operations.length,
                      })}
                    </p>
                  </div>
                  <div className="flex gap-2">
                    <Button
                      variant="outline"
                      size="sm"
                      onClick={openEditIntegration}
                    >
                      {t("integrations.edit")}
                    </Button>
                    <Button
                      variant="destructive"
                      size="sm"
                      onClick={() => void deleteIntegration()}
                      disabled={busy}
                    >
                      <Trash2 className="size-3.5" />
                      {t("integrations.delete")}
                    </Button>
                  </div>
                </div>
                <div className="rounded-xl border bg-card">
                  <div className="flex items-center justify-between border-b p-3">
                    <div>
                      <h3 className="text-sm font-semibold">
                        {t("integrations.apiOperations")}
                      </h3>
                      <p className="text-xs text-muted-foreground">
                        {t("integrations.operationsDescription")}
                      </p>
                    </div>
                    <Button size="sm" onClick={openNewOperation}>
                      <Plus className="size-3.5" />
                      {t("integrations.addOperation")}
                    </Button>
                  </div>
                  <div className="divide-y">
                    {operations.length === 0 ? (
                      <p className="p-6 text-center text-sm text-muted-foreground">
                        {t("integrations.noOperations")}
                      </p>
                    ) : (
                      operations.map((op) => (
                        <div
                          key={op.id}
                          className={`flex flex-wrap items-center gap-3 p-3 ${selectedOperationId === op.id ? "bg-primary/5" : ""}`}
                        >
                          <span className="w-16 rounded-md bg-muted px-2 py-1 text-center font-mono text-[10px] font-bold">
                            {op.method}
                          </span>
                          <button
                            className="min-w-0 flex-1 text-left"
                            onClick={() => {
                              setSelectedOperationId(op.id);
                              setEditingOperation(false);
                              setResult(null);
                            }}
                          >
                            <span className="block truncate text-sm font-medium">
                              {op.name}
                            </span>
                            <span className="block truncate font-mono text-xs text-muted-foreground">
                              {op.pathTemplate}
                            </span>
                          </button>
                          <span
                            className={`size-2 rounded-full ${op.isEnabled ? "bg-emerald-500" : "bg-muted-foreground/40"}`}
                            title={
                              op.isEnabled
                                ? t("integrations.enabled")
                                : t("integrations.disabled")
                            }
                          />
                          <Button
                            size="sm"
                            variant="outline"
                            onClick={() => openEditOperation(op)}
                          >
                            {t("integrations.edit")}
                          </Button>
                          <Button
                            size="icon"
                            variant="ghost"
                            onClick={() => void deleteOperation(op)}
                            title={t("integrations.delete")}
                          >
                            <Trash2 className="size-4 text-destructive" />
                          </Button>
                        </div>
                      ))
                    )}
                  </div>
                </div>
                {editingOperation && (
                  <form
                    onSubmit={saveOperation}
                    className="space-y-3 rounded-xl border bg-card p-4"
                  >
                    <div className="flex items-center justify-between">
                      <h3 className="font-semibold">
                        {selectedOperationId
                          ? t("integrations.editOperation")
                          : t("integrations.newOperation")}
                      </h3>
                      <Button
                        type="button"
                        size="icon"
                        variant="ghost"
                        onClick={() => setEditingOperation(false)}
                      >
                        <X className="size-4" />
                      </Button>
                    </div>
                    <div className="grid gap-3 md:grid-cols-[1fr_120px_1fr]">
                      <label className={fieldClass}>
                        {t("integrations.name")}
                        <Input
                          required
                          value={operationDraft.name}
                          onChange={(e) =>
                            setOperationDraft((v) => ({
                              ...v,
                              name: e.target.value,
                            }))
                          }
                          placeholder={t(
                            "integrations.operationNamePlaceholder",
                          )}
                        />
                      </label>
                      <label className={fieldClass}>
                        {t("integrations.method")}
                        <select
                          className="h-8 rounded-lg border bg-background px-2 text-sm text-foreground"
                          value={operationDraft.method}
                          onChange={(e) =>
                            setOperationDraft((v) => ({
                              ...v,
                              method: e.target.value,
                            }))
                          }
                        >
                          {METHODS.map((m) => (
                            <option key={m}>{m}</option>
                          ))}
                        </select>
                      </label>
                      <label className={fieldClass}>
                        {t("integrations.pathTemplate")}
                        <Input
                          required
                          value={operationDraft.pathTemplate}
                          onChange={(e) =>
                            setOperationDraft((v) => ({
                              ...v,
                              pathTemplate: e.target.value,
                            }))
                          }
                          placeholder="/action/getStatus/"
                        />
                      </label>
                    </div>
                    <label className={fieldClass}>
                      {t("integrations.description")}
                      <Input
                        value={operationDraft.description}
                        onChange={(e) =>
                          setOperationDraft((v) => ({
                            ...v,
                            description: e.target.value,
                          }))
                        }
                      />
                    </label>
                    <div className="grid gap-3 md:grid-cols-2">
                      <label className={fieldClass}>
                        {t("integrations.headersJson")}
                        <textarea
                          className={areaClass}
                          value={operationDraft.headersJson}
                          onChange={(e) =>
                            setOperationDraft((v) => ({
                              ...v,
                              headersJson: e.target.value,
                            }))
                          }
                        />
                      </label>
                      <label className={fieldClass}>
                        {t("integrations.bodyTemplateJson")}
                        <textarea
                          className={areaClass}
                          value={operationDraft.bodyTemplateJson}
                          onChange={(e) =>
                            setOperationDraft((v) => ({
                              ...v,
                              bodyTemplateJson: e.target.value,
                            }))
                          }
                          placeholder={'{\n  "value": "{{value}}"\n}'}
                        />
                      </label>
                    </div>
                    <div className="grid gap-3 md:grid-cols-2">
                      <label className={fieldClass}>
                        {t("integrations.operationTimeout")}
                        <Input
                          type="number"
                          min={250}
                          max={120000}
                          value={operationDraft.timeoutMs}
                          onChange={(e) =>
                            setOperationDraft((v) => ({
                              ...v,
                              timeoutMs: e.target.value,
                            }))
                          }
                          placeholder={t("integrations.integrationDefault")}
                        />
                      </label>
                      <label className="flex items-center gap-2 self-end pb-2 text-sm">
                        <input
                          type="checkbox"
                          checked={operationDraft.isEnabled}
                          onChange={(e) =>
                            setOperationDraft((v) => ({
                              ...v,
                              isEnabled: e.target.checked,
                            }))
                          }
                        />
                        {t("integrations.operationEnabled")}
                      </label>
                    </div>
                    <div className="flex justify-end gap-2">
                      <Button
                        type="button"
                        variant="outline"
                        onClick={() => setEditingOperation(false)}
                      >
                        {t("integrations.cancel")}
                      </Button>
                      <Button type="submit" disabled={busy}>
                        <Save className="size-4" />
                        {t("integrations.saveOperation")}
                      </Button>
                    </div>
                  </form>
                )}
                {selectedOperation && !editingOperation && (
                  <div className="space-y-3 rounded-xl border bg-card p-4">
                    <div className="flex items-center justify-between gap-2">
                      <div>
                        <h3 className="text-sm font-semibold">
                          {t("integrations.testOperation", {
                            name: selectedOperation.name,
                          })}
                        </h3>
                        <p className="text-xs text-muted-foreground">
                          {t("integrations.currentSession")}
                        </p>
                      </div>
                      <Activity className="size-5 text-muted-foreground" />
                    </div>
                    <label className={fieldClass}>
                      {t("integrations.parameters")}
                      <textarea
                        className={areaClass}
                        value={parametersText}
                        onChange={(e) => setParametersText(e.target.value)}
                        placeholder="{}"
                      />
                    </label>
                    <div className="flex flex-wrap items-center justify-between gap-2">
                      <p className="max-w-xl text-xs text-amber-600">
                        {t("integrations.requestWarning")}{" "}
                        <code>{"{{param}}"}</code>.
                      </p>
                      <Button
                        onClick={() => void executeOperation()}
                        disabled={
                          busy ||
                          !selectedOperation.isEnabled ||
                          !selected.isEnabled
                        }
                      >
                        <Code2 className="size-4" />
                        {busy
                          ? t("integrations.executing")
                          : t("integrations.execute")}
                      </Button>
                    </div>
                    {result && (
                      <div className="space-y-2 rounded-lg border p-3">
                        <div className="flex flex-wrap items-center gap-2">
                          <span
                            className={`rounded-md px-2 py-1 text-xs font-bold ${result.success ? "bg-emerald-500/10 text-emerald-600" : "bg-destructive/10 text-destructive"}`}
                          >
                            {result.success
                              ? t("integrations.success")
                              : t("integrations.error")}
                          </span>
                          <span className="font-mono text-xs">
                            HTTP {result.statusCode ?? "—"}
                          </span>
                          <span className="text-xs text-muted-foreground">
                            {t("integrations.duration", {
                              duration: result.durationMs,
                            })}
                          </span>
                        </div>
                        {result.error && (
                          <p className="text-sm text-destructive">
                            {result.error}
                          </p>
                        )}
                        <pre className="max-h-72 overflow-auto whitespace-pre-wrap break-all rounded-md bg-muted p-3 text-xs">
                          {result.responseBody ||
                            t("integrations.emptyResponse")}
                        </pre>
                      </div>
                    )}
                  </div>
                )}
              </>
            ) : (
              <div className="flex min-h-64 flex-col items-center justify-center rounded-xl border border-dashed bg-card/50 p-8 text-center">
                <Cable className="mb-3 size-8 text-muted-foreground" />
                <h2 className="text-sm font-semibold">
                  {t("integrations.chooseIntegration")}
                </h2>
                <p className="mt-1 max-w-sm text-xs text-muted-foreground">
                  {t("integrations.chooseIntegrationDescription")}
                </p>
              </div>
            )}
          </section>
        </div>
      </main>
      <ConfirmDialog
        open={confirmation.open}
        onOpenChange={(open) => {
          if (!open) confirmation.close();
        }}
        title={confirmation.options?.title ?? ""}
        description={confirmation.options?.description}
        confirmLabel={confirmation.options?.confirmLabel}
        cancelLabel={confirmation.options?.cancelLabel}
        variant={confirmation.options?.variant}
        loading={confirmation.loading}
        onConfirm={confirmation.handleConfirm}
      />
    </div>
  );
}
