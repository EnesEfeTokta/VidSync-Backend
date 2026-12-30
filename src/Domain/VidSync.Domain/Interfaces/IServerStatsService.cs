using VidSync.Domain.DTOs.System;

namespace VidSync.Domain.Interfaces;

public interface IServerStatsService
{
    Task<ServerStatsDto> CollectAndStoreAsync(CancellationToken cancellationToken = default);
    Task<ServerStatsDto> GetLatestStatsAsync(CancellationToken cancellationToken = default);
    IReadOnlyList<ServerStatsDto> GetHistory(int limit = 60);
}
