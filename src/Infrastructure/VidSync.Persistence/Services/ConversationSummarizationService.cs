using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using VidSync.Domain.DTOs.AiSummaryChat.Request;
using VidSync.Domain.DTOs.AiSummaryChat.Response;
using VidSync.Domain.Interfaces;

namespace VidSync.Persistence.Services
{
    public class ConversationSummarizationService : IConversationSummarizationService
    {
        private readonly AppDbContext _context;
        private readonly IAiServiceClient _aiServiceClient;
        private readonly ICryptoService _cryptoService;
        private readonly IEmailService _emailService;
        private readonly ILogger<ConversationSummarizationService> _logger;

        public ConversationSummarizationService(
            AppDbContext context,
            IAiServiceClient aiServiceClient,
            ICryptoService cryptoService,
            IEmailService emailService,
            ILogger<ConversationSummarizationService> logger)
        {
            _context = context;
            _aiServiceClient = aiServiceClient;
            _cryptoService = cryptoService;
            _emailService = emailService;
            _logger = logger;
        }

        public async Task SummarizeAndSaveAsync(Guid roomId, string? model = null)
        {
            var room = await _context.Rooms
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.Id == roomId);

            if (room == null)
            {
                throw new KeyNotFoundException($"Room with ID {roomId} not found.");
            }

            var messages = await _context.Messages
                .Where(m => m.RoomId == roomId)
                .Include(m => m.Sender)
                .OrderBy(m => m.SentAt)
                .AsNoTracking()
                .ToListAsync();

            var transcripts = await _context.TranscriptSegments
                .Where(t => t.RoomId == roomId)
                .Include(t => t.Speaker)
                .OrderBy(t => t.SpokenAt)
                .AsNoTracking()
                .ToListAsync();

            if (!messages.Any() && !transcripts.Any())
            {
                throw new InvalidOperationException("Özetlenecek sohbet veya sesli konuşma kaydı bulunamadı.");
            }

            var sessionIds = await _context.RoomSessions
                .AsNoTracking()
                .Where(rs => rs.RoomId == roomId)
                .Select(rs => rs.Id)
                .ToListAsync();

            var activityUserIds = sessionIds.Count == 0
                ? new List<Guid>()
                : await _context.ParticipantActivities
                    .AsNoTracking()
                    .Where(pa => sessionIds.Contains(pa.RoomSessionId))
                    .Select(pa => pa.UserId)
                    .Distinct()
                    .ToListAsync();

            var activityUsers = activityUserIds.Count == 0
                ? new List<VidSync.Domain.Entities.User>()
                : await _context.Users
                    .AsNoTracking()
                    .Where(u => activityUserIds.Contains(u.Id))
                    .ToListAsync();

            var participants = messages.Select(m => m.Sender)
                .Concat(transcripts.Select(t => t.Speaker))
                .Concat(activityUsers)
                .Where(u => u != null)
                .DistinctBy(u => u.Id)
                .ToList();

            var timeline = messages
                .Select(m => (Timestamp: m.SentAt, SenderId: m.SenderId, Content: $"[Sohbet] {m.Content}"))
                .Concat(transcripts.Select(t => (Timestamp: t.SpokenAt, SenderId: t.SpeakerId, Content: $"[Sesli] {t.Text}")))
                .OrderBy(item => item.Timestamp)
                .ToList();

            var payload = new ConversationPayloadRequest
            {
                Metadata = new MetadataRequestDto
                {
                    ChatId = room.Id.ToString(),
                    Title = room.Name,
                    StartTimeUtc = room.CreatedAt,
                    EndTimeUtc = DateTime.UtcNow,
                    Language = "tr-TR",
                    Model = string.IsNullOrWhiteSpace(model) ? null : model.Trim()
                },
                Participants = participants.Select(p => new ParticipantRequestDto
                {
                    ParticipantId = p.Id.ToString(),
                    FullName = $"{p.FirstName} {p.LastName}".Trim(),
                    Email = p.Email ?? string.Empty,
                    Role = "Participant"
                }).ToList(),
                ChatHistory = timeline.Select((item, index) => new ChatMessageRequestDto
                {
                    MessageId = index + 1,
                    SenderId = item.SenderId.ToString(),
                    Message = item.Content,
                    Timestamp = item.Timestamp.ToString("HH:mm:ss")
                }).ToList()
            };

            ConversationSummaryResponse summaryResponse = await _aiServiceClient.GetSummaryAsync(payload);

            var summaryText = summaryResponse.Summary;

            if (!string.IsNullOrEmpty(summaryText))
            {
                var encryptedSummary = _cryptoService.Encrypt(summaryText);

                var roomToUpdate = await _context.Rooms.FindAsync(roomId);
                if (roomToUpdate != null)
                {
                    roomToUpdate.Summary = encryptedSummary;
                    await _context.SaveChangesAsync();
                }

                await SendSummaryEmailsToParticipantsAsync(summaryResponse, room.Name);
            }
        }

        private async Task SendSummaryEmailsToParticipantsAsync(ConversationSummaryResponse summaryResponse, string roomName)
        {
            if (summaryResponse?.Participants == null || !summaryResponse.Participants.Any())
            {
                return;
            }

            var subject = $"Toplantı Özeti: {roomName}";

            var distinctParticipants = summaryResponse.Participants
                .Where(p => !string.IsNullOrWhiteSpace(p.Email))
                .GroupBy(p => p.Email)
                .Select(g => g.First());

            foreach (var participant in distinctParticipants)
            {
                try
                {
                    var encodedName = WebUtility.HtmlEncode(participant.FullName);
                    var encodedRoomName = WebUtility.HtmlEncode(roomName);
                    var encodedSummary = WebUtility.HtmlEncode(summaryResponse.Summary ?? string.Empty).Replace("\n", "<br>");

                    var body = $@"
                <html>
                <body>
                    <h3>Merhaba {encodedName},</h3>
                    <p>'{encodedRoomName}' başlıklı toplantının özeti aşağıdadır:</p>
                    <hr>
                    <p><i>{encodedSummary}</i></p>
                    <hr>
                    <p>İyi günler dileriz,<br>VidSync Ekibi</p>
                </body>
                </html>";

                    await _emailService.SendEmailAsync(participant.Email, subject, body);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "E-posta gönderilemedi: {Email}", participant.Email);
                }
            }
        }
    }
}