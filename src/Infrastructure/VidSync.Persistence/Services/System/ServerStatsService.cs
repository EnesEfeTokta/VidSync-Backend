using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using VidSync.Domain.DTOs.System;
using VidSync.Domain.Interfaces;

namespace VidSync.Persistence.Services.System;

public class ServerStatsService : IServerStatsService
{
    private const int MaxHistoryCount = 120;
    private static readonly DateTime StartedAtUtc = DateTime.UtcNow;

    private readonly ILogger<ServerStatsService> _logger;
    private readonly ConcurrentQueue<ServerStatsDto> _history = new();
    private readonly SemaphoreSlim _collectLock = new(1, 1);

    private ServerStatsDto? _latest;
    private (ulong Idle, ulong Total)? _prevLinuxCpuSample;
    private (DateTime TimeUtc, TimeSpan ProcessorTime)? _prevProcessCpuSample;

    public ServerStatsService(ILogger<ServerStatsService> logger)
    {
        _logger = logger;
    }

    public async Task<ServerStatsDto> CollectAndStoreAsync(CancellationToken cancellationToken = default)
    {
        await _collectLock.WaitAsync(cancellationToken);
        try
        {
            var stats = new ServerStatsDto
            {
                Status = "Healthy",
                OsPlatform = RuntimeInformation.OSDescription.Trim(),
                UptimeSeconds = (long)(DateTime.UtcNow - StartedAtUtc).TotalSeconds,
                Cpu = await GetCpuStatsAsync(cancellationToken),
                Memory = await GetMemoryStatsAsync(cancellationToken),
                Disk = GetDiskStats(),
                Gpus = await GetGpuStatsAsync(cancellationToken),
                TimestampUtc = DateTime.UtcNow
            };
            stats.GpuAvailable = stats.Gpus.Count > 0;

            _latest = stats;
            _history.Enqueue(stats);
            while (_history.Count > MaxHistoryCount && _history.TryDequeue(out _))
            {
            }

            return stats;
        }
        finally
        {
            _collectLock.Release();
        }
    }

    public async Task<ServerStatsDto> GetLatestStatsAsync(CancellationToken cancellationToken = default)
    {
        if (_latest != null)
        {
            return _latest;
        }

        return await CollectAndStoreAsync(cancellationToken);
    }

    public IReadOnlyList<ServerStatsDto> GetHistory(int limit = 60)
    {
        var boundedLimit = Math.Clamp(limit, 1, MaxHistoryCount);
        var snapshot = _history.ToArray();
        if (snapshot.Length <= boundedLimit)
        {
            return snapshot;
        }

        return snapshot[^boundedLimit..];
    }

    private async Task<CpuStatsDto> GetCpuStatsAsync(CancellationToken cancellationToken)
    {
        var cores = Environment.ProcessorCount;
        var processCpu = GetProcessCpuPercent(cores);
        double systemCpu = processCpu;

        if (OperatingSystem.IsLinux() && File.Exists("/proc/stat"))
        {
            try
            {
                var lines = await File.ReadAllLinesAsync("/proc/stat", cancellationToken);
                var cpuLine = lines.FirstOrDefault(l => l.StartsWith("cpu ", StringComparison.Ordinal));
                if (cpuLine != null)
                {
                    var parts = cpuLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 5)
                    {
                        ulong idle = ulong.Parse(parts[4], CultureInfo.InvariantCulture);
                        if (parts.Length >= 6)
                        {
                            idle += ulong.Parse(parts[5], CultureInfo.InvariantCulture); // iowait
                        }

                        ulong total = 0;
                        for (int i = 1; i < parts.Length; i++)
                        {
                            if (ulong.TryParse(parts[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var val))
                            {
                                total += val;
                            }
                        }

                        if (_prevLinuxCpuSample.HasValue)
                        {
                            var deltaTotal = total - _prevLinuxCpuSample.Value.Total;
                            var deltaIdle = idle - _prevLinuxCpuSample.Value.Idle;
                            if (deltaTotal > 0)
                            {
                                systemCpu = Math.Round((1.0 - (double)deltaIdle / deltaTotal) * 100.0, 2);
                            }
                        }

                        _prevLinuxCpuSample = (idle, total);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to read /proc/stat");
            }
        }

        return new CpuStatsDto
        {
            UsagePercent = Math.Clamp(systemCpu, 0, 100),
            ProcessUsagePercent = Math.Clamp(processCpu, 0, 100),
            Cores = cores
        };
    }

    private double GetProcessCpuPercent(int cores)
    {
        var now = DateTime.UtcNow;
        var currentCpu = Process.GetCurrentProcess().TotalProcessorTime;

        if (!_prevProcessCpuSample.HasValue)
        {
            _prevProcessCpuSample = (now, currentCpu);
            return 0;
        }

        var elapsedMs = (now - _prevProcessCpuSample.Value.TimeUtc).TotalMilliseconds;
        var cpuUsedMs = (currentCpu - _prevProcessCpuSample.Value.ProcessorTime).TotalMilliseconds;
        _prevProcessCpuSample = (now, currentCpu);

        if (elapsedMs <= 0 || cores <= 0)
        {
            return 0;
        }

        return Math.Round((cpuUsedMs / (elapsedMs * cores)) * 100.0, 2);
    }

    private async Task<MemoryStatsDto> GetMemoryStatsAsync(CancellationToken cancellationToken)
    {
        var processUsedMb = Math.Round(Process.GetCurrentProcess().WorkingSet64 / (1024.0 * 1024.0), 2);

        if (OperatingSystem.IsLinux() && File.Exists("/proc/meminfo"))
        {
            try
            {
                var lines = await File.ReadAllLinesAsync("/proc/meminfo", cancellationToken);
                double totalKb = 0;
                double availableKb = 0;

                foreach (var line in lines)
                {
                    if (line.StartsWith("MemTotal:", StringComparison.Ordinal))
                    {
                        totalKb = ParseMemInfoKb(line);
                    }
                    else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal))
                    {
                        availableKb = ParseMemInfoKb(line);
                    }
                }

                if (totalKb > 0)
                {
                    var totalMb = Math.Round(totalKb / 1024.0, 2);
                    var freeMb = Math.Round(availableKb / 1024.0, 2);
                    var usedMb = Math.Round(totalMb - freeMb, 2);
                    var usagePercent = Math.Round((usedMb / totalMb) * 100.0, 2);

                    return new MemoryStatsDto
                    {
                        TotalMb = totalMb,
                        UsedMb = usedMb,
                        FreeMb = freeMb,
                        UsagePercent = Math.Clamp(usagePercent, 0, 100),
                        ProcessUsedMb = processUsedMb
                    };
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to read /proc/meminfo");
            }
        }

        // Cross-platform fallback (macOS / Windows)
        var gcInfo = GC.GetGCMemoryInfo();
        var fallbackTotalMb = Math.Round(gcInfo.TotalAvailableMemoryBytes / (1024.0 * 1024.0), 2);
        var fallbackUsagePercent = fallbackTotalMb > 0 ? Math.Round((processUsedMb / fallbackTotalMb) * 100.0, 2) : 0;

        return new MemoryStatsDto
        {
            TotalMb = fallbackTotalMb,
            UsedMb = processUsedMb,
            FreeMb = Math.Max(0, Math.Round(fallbackTotalMb - processUsedMb, 2)),
            UsagePercent = Math.Clamp(fallbackUsagePercent, 0, 100),
            ProcessUsedMb = processUsedMb
        };
    }

    private static double ParseMemInfoKb(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var kb)
            ? kb
            : 0;
    }

