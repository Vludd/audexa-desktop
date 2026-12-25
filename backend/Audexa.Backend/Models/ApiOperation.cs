namespace Audexa.Backend.Models;

public sealed class ApiOperation
{
    public Guid Id { get; set; }
    public Guid IntegrationId { get; set; }
    public ApiIntegration Integration { get; set; } = null!;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Method { get; set; } = "GET";
    public string PathTemplate { get; set; } = "/";
    public string HeadersJson { get; set; } = "{}";
    public string? BodyTemplateJson { get; set; }
    public int? TimeoutMs { get; set; }
    public bool IsEnabled { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
