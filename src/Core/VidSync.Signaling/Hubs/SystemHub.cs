using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using VidSync.Domain.Interfaces;

namespace VidSync.Signaling.Hubs;

[Authorize]
public class SystemHub : Hub
{
    private readonly IServerStatsService _serverStatsService;

    public SystemHub(IServerStatsService serverStatsService)
    {
        _serverStatsService = serverStatsService;
    }

    public override async Task OnConnectedAsync()
    {
        var latest = await _serverStatsService.GetLatestStatsAsync(Context.ConnectionAborted);
        await Clients.Caller.SendAsync("ReceiveServerStats", latest, Context.ConnectionAborted);
        await base.OnConnectedAsync();
    }
}
