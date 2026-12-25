using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Audexa.Backend.DTOs.ApiGateway;
using Audexa.Backend.Models;

namespace Audexa.Backend.Services.ApiGateway;

public sealed class ApiRequestExecutor(IHttpClientFactory httpClientFactory, ILogger<ApiRequestExecutor> logger)
{
    private const int MaxResponseBytes = 1_048_576;
    private static readonly HashSet<string> BlockedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Content-Length", "Connection", "Transfer-Encoding", "Proxy-Authorization", "Proxy-Connection",
        "Authorization", "Cookie", "Set-Cookie"
    };

    public async Task<ApiExecutionResult> ExecuteAsync(
        ApiIntegration integration, ApiOperation operation,
        IReadOnlyDictionary<string, JsonElement>? parameters,
        CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            if (!integration.IsEnabled || !operation.IsEnabled)
                throw new ApiGatewayException("OPERATION_DISABLED", "Integration or operation is disabled.");

            ApiRequestValidator.ValidateRelativePath(operation.PathTemplate);
            var values = parameters ?? new Dictionary<string, JsonElement>();
            var path = RenderText(operation.PathTemplate, values, encodeValues: true);
            var baseUri = new Uri(integration.BaseUrl.TrimEnd('/') + "/", UriKind.Absolute);
            var requestUri = new Uri(baseUri, path.TrimStart('/'));
            if (!string.Equals(requestUri.Scheme, baseUri.Scheme, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(requestUri.Host, baseUri.Host, StringComparison.OrdinalIgnoreCase) ||
                requestUri.Port != baseUri.Port)
                throw new ApiGatewayException("INVALID_REQUEST_URI", "Rendered request path cannot change the integration host.");

            using var request = new HttpRequestMessage(new HttpMethod(operation.Method), requestUri);
            if (!string.IsNullOrWhiteSpace(operation.BodyTemplateJson))
            {
                var renderedBody = RenderJson(operation.BodyTemplateJson, values);
                request.Content = new StringContent(renderedBody, Encoding.UTF8, "application/json");
            }

            var headers = JsonSerializer.Deserialize<Dictionary<string, string>>(operation.HeadersJson) ?? [];
            foreach (var (name, rawValue) in headers)
            {
                if (BlockedHeaders.Contains(name))
                    throw new ApiGatewayException("INVALID_HEADER", $"Header '{name}' is not allowed.");
                var value = RenderText(rawValue, values, encodeValues: false);
                if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                {
                    request.Content ??= new StringContent(string.Empty);
                    request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(value);
                }
                else if (!request.Headers.TryAddWithoutValidation(name, value))
                {
                    request.Content ??= new StringContent(string.Empty);
                    request.Content.Headers.TryAddWithoutValidation(name, value);
                }
            }

            var timeout = operation.TimeoutMs ?? integration.TimeoutMs;
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(timeout));
            using var client = httpClientFactory.CreateClient("ApiGateway");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
            if (response.Content.Headers.ContentLength is long length && length > MaxResponseBytes)
                throw new ApiGatewayException("RESPONSE_TOO_LARGE", "External API response exceeds the 1 MB limit.");

            await using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token);
            using var memory = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer, timeoutCts.Token)) > 0)
            {
                if (memory.Length + read > MaxResponseBytes)
                    throw new ApiGatewayException("RESPONSE_TOO_LARGE", "External API response exceeds the 1 MB limit.");
                memory.Write(buffer, 0, read);
            }
            var responseBody = Encoding.UTF8.GetString(memory.ToArray());
            stopwatch.Stop();
            return new ApiExecutionResult(response.IsSuccessStatusCode, (int)response.StatusCode,
                stopwatch.ElapsedMilliseconds, responseBody,
                response.IsSuccessStatusCode ? null : $"External API returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            stopwatch.Stop();
            return new ApiExecutionResult(false, null, stopwatch.ElapsedMilliseconds, null, "External API request timed out.");
        }
        catch (ApiGatewayException ex)
        {
            stopwatch.Stop();
            return new ApiExecutionResult(false, null, stopwatch.ElapsedMilliseconds, null, ex.Message);
        }
        catch (HttpRequestException ex)
        {
            stopwatch.Stop();
            logger.LogWarning(ex, "External API request failed for integration {IntegrationId}, operation {OperationId}.", integration.Id, operation.Id);
            return new ApiExecutionResult(false, null, stopwatch.ElapsedMilliseconds, null, "External API is unavailable or the connection failed.");
        }
        catch (JsonException ex)
        {
            stopwatch.Stop();
            logger.LogWarning(ex, "Invalid JSON in API operation {OperationId}.", operation.Id);
            return new ApiExecutionResult(false, null, stopwatch.ElapsedMilliseconds, null, "API operation contains invalid JSON configuration.");
        }
        catch (FormatException ex)
        {
            stopwatch.Stop();
            logger.LogWarning(ex, "Invalid header configuration in API operation {OperationId}.", operation.Id);
            return new ApiExecutionResult(false, null, stopwatch.ElapsedMilliseconds, null, "API operation contains an invalid header value.");
        }
    }

    private static string RenderText(string template, IReadOnlyDictionary<string, JsonElement> parameters, bool encodeValues)
    {
        return Regex.Replace(template, @"\{\{([a-zA-Z0-9_.-]+)\}\}", match =>
        {
            if (!parameters.TryGetValue(match.Groups[1].Value, out var value))
                throw new ApiGatewayException("MISSING_PARAMETER", $"Required parameter '{match.Groups[1].Value}' was not provided.");
            var text = value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.GetRawText();
            return encodeValues ? Uri.EscapeDataString(text) : text;
        });
    }

    private static string RenderJson(string template, IReadOnlyDictionary<string, JsonElement> parameters)
    {
        var node = JsonNode.Parse(template);
        RenderNode(node, parameters);
        return node?.ToJsonString() ?? "null";
    }

    private static void RenderNode(JsonNode? node, IReadOnlyDictionary<string, JsonElement> parameters)
    {
        if (node is JsonObject obj)
        {
            foreach (var pair in obj.ToList())
            {
                if (pair.Value is JsonObject or JsonArray)
                {
                    RenderNode(pair.Value, parameters);
                    continue;
                }
                if (pair.Value is JsonValue value && value.TryGetValue<string>(out var text) && text is not null)
                    obj[pair.Key] = ResolveJsonValue(text, parameters);
            }
        }
        else if (node is JsonArray array)
        {
            for (var index = 0; index < array.Count; index++)
            {
                var item = array[index];
                if (item is JsonObject or JsonArray)
                    RenderNode(item, parameters);
                else if (item is JsonValue value && value.TryGetValue<string>(out var text) && text is not null)
                    array[index] = ResolveJsonValue(text, parameters);
            }
        }
    }

    private static JsonNode? ResolveJsonValue(string text, IReadOnlyDictionary<string, JsonElement> parameters)
    {
        var exact = Regex.Match(text, @"^\{\{([a-zA-Z0-9_.-]+)\}\}$");
        if (exact.Success)
        {
            if (!parameters.TryGetValue(exact.Groups[1].Value, out var parameter))
                throw new ApiGatewayException("MISSING_PARAMETER", $"Required parameter '{exact.Groups[1].Value}' was not provided.");
            return JsonNode.Parse(parameter.GetRawText());
        }

        return JsonValue.Create(RenderText(text, parameters, encodeValues: false));
    }

}
