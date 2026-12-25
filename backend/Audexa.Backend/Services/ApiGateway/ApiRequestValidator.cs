using System.Text.Json;

namespace Audexa.Backend.Services.ApiGateway;

public sealed class ApiRequestValidator
{
    private static readonly HashSet<string> AllowedMethods = new(StringComparer.OrdinalIgnoreCase)
        { "GET", "POST", "PUT", "PATCH", "DELETE" };

    public void ValidateIntegration(string name, string baseUrl, int timeoutMs)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 200)
            throw new ApiGatewayException("INVALID_INTEGRATION", "Integration name is required and must not exceed 200 characters.");
        if (!Uri.TryCreate(baseUrl?.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new ApiGatewayException("INVALID_BASE_URL", "BaseUrl must be an absolute HTTP or HTTPS URL without credentials, query or fragment.");
        if (timeoutMs is < 250 or > 120000)
            throw new ApiGatewayException("INVALID_TIMEOUT", "TimeoutMs must be between 250 and 120000.");
    }

    public void ValidateOperation(string name, string method, string path, string? headersJson, string? bodyJson, int? timeoutMs)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 200)
            throw new ApiGatewayException("INVALID_OPERATION", "Operation name is required and must not exceed 200 characters.");
        if (!AllowedMethods.Contains(method ?? string.Empty))
            throw new ApiGatewayException("INVALID_METHOD", "Only GET, POST, PUT, PATCH and DELETE are supported.");
        ValidateRelativePath(path);
        ValidateJsonObject(headersJson ?? "{}", "HeadersJson");
        if (!string.IsNullOrWhiteSpace(bodyJson))
        {
            try { using var doc = JsonDocument.Parse(bodyJson); }
            catch (JsonException ex) { throw new ApiGatewayException("INVALID_BODY_JSON", $"BodyTemplateJson is not valid JSON: {ex.Message}"); }
        }
        if (timeoutMs.HasValue && (timeoutMs.Value < 250 || timeoutMs.Value > 120000))
            throw new ApiGatewayException("INVALID_TIMEOUT", "Operation TimeoutMs must be between 250 and 120000.");
    }

    public static void ValidateRelativePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 2048 || !path.StartsWith('/') ||
            path.StartsWith("//", StringComparison.Ordinal) || path.Contains('\\') ||
            path.Contains("://", StringComparison.Ordinal) ||
            path.Split('/', StringSplitOptions.RemoveEmptyEntries).Any(segment => segment is "." or ".."))
            throw new ApiGatewayException("INVALID_PATH", "PathTemplate must be a relative path beginning with '/' and cannot contain an absolute URL or traversal segments.");
    }

    private static void ValidateJsonObject(string json, string field)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new ApiGatewayException("INVALID_JSON_OBJECT", $"{field} must be a JSON object.");
            if (field == "HeadersJson" && doc.RootElement.EnumerateObject().Any(x => x.Value.ValueKind != JsonValueKind.String))
                throw new ApiGatewayException("INVALID_HEADERS", "Every header value must be a string.");
        }
        catch (JsonException ex) { throw new ApiGatewayException("INVALID_JSON_OBJECT", $"{field} is not valid JSON: {ex.Message}"); }
    }
}
