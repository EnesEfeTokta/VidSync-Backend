using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using VidSync.Domain.DTOs.AiModels;
using VidSync.Domain.Entities;
using VidSync.Domain.Interfaces;

namespace VidSync.Persistence.Services.AiService;

public class OllamaService : IOllamaService
{
    public const string ActiveModelSettingKey = "ActiveAiModel";

    private static readonly IReadOnlyList<CatalogDefinition> Catalog =
    [
        new("Phi-3 Mini (3.8B)", "phi3:mini", "Phi-3", "3.8B", "Düşük kaynaklı sunucular için hızlı ve ekonomik model.", 4.0, 3.0, 2.3),
        new("Gemma 2 (2B)", "gemma2:2b", "Gemma 2", "2B", "Hafif ve hızlı özetleme ile temel sohbet için ideal.", 3.0, 2.5, 2.0),
        new("Llama 3.2 (3B)", "llama3.2:3b", "Llama 3.2", "3B", "Düşük kaynaklı sunucularda dengeli çok dilli performans.", 4.0, 3.0, 2.5),
        new("Qwen 2.5 (3B)", "qwen2.5:3b", "Qwen 2.5", "3B", "Hızlı yanıt veren hafif Qwen modeli.", 4.0, 3.0, 2.5),
        new("Qwen 2.5 (7B)", "qwen2.5:7b", "Qwen 2.5", "7B", "Türkçe ve toplantı özetlemede yüksek kalite / maliyet dengesi.", 8.0, 6.0, 5.0),
        new("GLM-4 (9B)", "glm4:9b", "GLM-4", "9B", "Yüksek kaliteli kurumsal özetleme ve analiz modeli.", 10.0, 8.0, 5.5),
        new("Llama 3.1 (8B)", "llama3.1:8b", "Llama 3.1", "8B", "Genel amaçlı toplantı analizi ve aksiyon çıkarımı.", 8.0, 6.5, 5.5),
        new("Gemma 2 (9B)", "gemma2:9b", "Gemma 2", "9B", "Orta ölçekli sunucular için güçlü muhakeme ve özetleme.", 10.0, 8.0, 6.0),
        new("Qwen 2.5 (14B)", "qwen2.5:14b", "Qwen 2.5", "14B", "Yüksek doğruluklu kurumsal toplantı özeti ve soru-cevap.", 16.0, 12.0, 9.5),
        new("Gemma 2 (27B)", "gemma2:27b", "Gemma 2", "27B", "Büyük GPU/RAM sunucular için üst düzey kalite.", 24.0, 20.0, 16.0),
        new("Qwen 2.5 (32B)", "qwen2.5:32b", "Qwen 2.5", "32B", "En yüksek doğruluklu kurumsal model (yüksek VRAM gerektirir).", 32.0, 24.0, 20.0)
    ];

    private readonly HttpClient _httpClient;
    private readonly AppDbContext _context;
    private readonly IServerStatsService _serverStatsService;
    private readonly ILogger<OllamaService> _logger;

    public OllamaService(
        HttpClient httpClient,
        AppDbContext context,
        IServerStatsService serverStatsService,
        ILogger<OllamaService> logger)
    {
        _httpClient = httpClient;
        _context = context;
        _serverStatsService = serverStatsService;
        _logger = logger;
    }

