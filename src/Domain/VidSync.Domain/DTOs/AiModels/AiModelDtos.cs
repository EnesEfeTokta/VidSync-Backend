namespace VidSync.Domain.DTOs.AiModels;

public class AiModelCatalogItemDto
{
    public string Name { get; set; } = string.Empty;
    public string Tag { get; set; } = string.Empty;
    public string Family { get; set; } = string.Empty;
    public string ParameterSize { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public double MinRamGb { get; set; }
    public double MinVramGb { get; set; }
    public double DiskSizeGb { get; set; }
    public bool IsCompatible { get; set; }
    public bool IsRecommended { get; set; }
    public string CompatibilityReason { get; set; } = string.Empty;
    public bool IsInstalled { get; set; }
    public bool IsActive { get; set; }
    public double? InstalledSizeGb { get; set; }
}

public class ModelPullProgressDto
{
    public string ModelTag { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public long CompletedBytes { get; set; }
    public long TotalBytes { get; set; }
    public double ProgressPercent { get; set; }
    public bool IsCompleted { get; set; }
    public bool HasError { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
}
