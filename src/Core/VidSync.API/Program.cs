using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using StackExchange.Redis;
using VidSync.Persistence;
using VidSync.Persistence.Seed;
using VidSync.Signaling.Hubs;
using VidSync.API.Endpoints;
using VidSync.API.Extensions;
using VidSync.API.Services;

var builder = WebApplication.CreateBuilder(args);
var configuration = builder.Configuration;

var MyAllowSpecificOrigins = "_myAllowSpecificOrigins";
var configuredOrigins = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options =>
{
    options.AddPolicy(name: MyAllowSpecificOrigins, policy =>
    {
        policy.SetIsOriginAllowed(origin =>
        {
            if (string.IsNullOrWhiteSpace(origin)) return false;
            if (string.Equals(origin, "https://vidsync.enesefetokta.com", StringComparison.OrdinalIgnoreCase))
                return true;
            if (configuredOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase))
                return true;

            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
            if (uri.Scheme is not ("http" or "https")) return false;

            if (uri.Host is "localhost" or "127.0.0.1")
                return true;

            // Allow local LAN IPs for Vite dev server (3000 / 5173)
            if (uri.Port is 3000 or 5173 && IPAddress.TryParse(uri.Host, out var ip))
            {
                var bytes = ip.GetAddressBytes();
                if (bytes.Length == 4 &&
                    (bytes[0] == 10 ||
                     (bytes[0] == 192 && bytes[1] == 168) ||
                     (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)))
                {
                    return true;
                }
            }

            return false;
        })
        .AllowAnyHeader()
        .AllowAnyMethod()
        .AllowCredentials();
    });
});

// Servisleri mantıksal gruplar halinde kaydediyoruz
builder.Services.AddInfrastructureServices(configuration);
builder.Services.AddIdentityServices(configuration);
builder.Services.AddSignalingServices();

// Web API katmanına özgü servisler
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddHostedService<ServerStatsBackgroundService>();
builder.Services.AddSingleton<ModelPullBackgroundService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ModelPullBackgroundService>());

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

// Kestrel sunucu yapılandırması
builder.WebHost.ConfigureKestrel(serverOptions =>
{
    serverOptions.Listen(IPAddress.Any, 5123);
    if (File.Exists("localhost+3.p12"))
    {
        serverOptions.Listen(IPAddress.Any, 7123, listenOptions =>
        {
            listenOptions.UseHttps("localhost+3.p12", "changeit");
        });
    }
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var startupLogger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");

    const int maxRetries = 5;
    for (int attempt = 1; attempt <= maxRetries; attempt++)
    {
        try
        {
            await db.Database.MigrateAsync();
            await DevDataSeeder.SeedTestUsersAsync(scope.ServiceProvider, configuration, app.Environment.IsDevelopment());
            break;
        }
        catch (Exception ex) when (attempt < maxRetries)
        {
            startupLogger.LogWarning(ex, "Database migration attempt {Attempt}/{MaxRetries} failed. Retrying in 3s...", attempt, maxRetries);
            await Task.Delay(TimeSpan.FromSeconds(3));
        }
    }
}

app.UseExceptionHandler(exceptionApp =>
{
    exceptionApp.Run(async context =>
    {
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await context.Response.WriteAsJsonAsync(new
        {
            title = "An unexpected error occurred.",
            status = StatusCodes.Status500InternalServerError
        });
    });
});

app.UseForwardedHeaders();

// Middleware pipeline'ı yapılandırma
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseRouting();
app.UseCors(MyAllowSpecificOrigins);

app.UseAuthentication();
app.UseAuthorization();

// Minimal API endpoint'leri
app.MapGet("/health", async (AppDbContext db, IConnectionMultiplexer redis) =>
{
    var dbHealthy = false;
    try
    {
        dbHealthy = await db.Database.CanConnectAsync();
    }
    catch
    {
        dbHealthy = false;
    }

    var redisHealthy = redis.IsConnected;
    var payload = new
    {
        status = dbHealthy && redisHealthy ? "Healthy" : "Degraded",
        database = dbHealthy ? "Up" : "Down",
        redis = redisHealthy ? "Up" : "Down",
        timestampUtc = DateTime.UtcNow
    };

    return dbHealthy
        ? Results.Ok(payload)
        : Results.Json(payload, statusCode: StatusCodes.Status503ServiceUnavailable);
}).WithTags("Health");

app.MapAuthEndpoints();
app.MapRoomEndpoints();
app.MapAiEndpoints();
app.MapSystemEndpoints();
app.MapTestEndpoints();

// SignalR Hub endpoint'leri
app.MapHub<CommunicationHub>("/communicationhub");
app.MapHub<TranscriptionHub>("/transcriptionhub");
app.MapHub<SystemHub>("/systemhub");

app.Run();