    public async Task<IReadOnlyList<AiModelCatalogItemDto>> GetModelsWithCompatibilityAsync(CancellationToken cancellationToken = default)
    {
        var stats = await _serverStatsService.GetLatestStatsAsync(cancellationToken);
        var installedModels = await GetInstalledOllamaTagsAsync(cancellationToken);
        var activeModel = await GetActiveModelAsync(cancellationToken);

        var totalRamGb = stats.Memory.TotalMb / 1024.0;
        var freeDiskGb = stats.Disk.FreeGb;
        var maxVramGb = stats.GpuAvailable && stats.Gpus.Count > 0
            ? stats.Gpus.Max(g => g.VramTotalMb) / 1024.0
            : 0;

        var items = new List<AiModelCatalogItemDto>();
        string? bestRecommendedTag = null;

        foreach (var def in Catalog)
        {
            installedModels.TryGetValue(def.Tag, out var installedSizeBytes);
            var isInstalled = installedModels.ContainsKey(def.Tag);

            var (isCompatible, reason) = EvaluateCompatibility(def, stats.GpuAvailable, maxVramGb, totalRamGb, freeDiskGb, isInstalled);
            if (isCompatible)
            {
                bestRecommendedTag = def.Tag;
            }

            items.Add(new AiModelCatalogItemDto
            {
                Name = def.Name,
                Tag = def.Tag,
                Family = def.Family,
                ParameterSize = def.ParameterSize,
                Description = def.Description,
                MinRamGb = def.MinRamGb,
                MinVramGb = def.MinVramGb,
                DiskSizeGb = def.DiskSizeGb,
                IsCompatible = isCompatible,
                CompatibilityReason = reason,
                IsInstalled = isInstalled,
                IsActive = string.Equals(activeModel, def.Tag, StringComparison.OrdinalIgnoreCase),
                InstalledSizeGb = isInstalled ? Math.Round(installedSizeBytes / (1024.0 * 1024.0 * 1024.0), 2) : null
            });
        }

        // Also include any custom models already installed in Ollama that aren't in the preset catalog
        foreach (var kvp in installedModels)
        {
            if (items.Any(i => string.Equals(i.Tag, kvp.Key, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            items.Add(new AiModelCatalogItemDto
            {
                Name = kvp.Key,
                Tag = kvp.Key,
                Family = "Custom",
                ParameterSize = "-",
                Description = "Ollama üzerinde kurulu özel model.",
                MinRamGb = 0,
                MinVramGb = 0,
                DiskSizeGb = Math.Round(kvp.Value / (1024.0 * 1024.0 * 1024.0), 2),
                IsCompatible = true,
                CompatibilityReason = "Sunucuda kurulu.",
                IsInstalled = true,
                IsActive = string.Equals(activeModel, kvp.Key, StringComparison.OrdinalIgnoreCase),
                InstalledSizeGb = Math.Round(kvp.Value / (1024.0 * 1024.0 * 1024.0), 2)
            });
        }

        if (bestRecommendedTag != null)
        {
            var recommended = items.FirstOrDefault(i => i.Tag == bestRecommendedTag);
            if (recommended != null)
            {
                recommended.IsRecommended = true;
            }
        }

        return items;
    }

    public async Task<string?> GetActiveModelAsync(CancellationToken cancellationToken = default)
    {
        var setting = await _context.SystemSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Key == ActiveModelSettingKey, cancellationToken);

        return setting?.Value;
    }

    public async Task SetActiveModelAsync(string modelTag, CancellationToken cancellationToken = default)
    {
        var trimmed = modelTag.Trim();
        if (trimmed.Length == 0 || trimmed.Length > 500)
        {
            throw new ArgumentException("ModelTag must be between 1 and 500 characters.", nameof(modelTag));
        }

        var setting = await _context.SystemSettings.FindAsync([ActiveModelSettingKey], cancellationToken);

        if (setting == null)
        {
            _context.SystemSettings.Add(new SystemSetting
            {
                Key = ActiveModelSettingKey,
                Value = trimmed,
                UpdatedAt = DateTime.UtcNow
            });
        }
        else
        {
            setting.Value = trimmed;
            setting.UpdatedAt = DateTime.UtcNow;
        }

        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task PullModelStreamAsync(
        string modelTag,
        Func<ModelPullProgressDto, Task> onProgress,
        CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/pull")
        {
            Content = JsonContent.Create(new { name = modelTag, stream = true })
        };

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        int lastReportedPercent = -1;
        string lastStatus = string.Empty;

        while (!cancellationToken.IsCancellationRequested &&
               await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            OllamaPullChunk? chunk = null;
            try
            {
                chunk = JsonSerializer.Deserialize<OllamaPullChunk>(line);
            }
            catch (JsonException)
            {
                continue;
            }

            if (chunk == null)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(chunk.Error))
            {
                await onProgress(new ModelPullProgressDto
                {
                    ModelTag = modelTag,
                    Status = "error",
                    HasError = true,
                    ErrorMessage = chunk.Error,
                    IsCompleted = true,
                    TimestampUtc = DateTime.UtcNow
                });
                return;
            }

            var progressPercent = chunk.Total > 0
                ? Math.Round((double)chunk.Completed / chunk.Total * 100.0, 2)
                : 0;

            var roundedPercent = (int)Math.Floor(progressPercent);
            var isDone = string.Equals(chunk.Status, "success", StringComparison.OrdinalIgnoreCase);

            if (isDone || roundedPercent != lastReportedPercent || !string.Equals(chunk.Status, lastStatus, StringComparison.Ordinal))
            {
                lastReportedPercent = roundedPercent;
                lastStatus = chunk.Status ?? string.Empty;

                await onProgress(new ModelPullProgressDto
                {
                    ModelTag = modelTag,
                    Status = lastStatus,
                    CompletedBytes = chunk.Completed,
                    TotalBytes = chunk.Total,
                    ProgressPercent = isDone ? 100 : Math.Clamp(progressPercent, 0, 100),
                    IsCompleted = isDone,
                    TimestampUtc = DateTime.UtcNow
                });
            }
        }
    }

    public async Task DeleteModelAsync(string modelTag, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, "api/delete")
        {
            Content = JsonContent.Create(new { name = modelTag })
        };

        using var response = await _httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var err = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new HttpRequestException($"Failed to delete model '{modelTag}' from Ollama ({response.StatusCode}): {err}");
        }
    }

