namespace VidSync.Domain.DTOs.System;

public class ServerStatsDto
{
    public string Status { get; set; } = "Healthy";
    public string OsPlatform { get; set; } = string.Empty;
    public long UptimeSeconds { get; set; }
    public CpuStatsDto Cpu { get; set; } = new();
    public MemoryStatsDto Memory { get; set; } = new();
    public DiskStatsDto Disk { get; set; } = new();
    public bool GpuAvailable { get; set; }
    public List<GpuStatsDto> Gpus { get; set; } = new();
    public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
}

public class CpuStatsDto
{
    public double UsagePercent { get; set; }
    public double ProcessUsagePercent { get; set; }
    public int Cores { get; set; }
}

public class MemoryStatsDto
{
    public double TotalMb { get; set; }
    public double UsedMb { get; set; }
    public double FreeMb { get; set; }
    public double UsagePercent { get; set; }
    public double ProcessUsedMb { get; set; }
}

public class DiskStatsDto
{
    public string MountPoint { get; set; } = "/";
    public double TotalGb { get; set; }
    public double UsedGb { get; set; }
    public double FreeGb { get; set; }
    public double UsagePercent { get; set; }
}

public class GpuStatsDto
{
    public int Index { get; set; }
    public string Name { get; set; } = string.Empty;
    public double UtilizationPercent { get; set; }
    public double VramTotalMb { get; set; }
    public double VramUsedMb { get; set; }
    public double VramFreeMb { get; set; }
    public double VramUsagePercent { get; set; }
    public double? TemperatureCelsius { get; set; }
}
