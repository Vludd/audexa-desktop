import { apiRequest } from "@/api/client";

export interface ApiIntegration {
  id: string;
  name: string;
  baseUrl: string;
  description: string | null;
  isEnabled: boolean;
  timeoutMs: number;
  createdAt: string;
  updatedAt: string;
  operationsCount: number;
}

export interface ApiOperation {
  id: string;
  integrationId: string;
  name: string;
  description: string | null;
  method: string;
  pathTemplate: string;
  headersJson: string;
  bodyTemplateJson: string | null;
  timeoutMs: number | null;
  isEnabled: boolean;
  createdAt: string;
  updatedAt: string;
}

export interface ApiExecutionResult {
  success: boolean;
  statusCode: number | null;
  durationMs: number;
  responseBody: string | null;
  error: string | null;
}

export const integrationsApi = {
  list: () => apiRequest<ApiIntegration[]>("/api/integrations"),
  create: (data: Partial<ApiIntegration>) =>
    apiRequest<ApiIntegration>("/api/integrations", {
      method: "POST",
      body: JSON.stringify(data),
    }),
  update: (id: string, data: Partial<ApiIntegration>) =>
    apiRequest<ApiIntegration>(`/api/integrations/${id}`, {
      method: "PUT",
      body: JSON.stringify(data),
    }),
  remove: (id: string) =>
    apiRequest<void>(`/api/integrations/${id}`, { method: "DELETE" }),
  operations: (id: string) =>
    apiRequest<ApiOperation[]>(`/api/integrations/${id}/operations`),
  createOperation: (id: string, data: Partial<ApiOperation>) =>
    apiRequest<ApiOperation>(`/api/integrations/${id}/operations`, {
      method: "POST",
      body: JSON.stringify(data),
    }),
  updateOperation: (id: string, data: Partial<ApiOperation>) =>
    apiRequest<ApiOperation>(`/api/integrations/operations/${id}`, {
      method: "PUT",
      body: JSON.stringify(data),
    }),
  removeOperation: (id: string) =>
    apiRequest<void>(`/api/integrations/operations/${id}`, {
      method: "DELETE",
    }),
  execute: (id: string, parameters: Record<string, unknown>) =>
    apiRequest<ApiExecutionResult>(`/api/operations/${id}/execute`, {
      method: "POST",
      body: JSON.stringify({ parameters }),
    }),
};
