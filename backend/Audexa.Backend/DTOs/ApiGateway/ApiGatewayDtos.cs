using System.Text.Json;

namespace Audexa.Backend.DTOs.ApiGateway;

public sealed record ApiIntegrationDto(
    Guid Id, string Name, string BaseUrl, string? Description, bool IsEnabled,
    int TimeoutMs, DateTime CreatedAt, DateTime UpdatedAt, int OperationsCount);

public sealed record CreateApiIntegrationRequest(
    string Name, string BaseUrl, string? Description = null, bool IsEnabled = true, int TimeoutMs = 5000);

public sealed record UpdateApiIntegrationRequest(
    string Name, string BaseUrl, string? Description, bool IsEnabled, int TimeoutMs);

public sealed record ApiOperationDto(
    Guid Id, Guid IntegrationId, string Name, string? Description, string Method,
    string PathTemplate, string HeadersJson, string? BodyTemplateJson,
    int? TimeoutMs, bool IsEnabled, DateTime CreatedAt, DateTime UpdatedAt);

public sealed record CreateApiOperationRequest(
    string Name, string? Description, string Method, string PathTemplate,
    string? HeadersJson = null, string? BodyTemplateJson = null,
    int? TimeoutMs = null, bool IsEnabled = true);

public sealed record UpdateApiOperationRequest(
    string Name, string? Description, string Method, string PathTemplate,
    string? HeadersJson, string? BodyTemplateJson, int? TimeoutMs, bool IsEnabled);

public sealed record ExecuteApiOperationRequest(
    Dictionary<string, JsonElement>? Parameters = null);

public sealed record ApiExecutionResult(
    bool Success, int? StatusCode, long DurationMs, string? ResponseBody, string? Error);
