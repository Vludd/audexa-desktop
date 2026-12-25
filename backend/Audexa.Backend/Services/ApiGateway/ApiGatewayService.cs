using Audexa.Backend.Data;
using Audexa.Backend.DTOs.ApiGateway;
using Audexa.Backend.Models;
using Microsoft.EntityFrameworkCore;

namespace Audexa.Backend.Services.ApiGateway;

public sealed class ApiGatewayService(AppDbContext db, ApiRequestValidator validator)
{
    public async Task<IReadOnlyList<ApiIntegrationDto>> GetIntegrationsAsync(CancellationToken ct) =>
        await db.ApiIntegrations.AsNoTracking().OrderBy(x => x.Name)
            .Select(x => new ApiIntegrationDto(x.Id, x.Name, x.BaseUrl, x.Description, x.IsEnabled,
                x.TimeoutMs, x.CreatedAt, x.UpdatedAt, x.Operations.Count))
            .ToListAsync(ct);

    public async Task<ApiIntegrationDto?> GetIntegrationAsync(Guid id, CancellationToken ct)
    {
        var x = await db.ApiIntegrations.AsNoTracking().Include(x => x.Operations).FirstOrDefaultAsync(x => x.Id == id, ct);
        return x is null ? null : ToDto(x);
    }

    public async Task<ApiIntegrationDto> CreateIntegrationAsync(CreateApiIntegrationRequest request, CancellationToken ct)
    {
        validator.ValidateIntegration(request.Name, request.BaseUrl, request.TimeoutMs);
        var now = DateTime.UtcNow;
        var entity = new ApiIntegration { Id = Guid.NewGuid(), Name = request.Name.Trim(), BaseUrl = NormalizeBaseUrl(request.BaseUrl),
            Description = Clean(request.Description), IsEnabled = request.IsEnabled, TimeoutMs = request.TimeoutMs, CreatedAt = now, UpdatedAt = now };
        db.ApiIntegrations.Add(entity);
        await db.SaveChangesAsync(ct);
        return ToDto(entity);
    }

    public async Task<ApiIntegrationDto?> UpdateIntegrationAsync(Guid id, UpdateApiIntegrationRequest request, CancellationToken ct)
    {
        validator.ValidateIntegration(request.Name, request.BaseUrl, request.TimeoutMs);
        var entity = await db.ApiIntegrations.Include(x => x.Operations).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (entity is null) return null;
        entity.Name = request.Name.Trim(); entity.BaseUrl = NormalizeBaseUrl(request.BaseUrl);
        entity.Description = Clean(request.Description); entity.IsEnabled = request.IsEnabled;
        entity.TimeoutMs = request.TimeoutMs; entity.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return ToDto(entity);
    }

