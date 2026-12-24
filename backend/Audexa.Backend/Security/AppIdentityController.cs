using Microsoft.AspNetCore.Mvc; 
using Microsoft.AspNetCore.RateLimiting;

namespace Audexa.Backend.Security;

[ApiController]
[Route("api/auth")]
public sealed class AppIdentityController(AppIdentityService identity, IWebHostEnvironment environment) : ControllerBase
{
    public sealed record RegisterRequest(string Username, string DisplayName, string Password);
    public sealed record LoginRequest(string Username, string Password, string ClientId);
    public sealed record CreateUserRequest(string Username, string DisplayName, string Password, string Role);
    public sealed record UpdateUserRequest(string DisplayName, string Role, bool IsActive);
    public sealed record ChangePasswordRequest(string Password);

    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken ct) => Ok(new { hasUsers = await identity.HasUsersAsync(ct) });

    [HttpPost("bootstrap")]
    [EnableRateLimiting("auth-login")]
    public async Task<IActionResult> Bootstrap(RegisterRequest request, CancellationToken ct)
    {
        var origin = Request.Headers.Origin.ToString();
        var remoteIp = HttpContext.Connection.RemoteIpAddress;

        // Bootstrap is intentionally restricted to a local client. In production,
        // only the bundled Desktop WebView2 origin is trusted. During development,
        // allow the local Vite dev server so the first administrator can be created
        // without weakening the production boundary.
        var isDesktopOrigin = origin.Equals(
            "https://appassets.audexa",
            StringComparison.OrdinalIgnoreCase);

        var isLocalDevelopmentOrigin =
            environment.IsDevelopment() &&
            (origin.Equals("http://localhost:5173", StringComparison.OrdinalIgnoreCase) ||
             origin.Equals("http://127.0.0.1:5173", StringComparison.OrdinalIgnoreCase) ||
             origin.Equals("http://[::1]:5173", StringComparison.OrdinalIgnoreCase));

        if (!isDesktopOrigin && !isLocalDevelopmentOrigin || !IsLoopback(remoteIp))
            return Forbid();
        try {
            var (user, token) = await identity.RegisterFirstAdminAsync(request.Username, request.DisplayName, request.Password, ct);
            return Ok(new { token, user = ToDto(user), expiresInSeconds = 43200 });
        } catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpPost("login")]
    [EnableRateLimiting("auth-login")]
    public async Task<IActionResult> Login(LoginRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.ClientId) || request.ClientId.Length > 100) return BadRequest(new { message = "Некорректный клиент." });
        try {
            var (user, token) = await identity.LoginAsync(request.Username, request.Password, request.ClientId, ct);
            return Ok(new { token, user = ToDto(user), expiresInSeconds = 43200 });
        } catch (UnauthorizedAccessException ex) { return Unauthorized(new { message = ex.Message }); }
    }

    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var user = await CurrentUser(ct);
        return user is null ? Unauthorized() : Ok(ToDto(user));
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        await identity.RevokeSessionAsync(BearerToken(), ct);
        return NoContent();
    }

    [HttpGet("users")]
    public async Task<IActionResult> Users(CancellationToken ct) =>
        Ok((await identity.ListUsersAsync(ct)).Select(ToDto));

    [HttpPost("users")]
    public async Task<IActionResult> CreateUser(CreateUserRequest request, CancellationToken ct)
    {
        try { return Ok(ToDto(await identity.CreateUserAsync(request.Username, request.DisplayName, request.Password, request.Role, ct))); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPut("users/{id:guid}")]
    public async Task<IActionResult> UpdateUser(Guid id, UpdateUserRequest request, CancellationToken ct)
    {
        try { await identity.UpdateUserAsync(id, request.DisplayName, request.Role, request.IsActive, ct); return NoContent(); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPut("users/{id:guid}/password")]
    public async Task<IActionResult> ChangePassword(Guid id, ChangePasswordRequest request, CancellationToken ct)
    {
        try { await identity.ChangePasswordAsync(id, request.Password, ct); return NoContent(); }
        catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException) { return BadRequest(new { message = ex.Message }); }
    }

    private async Task<AppUser?> CurrentUser(CancellationToken ct) => await identity.ValidateSessionAsync(BearerToken(), ct);
    private string? BearerToken() {
        var header = Request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
    }
    private static object ToDto(AppUser user) => new { user.Id, user.Username, user.DisplayName, user.Role, user.IsActive, user.CreatedAtUtc, user.LastLoginAtUtc };
    private static bool IsLoopback(System.Net.IPAddress? address)
    {
        if (address is null)
            return false;

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        return System.Net.IPAddress.IsLoopback(address);
    }
}
