using Microsoft.AspNetCore.SignalR;

namespace Audexa.Backend.Hubs;

/// <summary>
/// Read-only SignalR endpoint for the Audexa frontend.
/// Media Agents must use MediaHostHub instead.
/// </summary>
public sealed class MediaHostsUiHub : Hub
{
}