    private async Task<Dictionary<string, long>> GetInstalledOllamaTagsAsync(CancellationToken cancellationToken)
    {
        var installed = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var response = await _httpClient.GetAsync("api/tags", cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Ollama /api/tags returned {StatusCode}", response.StatusCode);
                return installed;
            }

            var tagsResponse = await response.Content.ReadFromJsonAsync<OllamaTagsResponse>(cancellationToken: cancellationToken);
            if (tagsResponse?.Models != null)
            {
                foreach (var model in tagsResponse.Models)
                {
                    if (!string.IsNullOrWhiteSpace(model.Name))
                    {
                        installed[model.Name] = model.Size;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not reach Ollama at {BaseAddress}", _httpClient.BaseAddress);
        }

        return installed;
    }

    private static (bool IsCompatible, string Reason) EvaluateCompatibility(
        CatalogDefinition def,
        bool gpuAvailable,
        double maxVramGb,
        double totalRamGb,
        double freeDiskGb,
        bool isInstalled)
    {
        if (!isInstalled && freeDiskGb > 0 && freeDiskGb < def.DiskSizeGb)
        {
            return (false, $"Yetersiz disk alanı (Gerekli: {def.DiskSizeGb:0.#} GB, Boş: {freeDiskGb:0.#} GB)");
        }

        if (gpuAvailable)
        {
            if (maxVramGb >= def.MinVramGb)
            {
                return (true, $"GPU VRAM uyumlu ({maxVramGb:0.#} GB VRAM mevcut)");
            }

            if (totalRamGb >= def.MinRamGb)
            {
                return (true, $"VRAM yetersiz ({maxVramGb:0.#} GB), ancak sistem RAM'i ile ({totalRamGb:0.#} GB) çalışabilir (daha yavaş)");
            }

            return (false, $"Yetersiz VRAM/RAM (Gerekli: {def.MinVramGb:0.#} GB VRAM veya {def.MinRamGb:0.#} GB RAM)");
        }

        if (totalRamGb > 0 && totalRamGb < def.MinRamGb)
        {
            return (false, $"Yetersiz RAM (Gerekli: {def.MinRamGb:0.#} GB, Mevcut: {totalRamGb:0.#} GB)");
        }

        return (true, $"CPU + RAM ({totalRamGb:0.#} GB) ile uyumlu");
    }

    private sealed record CatalogDefinition(
        string Name,
        string Tag,
        string Family,
        string ParameterSize,
        string Description,
        double MinRamGb,
        double MinVramGb,
        double DiskSizeGb);

    private sealed class OllamaTagsResponse
    {
        [JsonPropertyName("models")]
        public List<OllamaModelEntry>? Models { get; set; }
    }

    private sealed class OllamaModelEntry
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("size")]
        public long Size { get; set; }
    }

    private sealed class OllamaPullChunk
    {
        [JsonPropertyName("status")]
        public string? Status { get; set; }

        [JsonPropertyName("completed")]
        public long Completed { get; set; }

        [JsonPropertyName("total")]
        public long Total { get; set; }

        [JsonPropertyName("error")]
        public string? Error { get; set; }
    }
}
