using Audexa.Backend.Data;
using Audexa.Backend.Services;
using Microsoft.EntityFrameworkCore;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Audexa.Backend.Logging;
using Audexa.Backend.Hubs;
using Audexa.Backend.Security;
using Audexa.Backend.Services.ApiGateway;
using System.Net;

var builder = WebApplication.CreateBuilder(args);

// Audexa Backend listens on all network interfaces so Media Agents can
// connect from other machines on the local network. The port is configurable.
var backendPort = builder.Configuration.GetValue<int?>("Network:Port") ?? 18080;

if (backendPort is < 1 or > 65535)
{
    throw new InvalidOperationException(
        "Network:Port must be between 1 and 65535.");
}

builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 4L * 1024 * 1024 * 1024;
    options.ListenAnyIP(backendPort);
});

// Database Path

var appDataPath = Environment.GetFolderPath(
    Environment.SpecialFolder.ApplicationData);

var audexaDataPath = Path.Combine(appDataPath, "Audexa");

Directory.CreateDirectory(audexaDataPath);

// Remove the obsolete shared-PIN configuration after migrating to user accounts.
var legacySecurityPath = Path.Combine(audexaDataPath, "security.json");
if (File.Exists(legacySecurityPath))
{
    File.Delete(legacySecurityPath);
}

var logDirectory = Path.Combine(audexaDataPath, "Logs");
Directory.CreateDirectory(logDirectory);

var databasePath = Path.Combine(audexaDataPath, "audexa.db");

// Persistent operational logs (daily JSONL files, 5 MB per file, 14-day retention).
var fileLoggerProvider = new JsonFileLoggerProvider(logDirectory);
builder.Logging.AddProvider(fileLoggerProvider);
builder.Services.AddSingleton(fileLoggerProvider);

// Services

