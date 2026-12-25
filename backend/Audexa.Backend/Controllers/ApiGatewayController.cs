using Audexa.Backend.DTOs.ApiGateway;
using Audexa.Backend.Services.ApiGateway;
using Microsoft.AspNetCore.Mvc;

namespace Audexa.Backend.Controllers;

[ApiController]
[Route("api/integrations")]
public sealed class ApiGatewayController(ApiGatewayService service, ApiRequestExecutor executor) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ApiIntegrationDto>>> GetIntegrations(CancellationToken ct) => Ok(await service.GetIntegrationsAsync(ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ApiIntegrationDto>> GetIntegration(Guid id, CancellationToken ct)
    {
        var result = await service.GetIntegrationAsync(id, ct); return result is null ? NotFound() : Ok(result);
    }

    [HttpPost]
    public async Task<ActionResult<ApiIntegrationDto>> CreateIntegration(CreateApiIntegrationRequest request, CancellationToken ct)
    {
        try { var result = await service.CreateIntegrationAsync(request, ct); return CreatedAtAction(nameof(GetIntegration), new { id = result.Id }, result); }
        catch (ApiGatewayException ex) { return BadRequest(new { code = ex.Code, message = ex.Message }); }
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<ApiIntegrationDto>> UpdateIntegration(Guid id, UpdateApiIntegrationRequest request, CancellationToken ct)
    {
        try { var result = await service.UpdateIntegrationAsync(id, request, ct); return result is null ? NotFound() : Ok(result); }
        catch (ApiGatewayException ex) { return BadRequest(new { code = ex.Code, message = ex.Message }); }
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> DeleteIntegration(Guid id, CancellationToken ct)
    {
        try { return await service.DeleteIntegrationAsync(id, ct) ? NoContent() : NotFound(); }
        catch (ApiGatewayException ex) { return Conflict(new { code = ex.Code, message = ex.Message }); }
    }

    [HttpGet("{id:guid}/operations")]
    public async Task<ActionResult<IReadOnlyList<ApiOperationDto>>> GetOperations(Guid id, CancellationToken ct)
    {
        var result = await service.GetOperationsAsync(id, ct); return result is null ? NotFound() : Ok(result);
    }

    [HttpPost("{id:guid}/operations")]
    public async Task<ActionResult<ApiOperationDto>> CreateOperation(Guid id, CreateApiOperationRequest request, CancellationToken ct)
    {
        try { var result = await service.CreateOperationAsync(id, request, ct); return CreatedAtAction(nameof(GetOperation), new { operationId = result.Id }, result); }
        catch (ApiGatewayException ex) { return ex.Code == "INTEGRATION_NOT_FOUND" ? NotFound(new { code = ex.Code, message = ex.Message }) : BadRequest(new { code = ex.Code, message = ex.Message }); }
    }

    [HttpGet("/api/integrations/operations/{operationId:guid}")]
    public async Task<ActionResult<ApiOperationDto>> GetOperation(Guid operationId, CancellationToken ct)
    {
        var result = await service.GetOperationAsync(operationId, ct); return result is null ? NotFound() : Ok(result);
    }

    [HttpPut("/api/integrations/operations/{id:guid}")]
    public async Task<ActionResult<ApiOperationDto>> UpdateOperation(Guid id, UpdateApiOperationRequest request, CancellationToken ct)
    {
        try { var result = await service.UpdateOperationAsync(id, request, ct); return result is null ? NotFound() : Ok(result); }
        catch (ApiGatewayException ex) { return BadRequest(new { code = ex.Code, message = ex.Message }); }
    }

    [HttpDelete("/api/integrations/operations/{id:guid}")]
    public async Task<IActionResult> DeleteOperation(Guid id, CancellationToken ct)
    {
        try { return await service.DeleteOperationAsync(id, ct) ? NoContent() : NotFound(); }
        catch (ApiGatewayException ex) { return Conflict(new { code = ex.Code, message = ex.Message }); }
    }

    [HttpPost("/api/operations/{id:guid}/execute")]
    public async Task<ActionResult<ApiExecutionResult>> ExecuteOperation(Guid id, ExecuteApiOperationRequest request, CancellationToken ct)
    {
        var target = await service.GetExecutionTargetAsync(id, ct);
        if (target is null) return NotFound();
        var result = await executor.ExecuteAsync(target.Value.Integration, target.Value.Operation, request.Parameters, ct);
        return Ok(result);
    }
}