    public async Task<bool> DeleteIntegrationAsync(Guid id, CancellationToken ct)
    {
        var entity = await db.ApiIntegrations.Include(x => x.Operations).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (entity is null) return false;
        var operationIds = entity.Operations.Select(x => x.Id).ToList();
        if (await db.ScenarioSteps.AnyAsync(x => x.ApiOperationId.HasValue && operationIds.Contains(x.ApiOperationId.Value), ct))
            throw new ApiGatewayException("INTEGRATION_IN_USE", "Integration cannot be deleted because one or more of its operations are used by scenarios.");
        db.ApiIntegrations.Remove(entity);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<ApiOperationDto>?> GetOperationsAsync(Guid integrationId, CancellationToken ct)
    {
        if (!await db.ApiIntegrations.AnyAsync(x => x.Id == integrationId, ct)) return null;
        return await db.ApiOperations.AsNoTracking().Where(x => x.IntegrationId == integrationId).OrderBy(x => x.Name)
            .Select(ToOperationDtoExpression()).ToListAsync(ct);
    }

    public async Task<ApiOperationDto?> GetOperationAsync(Guid id, CancellationToken ct)
    {
        var x = await db.ApiOperations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return x is null ? null : ToDto(x);
    }

    public async Task<ApiOperationDto> CreateOperationAsync(Guid integrationId, CreateApiOperationRequest request, CancellationToken ct)
    {
        if (!await db.ApiIntegrations.AnyAsync(x => x.Id == integrationId, ct)) throw new ApiGatewayException("INTEGRATION_NOT_FOUND", "Integration was not found.");
        validator.ValidateOperation(request.Name, request.Method, request.PathTemplate, request.HeadersJson, request.BodyTemplateJson, request.TimeoutMs);
        var now = DateTime.UtcNow;
        var entity = new ApiOperation { Id = Guid.NewGuid(), IntegrationId = integrationId, Name = request.Name.Trim(),
            Description = Clean(request.Description), Method = request.Method.Trim().ToUpperInvariant(), PathTemplate = request.PathTemplate.Trim(),
            HeadersJson = request.HeadersJson ?? "{}", BodyTemplateJson = request.BodyTemplateJson,
            TimeoutMs = request.TimeoutMs, IsEnabled = request.IsEnabled, CreatedAt = now, UpdatedAt = now };
        db.ApiOperations.Add(entity); await db.SaveChangesAsync(ct); return ToDto(entity);
    }

    public async Task<ApiOperationDto?> UpdateOperationAsync(Guid id, UpdateApiOperationRequest request, CancellationToken ct)
    {
        validator.ValidateOperation(request.Name, request.Method, request.PathTemplate, request.HeadersJson, request.BodyTemplateJson, request.TimeoutMs);
        var entity = await db.ApiOperations.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (entity is null) return null;
        entity.Name = request.Name.Trim(); entity.Description = Clean(request.Description);
        entity.Method = request.Method.Trim().ToUpperInvariant(); entity.PathTemplate = request.PathTemplate.Trim();
        entity.HeadersJson = request.HeadersJson ?? "{}"; entity.BodyTemplateJson = request.BodyTemplateJson;
        entity.TimeoutMs = request.TimeoutMs; entity.IsEnabled = request.IsEnabled; entity.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct); return ToDto(entity);
    }

    public async Task<bool> DeleteOperationAsync(Guid id, CancellationToken ct)
    {
        var entity = await db.ApiOperations.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (entity is null) return false;
        if (await db.ScenarioSteps.AnyAsync(x => x.ApiOperationId == id, ct))
            throw new ApiGatewayException("OPERATION_IN_USE", "Operation cannot be deleted because it is used by one or more scenarios.");
        db.ApiOperations.Remove(entity); await db.SaveChangesAsync(ct); return true;
    }

    public async Task<(ApiIntegration Integration, ApiOperation Operation)?> GetExecutionTargetAsync(Guid operationId, CancellationToken ct)
    {
        var operation = await db.ApiOperations.AsNoTracking().Include(x => x.Integration)
            .FirstOrDefaultAsync(x => x.Id == operationId, ct);
        return operation is null ? null : (operation.Integration, operation);
    }

    private static ApiIntegrationDto ToDto(ApiIntegration x) => new(x.Id, x.Name, x.BaseUrl, x.Description, x.IsEnabled, x.TimeoutMs, x.CreatedAt, x.UpdatedAt, x.Operations.Count);
    private static ApiOperationDto ToDto(ApiOperation x) => new(x.Id, x.IntegrationId, x.Name, x.Description, x.Method, x.PathTemplate, x.HeadersJson, x.BodyTemplateJson, x.TimeoutMs, x.IsEnabled, x.CreatedAt, x.UpdatedAt);
    private static System.Linq.Expressions.Expression<Func<ApiOperation, ApiOperationDto>> ToOperationDtoExpression() => x => new ApiOperationDto(x.Id, x.IntegrationId, x.Name, x.Description, x.Method, x.PathTemplate, x.HeadersJson, x.BodyTemplateJson, x.TimeoutMs, x.IsEnabled, x.CreatedAt, x.UpdatedAt);
    private static string NormalizeBaseUrl(string value) => value.Trim().TrimEnd('/');
    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