builder.Services.AddControllers();
builder.Services.AddHttpClient("ApiGateway", client =>
{
    client.Timeout = Timeout.InfiniteTimeSpan;
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AllowAutoRedirect = false
});
builder.Services.AddScoped<AppIdentityService>();
builder.Services.AddRateLimiter(options =>
{
    options.AddPolicy("auth-login", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("media-host-pair", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});
builder.Services.AddSignalR(options =>
{
    options.EnableDetailedErrors = builder.Environment.IsDevelopment();
    // On-demand display previews are JPEG payloads returned by authenticated Media Agents.
    options.MaximumReceiveMessageSize = 8 * 1024 * 1024;
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddCors(options =>
{
    options.AddPolicy("Frontend", policy =>
    {
        policy
            .WithOrigins(
                "http://localhost:5173",
                "http://127.0.0.1:5173",
                "https://appassets.audexa")
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    });
});

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlite($"Data Source={databasePath}"));

builder.Services.AddScoped<IAudioFileService, AudioFileService>();
builder.Services.AddScoped<VideoFileService>();
builder.Services.AddSingleton<IAudioDeviceService, AudioDeviceService>();
builder.Services.AddScoped<IAudioSettingsService, AudioSettingsService>();
builder.Services.AddScoped<IAudioDiagnosticsService, AudioDiagnosticsService>();
builder.Services.AddScoped<RoomService>();
builder.Services.AddScoped<ScenarioService>();
builder.Services.AddScoped<ApiRequestValidator>();
builder.Services.AddScoped<ApiGatewayService>();
builder.Services.AddScoped<ApiRequestExecutor>();
builder.Services.AddScoped<ScheduleService>();
builder.Services.AddScoped<MediaHostRegistry>();
builder.Services.AddScoped<MediaHostPairingService>();
builder.Services.AddSingleton<PlaybackCommandRegistry>();
builder.Services.AddSingleton<DisplayPreviewRequestRegistry>();
builder.Services.AddSingleton<MediaPlaybackStateRegistry>();
builder.Services.AddSingleton<MediaScenarioPlaybackService>();
builder.Services.AddHostedService<MediaHostPresenceService>();
builder.Services.AddHostedService<BackendDiscoveryService>();
builder.Services.AddSingleton<IPlaybackEngine, PlaybackEngine>();
builder.Services.AddHostedService<ScenarioSchedulerService>();

var app = builder.Build();

// Apply database migrations on startup so packaged desktop deployments do not
// require a separate EF CLI step.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.Migrate();
}

// HTTP pipeline

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// Resolve endpoint metadata before applying the network access boundary.
app.UseRouting();
app.UseCors("Frontend");

// User authentication and role authorization. Media Agent endpoints retain their
// independent pairing credentials and are intentionally excluded.
app.Use(async (context, next) =>
{
    var path = context.Request.Path;
    var endpoint = context.GetEndpoint();
    var isAgentEndpoint = endpoint?.Metadata.GetMetadata<LanAccessibleAttribute>() is not null;
    var isAgentHub = path.StartsWithSegments("/hubs/media-hosts");
    var isHealth = path.Equals("/api/health", StringComparison.OrdinalIgnoreCase);
    var authPublic = path.Equals("/api/auth/status", StringComparison.OrdinalIgnoreCase) ||
                     path.Equals("/api/auth/login", StringComparison.OrdinalIgnoreCase) ||
                     path.Equals("/api/auth/bootstrap", StringComparison.OrdinalIgnoreCase);

    if (isHealth || isAgentEndpoint || isAgentHub || authPublic)
    {
        await next();
        return;
    }

    var header = context.Request.Headers.Authorization.ToString();
    var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
        ? header[7..].Trim()
        : (path.StartsWithSegments("/hubs") ? context.Request.Query["access_token"].ToString() : null);
    var identity = context.RequestServices.GetRequiredService<AppIdentityService>();
    var user = await identity.ValidateSessionAsync(token, context.RequestAborted);
    if (user is null)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new { message = "Сессия истекла. Войдите в Audexa." });
        return;
    }

    context.Items["AudexaUser"] = user;
    var isAdmin = user.Role == AppRoles.Administrator;
    var isReadOnly = HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method);
    var isUserManagement = path.StartsWithSegments("/api/auth/users");
    var adminOnly = isUserManagement ||
        path.StartsWithSegments("/api/logs") ||
        path.StartsWithSegments("/api/audio-settings") ||
        path.StartsWithSegments("/api/settings") &&
            !(isReadOnly && path.Equals("/api/settings/audio", StringComparison.OrdinalIgnoreCase)) ||
        path.StartsWithSegments("/api/media-hosts/pairings") ||
        path.StartsWithSegments("/api/media-hosts/unpaired") ||
        path.StartsWithSegments("/api/media-hosts") && (path.Value?.Contains("agent-credential", StringComparison.OrdinalIgnoreCase) == true) ||
        path.StartsWithSegments("/api/video") && (path.Value?.Contains("agent-download", StringComparison.OrdinalIgnoreCase) == true) ||
        path.StartsWithSegments("/api/audio-diagnostics") ||
        path.StartsWithSegments("/api/updates") ||
        path.StartsWithSegments("/api/integrations") && !isReadOnly;

    var operatorWriteAllowed = path.StartsWithSegments("/api/playback") ||
        path.StartsWithSegments("/api/schedules") ||
        path.StartsWithSegments("/api/rooms") ||
        path.StartsWithSegments("/api/scenarios") ||
        path.StartsWithSegments("/api/operations");

    var viewerDenied = !isReadOnly || path.StartsWithSegments("/api/logs") ||
        path.StartsWithSegments("/api/audio-diagnostics");
    var operatorDenied = adminOnly || (!isReadOnly && !operatorWriteAllowed);

    if (!isAdmin && (user.Role == AppRoles.Viewer ? viewerDenied : operatorDenied))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new { message = "Недостаточно прав для выполнения операции." });
        return;
    }

    await next();
});

app.UseRateLimiter();

app.MapControllers();
app.MapHub<MediaHostHub>("/hubs/media-hosts")
    .WithMetadata(new LanAccessibleAttribute());
app.MapHub<MediaHostsUiHub>("/hubs/media-hosts-ui");

app.Run();