    private DiskStatsDto GetDiskStats()
    {
        try
        {
            var drives = DriveInfo.GetDrives()
                .Where(d => d.IsReady && d.DriveType == DriveType.Fixed)
                .ToList();

            var rootDrive = drives.FirstOrDefault(d => d.RootDirectory.FullName == "/")
                ?? drives.FirstOrDefault();

            if (rootDrive == null || rootDrive.TotalSize <= 0)
            {
                return new DiskStatsDto();
            }

            const double bytesPerGb = 1024.0 * 1024.0 * 1024.0;
            var totalGb = Math.Round(rootDrive.TotalSize / bytesPerGb, 2);
            var freeGb = Math.Round(rootDrive.AvailableFreeSpace / bytesPerGb, 2);
            var usedGb = Math.Round(totalGb - freeGb, 2);
            var usagePercent = Math.Round((usedGb / totalGb) * 100.0, 2);

            return new DiskStatsDto
            {
                MountPoint = rootDrive.RootDirectory.FullName,
                TotalGb = totalGb,
                UsedGb = usedGb,
                FreeGb = freeGb,
                UsagePercent = Math.Clamp(usagePercent, 0, 100)
            };
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to read disk statistics");
            return new DiskStatsDto();
        }
    }

    private async Task<List<GpuStatsDto>> GetGpuStatsAsync(CancellationToken cancellationToken)
    {
        var gpus = new List<GpuStatsDto>();
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "nvidia-smi",
                    Arguments = "--query-gpu=index,name,utilization.gpu,memory.total,memory.used,memory.free,temperature.gpu --format=csv,noheader,nounits",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            if (!process.Start())
            {
                return gpus;
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));

            var output = await process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            await process.WaitForExitAsync(timeoutCts.Token);

            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(output))
            {
                return gpus;
            }

            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var cols = line.Split(',').Select(c => c.Trim()).ToArray();
                if (cols.Length < 6)
                {
                    continue;
                }

                _ = int.TryParse(cols[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var index);
                _ = double.TryParse(cols[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var util);
                _ = double.TryParse(cols[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var vramTotal);
                _ = double.TryParse(cols[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var vramUsed);
                _ = double.TryParse(cols[5], NumberStyles.Float, CultureInfo.InvariantCulture, out var vramFree);

                double? temp = cols.Length >= 7 && double.TryParse(cols[6], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedTemp)
                    ? parsedTemp
                    : null;

                var vramPercent = vramTotal > 0 ? Math.Round((vramUsed / vramTotal) * 100.0, 2) : 0;

                gpus.Add(new GpuStatsDto
                {
                    Index = index,
                    Name = cols[1],
                    UtilizationPercent = Math.Clamp(util, 0, 100),
                    VramTotalMb = vramTotal,
                    VramUsedMb = vramUsed,
                    VramFreeMb = vramFree,
                    VramUsagePercent = Math.Clamp(vramPercent, 0, 100),
                    TemperatureCelsius = temp
                });
            }
        }
        catch (Exception ex)
        {
            // Expected on CPU-only servers or environments without nvidia-smi
            _logger.LogTrace(ex, "nvidia-smi not available");
        }

        return gpus;
    }
}
