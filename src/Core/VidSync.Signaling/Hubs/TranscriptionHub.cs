using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using VidSync.Domain.Entities;
using VidSync.Domain.Interfaces;
using VidSync.Persistence;

namespace VidSync.Signaling.Hubs;

[Authorize]
public class TranscriptionHub : Hub
{
    private const int AudioFlushThresholdBytes = 32 * 1024;
    private const int MaxTranscriptLength = 4000;

    private readonly AppDbContext _context;
    private readonly ISpeechToTextService _speechToTextService;
    private readonly ILogger<TranscriptionHub> _logger;

    public TranscriptionHub(
        AppDbContext context,
        ISpeechToTextService speechToTextService,
        ILogger<TranscriptionHub> logger)
    {
        _context = context;
        _speechToTextService = speechToTextService;
        _logger = logger;
    }

    public async Task JoinSession(string sessionId)
    {
        if (!Guid.TryParse(sessionId, out var roomId))
        {
            throw new HubException("sessionId must be a valid room Guid.");
        }

        var roomExists = await _context.Rooms
            .AsNoTracking()
            .AnyAsync(r => r.Id == roomId && r.IsActive && (r.ExpiresAt == null || r.ExpiresAt > DateTime.UtcNow));

        if (!roomExists)
        {
            throw new HubException("Room not found, inactive, or expired.");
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

    public async Task StreamAudio(IAsyncEnumerable<byte[]> stream, string sessionId, string language = "tr-TR")
    {
        if (!Guid.TryParse(sessionId, out var roomId))
        {
            throw new HubException("sessionId must be a valid room Guid.");
        }

        var userIdStr = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(userIdStr, out var speakerId))
        {
            throw new HubException("User is not authenticated.");
        }

        _logger.LogInformation("User {UserId} started streaming audio for session {SessionId}", speakerId, sessionId);

        using var buffer = new MemoryStream();
        try
        {
            await foreach (var audioChunk in stream.WithCancellation(Context.ConnectionAborted))
            {
                if (audioChunk == null || audioChunk.Length == 0)
                {
                    continue;
                }

                await buffer.WriteAsync(audioChunk, Context.ConnectionAborted);

                if (buffer.Length >= AudioFlushThresholdBytes)
                {
                    await ProcessBufferedAudioAsync(buffer, roomId, sessionId, speakerId, language);
                }
            }

            if (buffer.Length > 0)
            {
                await ProcessBufferedAudioAsync(buffer, roomId, sessionId, speakerId, language);
            }
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Audio stream cancelled for user {UserId} in session {SessionId}", speakerId, sessionId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during audio streaming for user {UserId}", speakerId);
        }
        finally
        {
            _logger.LogInformation("User {UserId} stopped streaming audio for session {SessionId}", speakerId, sessionId);
        }
    }

    public async Task TranscribeAudio(string sessionId, byte[] audioData, string language = "tr-TR")
    {
        if (!Guid.TryParse(sessionId, out var roomId))
        {
            throw new HubException("sessionId must be a valid room Guid.");
        }

        if (audioData == null || audioData.Length == 0)
        {
            return;
        }

        var userIdStr = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(userIdStr, out var speakerId))
        {
            throw new HubException("User is not authenticated.");
        }

        var text = await _speechToTextService.TranscribeChunkAsync(audioData, language, Context.ConnectionAborted);
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        await SaveTranscriptSegmentAsync(roomId, speakerId, text, language);
        var speakerInfo = await BuildSpeakerInfoAsync(speakerId);
        await Clients.Group(sessionId).SendAsync("ReceiveTranscript", text, true, speakerInfo);
    }

    public async Task SendTranscriptionResult(string sessionId, string transcript, bool isFinal, string language = "tr-TR")
    {
        if (!Guid.TryParse(sessionId, out var roomId))
        {
            throw new HubException("sessionId must be a valid room Guid.");
        }

        if (string.IsNullOrWhiteSpace(transcript))
        {
            return;
        }

        var trimmedTranscript = transcript.Trim();
        if (trimmedTranscript.Length > MaxTranscriptLength)
        {
            throw new HubException($"Transcript cannot exceed {MaxTranscriptLength} characters.");
        }

        var userIdStr = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(userIdStr, out var speakerId))
        {
            throw new HubException("User is not authenticated.");
        }

        var speakerInfo = await BuildSpeakerInfoAsync(speakerId);

        if (isFinal)
        {
            await SaveTranscriptSegmentAsync(roomId, speakerId, trimmedTranscript, language);
        }

        await Clients.Group(sessionId).SendAsync("ReceiveTranscript", trimmedTranscript, isFinal, speakerInfo);
    }

    private async Task ProcessBufferedAudioAsync(
        MemoryStream buffer,
        Guid roomId,
        string sessionId,
        Guid speakerId,
        string language)
    {
        var audioBytes = buffer.ToArray();
        buffer.SetLength(0);

        var text = await _speechToTextService.TranscribeChunkAsync(audioBytes, language, Context.ConnectionAborted);
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        await SaveTranscriptSegmentAsync(roomId, speakerId, text, language);
        var speakerInfo = await BuildSpeakerInfoAsync(speakerId);

        await Clients.Group(sessionId).SendAsync("ReceiveTranscript", text, true, speakerInfo);
    }

    private async Task SaveTranscriptSegmentAsync(Guid roomId, Guid speakerId, string text, string language)
    {
        var normalizedLang = string.IsNullOrWhiteSpace(language) ? "tr-TR" : language.Trim();
        if (normalizedLang.Length > 16)
        {
            normalizedLang = normalizedLang[..16];
        }

        try
        {
            var segment = new TranscriptSegment
            {
                Id = Guid.NewGuid(),
                RoomId = roomId,
                SpeakerId = speakerId,
                Text = text,
                Language = normalizedLang,
                SpokenAt = DateTime.UtcNow
            };

            _context.TranscriptSegments.Add(segment);
            await _context.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist transcript segment for room {RoomId}", roomId);
        }
    }

    private async Task<object> BuildSpeakerInfoAsync(Guid speakerId)
    {
        var speaker = await _context.Users
            .AsNoTracking()
            .Where(u => u.Id == speakerId)
            .Select(u => new { u.FirstName, u.MiddleName, u.LastName })
            .FirstOrDefaultAsync();

        var speakerName = speaker == null
            ? "Unknown"
            : string.Join(" ", new[] { speaker.FirstName, speaker.MiddleName, speaker.LastName }
                .Where(s => !string.IsNullOrWhiteSpace(s)));

        return new
        {
            speakerId,
            speakerName,
            spokenAt = DateTime.UtcNow
        };
    }
}
