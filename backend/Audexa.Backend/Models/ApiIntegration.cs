namespace Audexa.Backend.Models;

public sealed class ApiIntegration
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsEnabled { get; set; } = true;
    public int TimeoutMs { get; set; } = 5000;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public ICollection<ApiOperation> Operations { get; set; } = new List<ApiOperation>();
}
