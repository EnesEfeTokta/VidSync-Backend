using System.Diagnostics;

namespace VidSync.API.Endpoints;

public static class SystemEndpoints
{
    private static readonly DateTime StartedAtUtc = DateTime.UtcNow;

    public static IEndpointRouteBuilder MapSystemEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/system")
            .WithTags("System")
            .RequireAuthorization();

        group.MapGet("/server-stats", () =>
        {
            var process = Process.GetCurrentProcess();
            var uptime = DateTime.UtcNow - StartedAtUtc;

            return Results.Ok(new
            {
                status = "Healthy",
                uptimeSeconds = (long)uptime.TotalSeconds,
                memoryUsageMb = Math.Round(process.WorkingSet64 / (1024.0 * 1024.0), 2),
                processorCount = Environment.ProcessorCount,
                timestampUtc = DateTime.UtcNow
            });
        });

        return app;
    }
}
