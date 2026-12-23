using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VidSync.Persistence;
using VidSync.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using VidSync.API.DTOs;
using VidSync.Domain.Interfaces;

namespace VidSync.API.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    [Authorize]
    public class RoomsController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly IConversationSummarizationService _summarizationService;
        private readonly ICryptoService _cryptoService;

        public RoomsController(
            AppDbContext context,
            IConversationSummarizationService summarizationService,
            ICryptoService cryptoService)
        {
            _context = context;
            _summarizationService = summarizationService;
            _cryptoService = cryptoService;
        }

        [HttpGet]
        public async Task<IActionResult> GetRooms()
        {
            var rooms = await _context.Rooms
                .AsNoTracking()
                .OrderByDescending(r => r.CreatedAt)
                .ToListAsync();

            foreach (var room in rooms)
            {
                room.Summary = DecryptSummarySafe(room.Summary);
            }

            return Ok(rooms);
        }

        [HttpGet("{id}")]
        public async Task<IActionResult> GetRoom(Guid id)
        {
            var room = await _context.Rooms.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id);

            if (room == null)
            {
                return NotFound(new { message = "Room not found." });
            }

            room.Summary = DecryptSummarySafe(room.Summary);
            return Ok(room);
        }

        [HttpPost]
        public async Task<IActionResult> CreateRoom([FromBody] CreateRoomDto createRoomDto)
        {
            var normalizedName = createRoomDto.Name.Trim();
            var existingRoom = await _context.Rooms
                .FirstOrDefaultAsync(r => r.Name.ToLower() == normalizedName.ToLower());
            if (existingRoom != null)
            {
                ModelState.AddModelError("Room", "Room name is already in use.");
                return ValidationProblem(ModelState);
            }

            DateTime? expiresAtUtc = createRoomDto.ExpiresAt.HasValue
                ? (createRoomDto.ExpiresAt.Value.Kind == DateTimeKind.Unspecified
                    ? DateTime.SpecifyKind(createRoomDto.ExpiresAt.Value, DateTimeKind.Utc)
                    : createRoomDto.ExpiresAt.Value.ToUniversalTime())
                : null;

            if (expiresAtUtc.HasValue && expiresAtUtc.Value <= DateTime.UtcNow)
            {
                ModelState.AddModelError("ExpiresAt", "Expiration date must be in the future.");
                return ValidationProblem(ModelState);
            }

            var room = new Room
            {
                Name = normalizedName,
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = expiresAtUtc,
                IsActive = true
            };
            _context.Rooms.Add(room);
            await _context.SaveChangesAsync();

            return CreatedAtAction(nameof(GetRoom), new { id = room.Id }, room);
        }

        [HttpGet("{roomId}/messages")]
        public async Task<ActionResult<IEnumerable<MessageDto>>> GetRoomMessages(Guid roomId, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 50)
        {
            const int maxPageSize = 100;
            pageSize = Math.Min(pageSize, maxPageSize);

            if (pageNumber <= 0 || pageSize <= 0)
            {
                ModelState.AddModelError("Pagination", "Page number and page size must be greater than zero.");
                return ValidationProblem(ModelState);
            }

            var rawMessages = await _context.Messages
                .AsNoTracking()
                .Where(m => m.RoomId == roomId)
                .OrderBy(m => m.SentAt)
                .Skip((pageNumber - 1) * pageSize)
                .Take(pageSize)
                .Select(m => new
                {
                    m.Id,
                    m.RoomId,
                    m.SenderId,
                    m.Content,
                    m.Sender.FirstName,
                    m.Sender.MiddleName,
                    m.Sender.LastName,
                    m.SentAt
                })
                .ToListAsync();

            var messages = rawMessages.Select(m => new MessageDto
            {
                Id = m.Id,
                RoomId = m.RoomId,
                SenderId = m.SenderId,
                Content = m.Content,
                SenderName = string.Join(" ", new[] { m.FirstName, m.MiddleName, m.LastName }.Where(s => !string.IsNullOrWhiteSpace(s))),
                SentAt = m.SentAt
            }).ToList();

            return Ok(messages);
        }

        [HttpGet("{roomId}/transcripts")]
        public async Task<ActionResult<IEnumerable<TranscriptSegmentDto>>> GetRoomTranscripts(Guid roomId, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 50)
        {
            const int maxPageSize = 100;
            pageSize = Math.Min(pageSize, maxPageSize);

            if (pageNumber <= 0 || pageSize <= 0)
            {
                ModelState.AddModelError("Pagination", "Page number and page size must be greater than zero.");
                return ValidationProblem(ModelState);
            }

            var rawTranscripts = await _context.TranscriptSegments
                .AsNoTracking()
                .Where(t => t.RoomId == roomId)
                .OrderBy(t => t.SpokenAt)
                .Skip((pageNumber - 1) * pageSize)
                .Take(pageSize)
                .Select(t => new
                {
                    t.Id,
                    t.RoomId,
                    t.SpeakerId,
                    t.Text,
                    t.Language,
                    t.Speaker.FirstName,
                    t.Speaker.MiddleName,
                    t.Speaker.LastName,
                    t.SpokenAt
                })
                .ToListAsync();

            var transcripts = rawTranscripts.Select(t => new TranscriptSegmentDto
            {
                Id = t.Id,
                RoomId = t.RoomId,
                SpeakerId = t.SpeakerId,
                Text = t.Text,
                Language = t.Language,
                SpeakerName = string.Join(" ", new[] { t.FirstName, t.MiddleName, t.LastName }.Where(s => !string.IsNullOrWhiteSpace(s))),
                SpokenAt = t.SpokenAt
            }).ToList();

            return Ok(transcripts);
        }
        
        [HttpPost("{roomId}/summarize")]
        [ProducesResponseType(StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status404NotFound)]
        [ProducesResponseType(StatusCodes.Status502BadGateway)]
        public async Task<IActionResult> SummarizeRoomContent(Guid roomId)
        {
            try
            {
                await _summarizationService.SummarizeAndSaveAsync(roomId);
                
                return Ok(new { message = "Summarization completed successfully." });
            }
            catch (KeyNotFoundException ex)
            {
                return NotFound(new { message = ex.Message });
            }
            catch (HttpRequestException ex)
            {
                return StatusCode(StatusCodes.Status502BadGateway, new { message = "The AI service is currently unavailable.", details = ex.Message });
            }
            catch
            {
                return StatusCode(StatusCodes.Status500InternalServerError, new { message = "An unexpected error occurred." });
            }
        }

        private string? DecryptSummarySafe(string? encryptedSummary)
        {
            if (string.IsNullOrEmpty(encryptedSummary))
            {
                return encryptedSummary;
            }

            try
            {
                return _cryptoService.Decrypt(encryptedSummary);
            }
            catch
            {
                return null;
            }
        }
    }
}