using Microsoft.AspNetCore.SignalR;
using VidSync.Domain.Interfaces;
using VidSync.Signaling.Hubs;

namespace VidSync.API.Services;

public class ServerStatsBackgroundService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    private readonly IServerStatsService _serverStatsService;
    private readonly IHubContext<SystemHub> _systemHubContext;
    private readonly ILogger<ServerStatsBackgroundService> _logger;

    public ServerStatsBackgroundService(
        IServerStatsService serverStatsService,
        IHubContext<SystemHub> systemHubContext,
        ILogger<ServerStatsBackgroundService> logger)
    {
        _serverStatsService = serverStatsService;
        _systemHubContext = systemHubContext;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var stats = await _serverStatsService.CollectAndStoreAsync(stoppingToken);
                await _systemHubContext.Clients.All.SendAsync("ReceiveServerStats", stats, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error collecting or broadcasting server stats");
            }

            try
            {
                await Task.Delay(Interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
