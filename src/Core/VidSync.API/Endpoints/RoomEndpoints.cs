using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using VidSync.API.DTOs;
using VidSync.Domain.Entities;
using VidSync.Domain.Interfaces;
using VidSync.Persistence;

namespace VidSync.API.Endpoints;

public static class RoomEndpoints
{
    public static IEndpointRouteBuilder MapRoomEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/rooms")
            .WithTags("Rooms")
            .RequireAuthorization();

        group.MapGet("/", async (AppDbContext context, ICryptoService cryptoService) =>
        {
            var rooms = await context.Rooms
                .AsNoTracking()
                .OrderByDescending(r => r.CreatedAt)
                .ToListAsync();

            foreach (var room in rooms)
            {
                room.Summary = DecryptSummarySafe(cryptoService, room.Summary);
            }

            return Results.Ok(rooms);
        });

        group.MapGet("/{roomId:guid}", async (Guid roomId, AppDbContext context, ICryptoService cryptoService) =>
        {
            var room = await context.Rooms
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.Id == roomId);

            if (room == null)
            {
                return Results.NotFound(new { message = "Room not found." });
            }

            room.Summary = DecryptSummarySafe(cryptoService, room.Summary);
            return Results.Ok(room);
        }).WithName("GetRoomById");

        group.MapPost("/", async (CreateRoomDto createRoomDto, AppDbContext context) =>
        {
            var validationResults = new List<ValidationResult>();
            if (!Validator.TryValidateObject(createRoomDto, new ValidationContext(createRoomDto), validationResults, true))
            {
                var errors = validationResults
                    .SelectMany(r => (r.MemberNames.Any() ? r.MemberNames : ["General"]).Select(m => (m, r.ErrorMessage ?? "Invalid value")))
                    .GroupBy(x => x.m)
                    .ToDictionary(g => g.Key, g => g.Select(x => x.Item2).ToArray());
                return Results.ValidationProblem(errors);
            }

            var normalizedName = createRoomDto.Name.Trim();
            var existingRoom = await context.Rooms
                .FirstOrDefaultAsync(r => r.Name.ToLower() == normalizedName.ToLower());
            if (existingRoom != null)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["Room"] = ["Room name is already in use."]
                });
            }

            DateTime? expiresAtUtc = createRoomDto.ExpiresAt.HasValue
                ? (createRoomDto.ExpiresAt.Value.Kind == DateTimeKind.Unspecified
                    ? DateTime.SpecifyKind(createRoomDto.ExpiresAt.Value, DateTimeKind.Utc)
                    : createRoomDto.ExpiresAt.Value.ToUniversalTime())
                : null;

            if (expiresAtUtc.HasValue && expiresAtUtc.Value <= DateTime.UtcNow)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["ExpiresAt"] = ["Expiration date must be in the future."]
                });
            }

            var room = new Room
            {
                Name = normalizedName,
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = expiresAtUtc,
                IsActive = true
            };

            context.Rooms.Add(room);
            await context.SaveChangesAsync();

            return Results.CreatedAtRoute("GetRoomById", new { roomId = room.Id }, room);
        });

        group.MapPatch("/{roomId:guid}/status", async (Guid roomId, UpdateRoomStatusRequest request, AppDbContext context) =>
        {
            var room = await context.Rooms.FindAsync(roomId);
            if (room == null)
            {
                return Results.NotFound(new { message = "Room not found." });
            }

            room.IsActive = request.IsActive;
            await context.SaveChangesAsync();

            return Results.NoContent();
        });

        group.MapDelete("/{roomId:guid}", async (Guid roomId, AppDbContext context) =>
        {
            var room = await context.Rooms.FindAsync(roomId);
            if (room == null)
            {
                return Results.NotFound(new { message = "Room not found." });
            }

            context.Rooms.Remove(room);
            await context.SaveChangesAsync();

            return Results.NoContent();
        });

        group.MapGet("/{roomId:guid}/messages", async (Guid roomId, AppDbContext context, int pageNumber = 1, int pageSize = 50) =>
        {
            const int maxPageSize = 100;
            pageSize = Math.Min(pageSize, maxPageSize);

            if (pageNumber <= 0 || pageSize <= 0)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["Pagination"] = ["Page number and page size must be greater than zero."]
                });
            }

            var rawMessages = await context.Messages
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

            return Results.Ok(messages);
        });

        group.MapGet("/{roomId:guid}/transcripts", async (Guid roomId, AppDbContext context, int pageNumber = 1, int pageSize = 50) =>
        {
            const int maxPageSize = 100;
            pageSize = Math.Min(pageSize, maxPageSize);

            if (pageNumber <= 0 || pageSize <= 0)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["Pagination"] = ["Page number and page size must be greater than zero."]
                });
            }

            var rawTranscripts = await context.TranscriptSegments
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

            return Results.Ok(transcripts);
        });

        group.MapPost("/{roomId:guid}/summarize", async (
            Guid roomId,
            HttpRequest httpRequest,
            AppDbContext context,
            IServiceScopeFactory scopeFactory,
            ILoggerFactory loggerFactory) =>
        {
            SummarizeRoomRequest? request = null;
            if (httpRequest.ContentLength is > 0 && httpRequest.HasJsonContentType())
            {
                request = await httpRequest.ReadFromJsonAsync<SummarizeRoomRequest>();
            }

            var roomExists = await context.Rooms.AsNoTracking().AnyAsync(r => r.Id == roomId);
            if (!roomExists)
            {
                return Results.NotFound(new { message = $"Room with ID {roomId} not found." });
            }

            var hasContent = await context.Messages.AsNoTracking().AnyAsync(m => m.RoomId == roomId)
                || await context.TranscriptSegments.AsNoTracking().AnyAsync(t => t.RoomId == roomId);
            if (!hasContent)
            {
                return Results.BadRequest(new { message = "Özetlenecek sohbet veya sesli konuşma kaydı bulunamadı." });
            }

            var resolvedModel = SystemEndpoints.ResolveOllamaTag(request?.ModelId) ?? request?.ModelId;
            var logger = loggerFactory.CreateLogger("RoomSummarize");

            _ = Task.Run(async () =>
            {
                using var scope = scopeFactory.CreateScope();
                var summarizationService = scope.ServiceProvider.GetRequiredService<IConversationSummarizationService>();
                try
                {
                    await summarizationService.SummarizeAndSaveAsync(roomId, resolvedModel);
                    logger.LogInformation("Background summarization completed for room {RoomId}", roomId);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Background summarization failed for room {RoomId}", roomId);
                }
            });

            return Results.Accepted(value: new
            {
                message = "Toplantı özeti arka planda hazırlanıyor ve katılımcıların e-postalarına gönderilecek."
            });
        });

        return app;
    }

    private static string? DecryptSummarySafe(ICryptoService cryptoService, string? encryptedSummary)
    {
        if (string.IsNullOrEmpty(encryptedSummary))
        {
            return encryptedSummary;
        }

        try
        {
            return cryptoService.Decrypt(encryptedSummary);
        }
        catch
        {
            return null;
        }
    }

    public sealed record UpdateRoomStatusRequest(bool IsActive);
    public sealed record SummarizeRoomRequest(string? ModelId);
}
