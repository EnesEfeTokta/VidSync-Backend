using VidSync.Domain.DTOs.AiModels;

namespace VidSync.Domain.Interfaces;

public interface IOllamaService
{
    Task<IReadOnlyList<AiModelCatalogItemDto>> GetModelsWithCompatibilityAsync(CancellationToken cancellationToken = default);
    Task<string?> GetActiveModelAsync(CancellationToken cancellationToken = default);
    Task SetActiveModelAsync(string modelTag, CancellationToken cancellationToken = default);
    Task PullModelStreamAsync(string modelTag, Func<ModelPullProgressDto, Task> onProgress, CancellationToken cancellationToken = default);
    Task DeleteModelAsync(string modelTag, CancellationToken cancellationToken = default);
}
