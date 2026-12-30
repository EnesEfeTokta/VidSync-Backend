using Microsoft.EntityFrameworkCore;
using VidSync.Domain.Interfaces;
using VidSync.Persistence;

namespace VidSync.API.Endpoints;

public static class SystemEndpoints
{
    private static readonly Dictionary<string, string> ModelIdToOllamaTag = new(StringComparer.OrdinalIgnoreCase)
    {
        ["p3"] = "phi3:mini",
        ["gemma"] = "gemma2:2b",
        ["qwen"] = "qwen2.5:7b",
        ["glm"] = "glm4:9b",
    };

    private static readonly Dictionary<string, string> OllamaTagToModelId =
        ModelIdToOllamaTag.ToDictionary(kvp => kvp.Value, kvp => kvp.Key, StringComparer.OrdinalIgnoreCase);

    public static string? ResolveOllamaTag(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId)) return null;
        return ModelIdToOllamaTag.TryGetValue(modelId.Trim(), out var tag) ? tag : null;
    }

    public static IEndpointRouteBuilder MapSystemEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/system")
            .WithTags("System")
            .RequireAuthorization();

        group.MapGet("/server-stats", async (
            IServerStatsService serverStatsService,
            AppDbContext dbContext,
            CancellationToken cancellationToken) =>
        {
            var stats = await serverStatsService.GetLatestStatsAsync(cancellationToken);

            var cpuPercent = Math.Clamp((int)Math.Round(stats.Cpu.UsagePercent), 0, 100);
            var ramPercent = Math.Clamp((int)Math.Round(stats.Memory.UsagePercent), 0, 100);
            var gpuPercent = stats.GpuAvailable && stats.Gpus.Count > 0
                ? Math.Clamp((int)Math.Round(stats.Gpus.Average(g => g.UtilizationPercent)), 0, 100)
                : 0;

            var activeStreams = await dbContext.ParticipantActivities
                .AsNoTracking()
                .CountAsync(pa => pa.LeaveTime == null, cancellationToken);

            var overallLoad = stats.GpuAvailable
                ? Math.Clamp((int)Math.Round((cpuPercent + ramPercent + gpuPercent) / 3.0), 0, 100)
                : Math.Clamp((int)Math.Round((cpuPercent + ramPercent) / 2.0), 0, 100);

            return Results.Ok(new
            {
                cpuPercent,
                gpuPercent,
                ramPercent,
                activeStreams,
                maxStreams = 16,
                overallLoad,
                nodeName = "On-Premise Cloud Node #01",
                updatedAt = stats.TimestampUtc.ToString("O")
            });
        });

        group.MapGet("/server-stats/detailed", async (IServerStatsService serverStatsService, CancellationToken cancellationToken) =>
        {
            var stats = await serverStatsService.GetLatestStatsAsync(cancellationToken);
            return Results.Ok(stats);
        });

        group.MapGet("/server-stats/history", (IServerStatsService serverStatsService, int limit = 60) =>
        {
            var history = serverStatsService.GetHistory(limit);
            return Results.Ok(history);
        });

        group.MapGet("/models", async (IOllamaService ollamaService, CancellationToken cancellationToken) =>
        {
            var installedIds = await GetInstalledFrontendModelIdsAsync(ollamaService, cancellationToken);
            return Results.Ok(installedIds);
        });

        group.MapPost("/models/{modelId}/install", async (
            string modelId,
            IOllamaService ollamaService,
            CancellationToken cancellationToken) =>
        {
            var tag = ResolveOllamaTag(modelId);
            if (tag == null)
            {
                return Results.BadRequest(new { message = $"Unsupported model ID '{modelId}'. Supported: p3, gemma, qwen, glm." });
            }

            try
            {
                await ollamaService.PullModelStreamAsync(tag, _ => Task.CompletedTask, cancellationToken);
                var installedIds = await GetInstalledFrontendModelIdsAsync(ollamaService, cancellationToken);
                return Results.Ok(installedIds);
            }
            catch (HttpRequestException ex)
            {
                return Results.Json(
                    new { message = $"Failed to install model '{modelId}' via Ollama.", details = ex.Message },
                    statusCode: StatusCodes.Status502BadGateway);
            }
        });

        group.MapDelete("/models/{modelId}", async (
            string modelId,
            IOllamaService ollamaService,
            CancellationToken cancellationToken) =>
        {
            var tag = ResolveOllamaTag(modelId);
            if (tag == null)
            {
                return Results.BadRequest(new { message = $"Unsupported model ID '{modelId}'. Supported: p3, gemma, qwen, glm." });
            }

            try
            {
                await ollamaService.DeleteModelAsync(tag, cancellationToken);
                var installedIds = await GetInstalledFrontendModelIdsAsync(ollamaService, cancellationToken);
                return Results.Ok(installedIds);
            }
            catch (HttpRequestException ex)
            {
                return Results.Json(
                    new { message = $"Failed to uninstall model '{modelId}' via Ollama.", details = ex.Message },
                    statusCode: StatusCodes.Status502BadGateway);
            }
        });

        group.MapGet("/ice-servers", (IConfiguration configuration) =>
        {
            var iceServers = new List<object>
            {
                new { urls = new[] { "stun:stun.l.google.com:19302", "stun:stun1.l.google.com:19302" } }
            };

            var turnUrl = configuration["Turn:Url"];
            if (!string.IsNullOrWhiteSpace(turnUrl))
            {
                iceServers.Add(new
                {
                    urls = new[] { turnUrl },
                    username = configuration["Turn:Username"] ?? string.Empty,
                    credential = configuration["Turn:Credential"] ?? string.Empty
                });
            }

            return Results.Ok(new { iceServers });
        });

        return app;
    }

    private static async Task<List<string>> GetInstalledFrontendModelIdsAsync(
        IOllamaService ollamaService,
        CancellationToken cancellationToken)
    {
        var catalog = await ollamaService.GetModelsWithCompatibilityAsync(cancellationToken);
        return catalog
            .Where(m => m.IsInstalled)
            .Select(m => OllamaTagToModelId.TryGetValue(m.Tag, out var id) ? id : null)
            .Where(id => id != null)
            .Select(id => id!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
