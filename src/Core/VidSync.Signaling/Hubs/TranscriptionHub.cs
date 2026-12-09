using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace VidSync.Signaling.Hubs;

[Authorize]
public class TranscriptionHub : Hub
{
    private readonly ILogger<TranscriptionHub> _logger;

    public TranscriptionHub(ILogger<TranscriptionHub> logger)
    {
        _logger = logger;
    }

    public async Task JoinSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            throw new HubException("sessionId cannot be empty.");
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, sessionId);
        _logger.LogInformation("Client {ConnectionId} joined transcription session {SessionId}", Context.ConnectionId, sessionId);
    }

    public async Task LeaveSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        await Groups.RemoveFromGroupAsync(Context.ConnectionId, sessionId);
        _logger.LogInformation("Client {ConnectionId} left transcription session {SessionId}", Context.ConnectionId, sessionId);
    }

    public async Task StreamAudio(IAsyncEnumerable<byte[]> stream, string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            throw new HubException("sessionId cannot be empty.");
        }

        var userId = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        _logger.LogInformation("User {UserId} started streaming audio for session {SessionId}", userId, sessionId);

        try
        {
            await foreach (var audioChunk in stream)
            {
                _logger.LogDebug("Received audio chunk of size {ChunkSize} from user {UserId}", audioChunk.Length, userId);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during audio streaming for user {UserId}", userId);
        }
        finally
        {
            _logger.LogInformation("User {UserId} stopped streaming audio for session {SessionId}", userId, sessionId);
        }
    }

    public async Task SendTranscriptionResult(string sessionId, string transcript, bool isFinal)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            throw new HubException("sessionId cannot be empty.");
        }

        await Clients.Group(sessionId).SendAsync("ReceiveTranscript", transcript, isFinal);
    }
}
