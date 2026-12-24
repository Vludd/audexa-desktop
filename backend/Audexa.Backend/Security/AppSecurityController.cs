using Microsoft.AspNetCore.Mvc;

namespace Audexa.Backend.Security;

[ApiController]
[Route("api/security")]
public sealed class AppSecurityController(AppSecurityService security) : ControllerBase
{
    public sealed record PinRequest(string Pin);
    public sealed record UnlockRequest(string Pin, string ClientId);
    public sealed record ChangePinRequest(string CurrentPin, string NewPin);
    public sealed record SessionResponse(bool IsConfigured, string? Token = null, int ExpiresInSeconds = 43200);

    [HttpGet("status")]
    public IActionResult Status() => Ok(new { isConfigured = security.IsConfigured });

    [HttpPost("setup")]
    public IActionResult Setup([FromBody] PinRequest request)
    {
        try { security.ConfigurePin(request.Pin); return Ok(new { isConfigured = true }); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPost("unlock")]
    public IActionResult Unlock([FromBody] UnlockRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.ClientId) || request.ClientId.Length > 80)
            return BadRequest(new { message = "Invalid client identifier." });
        try
        {
            var token = security.Unlock(request.Pin, request.ClientId, HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown");
            return Ok(new SessionResponse(true, token));
        }
        catch (UnauthorizedAccessException ex) { return Unauthorized(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return StatusCode(429, new { message = ex.Message }); }
    }

    [HttpPost("change-pin")]
    public IActionResult ChangePin([FromBody] ChangePinRequest request)
    {
        try { security.ChangePin(request.CurrentPin, request.NewPin); return Ok(); }
        catch (UnauthorizedAccessException ex) { return Unauthorized(new { message = ex.Message }); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPost("disable")]
    public IActionResult Disable([FromBody] PinRequest request)
    {
        try { security.DisablePin(request.Pin); return Ok(new { isConfigured = false }); }
        catch (UnauthorizedAccessException ex) { return Unauthorized(new { message = ex.Message }); }
    }

    [HttpGet("session")]
    public IActionResult Session()
    {
        var token = Request.Headers.Authorization.ToString().Replace("Bearer ", "", StringComparison.OrdinalIgnoreCase);
        return security.HasValidSession(token) ? Ok(new { valid = true }) : Unauthorized(new { valid = false });
    }

    [HttpPost("logout")]
    public IActionResult Logout()
    {
        security.Revoke(Request.Headers.Authorization.ToString().Replace("Bearer ", "", StringComparison.OrdinalIgnoreCase));
        return NoContent();
    }
}
