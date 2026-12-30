using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using VidSync.Domain.DTOs.AiModels;
using VidSync.Domain.Interfaces;
using VidSync.Signaling.Hubs;

namespace VidSync.API.Services;

public class ModelPullBackgroundService : BackgroundService
{
    private readonly Channel<string> _queue = Channel.CreateBounded<string>(new BoundedChannelOptions(10)
    {
        FullMode = BoundedChannelFullMode.Wait
    });

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IHubContext<SystemHub> _systemHubContext;
    private readonly ILogger<ModelPullBackgroundService> _logger;

    private readonly object _stateLock = new();
    private bool _isPulling;
    private ModelPullProgressDto? _currentStatus;

    public ModelPullBackgroundService(
        IServiceScopeFactory scopeFactory,
        IHubContext<SystemHub> systemHubContext,
        ILogger<ModelPullBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _systemHubContext = systemHubContext;
        _logger = logger;
    }

    public bool TryEnqueuePull(string modelTag)
    {
        lock (_stateLock)
        {
            if (_isPulling)
            {
                return false;
            }

            _isPulling = true;
            _currentStatus = new ModelPullProgressDto
            {
                ModelTag = modelTag,
                Status = "queued",
                ProgressPercent = 0,
                IsCompleted = false,
                TimestampUtc = DateTime.UtcNow
            };
        }

        if (!_queue.Writer.TryWrite(modelTag))
        {
            lock (_stateLock)
            {
                _isPulling = false;
                _currentStatus = null;
            }
            return false;
        }

        return true;
    }

    public ModelPullProgressDto? GetCurrentStatus()
    {
        lock (_stateLock)
        {
            return _currentStatus;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var modelTag in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var ollamaService = scope.ServiceProvider.GetRequiredService<IOllamaService>();

                await ollamaService.PullModelStreamAsync(modelTag, async progress =>
                {
                    lock (_stateLock)
                    {
                        _currentStatus = progress;
                    }

                    await _systemHubContext.Clients.All.SendAsync("ReceiveModelPullProgress", progress, stoppingToken);
                }, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to pull Ollama model {ModelTag}", modelTag);
                var errorProgress = new ModelPullProgressDto
                {
                    ModelTag = modelTag,
                    Status = "error",
                    HasError = true,
                    ErrorMessage = ex.Message,
                    IsCompleted = true,
                    TimestampUtc = DateTime.UtcNow
                };

                lock (_stateLock)
                {
                    _currentStatus = errorProgress;
                }

                await _systemHubContext.Clients.All.SendAsync("ReceiveModelPullProgress", errorProgress, stoppingToken);
            }
            finally
            {
                lock (_stateLock)
                {
                    _isPulling = false;
                }
            }
        }
    }
}
