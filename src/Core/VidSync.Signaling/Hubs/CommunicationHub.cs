using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR;
using VidSync.Domain.Entities;
using VidSync.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace VidSync.Signaling.Hubs
{
    [Authorize]
    public class CommunicationHub : Hub
    {
        private const int MaxMessageLength = 4000;
        private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> RoomSessionLocks = new();

        private readonly UserManager<User> _userManager;
        private readonly AppDbContext _context;
        private readonly IConnectionManager _connectionManager;
        private readonly IConnectionMultiplexer _redis;
        private readonly ILogger<CommunicationHub> _logger;

        public CommunicationHub(
            UserManager<User> userManager,
            AppDbContext context,
            IConnectionManager connectionManager,
            IConnectionMultiplexer redis,
            ILogger<CommunicationHub> logger)
        {
            _userManager = userManager;
            _context = context;
            _connectionManager = connectionManager;
            _redis = redis;
            _logger = logger;
        }

        public async Task joinRoom(Guid roomId)
        {
            if (roomId == Guid.Empty)
            {
                throw new HubException("roomId is invalid");
            }

            string roomIdStr = roomId.ToString();

            var userId = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrEmpty(userId))
            {
                throw new HubException("UserId is null or empty");
            }

            var currentUser = await _userManager.FindByIdAsync(userId);
            if (currentUser == null)
            {
                throw new HubException($"User not found for UserId: {userId}");
            }

            var room = await _context.Rooms.AsNoTracking().FirstOrDefaultAsync(r => r.Id == roomId);
            if (room == null)
            {
                throw new HubException("Room not found.");
            }
            if (!room.IsActive)
            {
                throw new HubException("Room is not active.");
            }
            if (room.ExpiresAt.HasValue && room.ExpiresAt.Value <= DateTime.UtcNow)
            {
                throw new HubException("Room has expired.");
            }

            var connectionId = Context.ConnectionId;
            if (string.IsNullOrEmpty(connectionId))
            {
                throw new HubException("ConnectionId is null or empty");
            }

            // If the connection was previously in another room, clean it up first.
            var previousRoomIdStr = await _connectionManager.GetRoomForConnectionAsync(connectionId);
            if (!string.IsNullOrEmpty(previousRoomIdStr) && previousRoomIdStr != roomIdStr)
            {
                await LeaveCurrentRoomAsync(connectionId);
            }

            string ipAddress = GetIpAddress();
            try
            {
                var db = _redis.GetDatabase();
                var redisKey = $"active_users:{roomIdStr}";
                await db.SetAddAsync(redisKey, userId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Redis unavailable while adding user {UserId} to room {RoomId}", userId, roomIdStr);
            }

            var roomSession = await GetOrCreateActiveRoomSession(roomId);

            var activity = new ParticipantActivity
            {
                Id = Guid.NewGuid(),
                RoomSessionId = roomSession.Id,
                UserId = currentUser.Id,
                IpAddress = ipAddress,
                JoinTime = DateTime.UtcNow
            };
            _context.ParticipantActivities.Add(activity);
            await _context.SaveChangesAsync();

            Context.Items["ParticipantActivityId"] = activity.Id;

            var otherUserIdsInRoom = (await _connectionManager.GetUsersInRoomAsync(roomId, connectionId))
                .Select(id => Guid.TryParse(id, out var g) ? g : Guid.Empty)
                .Where(g => g != Guid.Empty)
                .ToList();

            var existingParticipants = otherUserIdsInRoom.Count == 0
                ? new List<object>()
                : (await _context.Users
                    .AsNoTracking()
                    .Where(u => otherUserIdsInRoom.Contains(u.Id))
                    .Select(u => new { u.Id, u.FirstName })
                    .ToListAsync())
                    .Select(u => (object)new { id = u.Id.ToString(), firstName = u.FirstName })
                    .ToList();

            await Clients.Caller.SendAsync("existingParticipants", existingParticipants);

            await Groups.AddToGroupAsync(connectionId, roomIdStr);
            _connectionManager.AddConnection(connectionId, userId, roomId);

            await Clients.OthersInGroup(roomIdStr).SendAsync("userJoined", new
            {
                id = currentUser.Id.ToString(),
                firstName = currentUser.FirstName
            });

            _logger.LogInformation("User {UserName} ({IpAddress}) joined room {RoomId}", currentUser.UserName, ipAddress, roomIdStr);
        }

        public async Task leaveRoom(Guid roomId)
        {
            await LeaveCurrentRoomAsync(Context.ConnectionId);
        }

        public override async Task OnDisconnectedAsync(Exception? exception)
        {
            await LeaveCurrentRoomAsync(Context.ConnectionId);
            await base.OnDisconnectedAsync(exception);
        }

        public async Task sendOffer(string targetUserId, string serializedOffer)
        {
            var callerId = Context.UserIdentifier;
            if (string.IsNullOrEmpty(callerId) || string.IsNullOrWhiteSpace(targetUserId) || string.IsNullOrWhiteSpace(serializedOffer))
            {
                return;
            }

            var targetConnectionId = await _connectionManager.GetConnectionIdAsync(targetUserId);
            if (!string.IsNullOrEmpty(targetConnectionId))
            {
                await Clients.Client(targetConnectionId).SendAsync("receiveOffer", callerId, serializedOffer);
            }
        }

        public async Task sendAnswer(string targetUserId, string serializedAnswer)
        {
            var callerId = Context.UserIdentifier;
            if (string.IsNullOrEmpty(callerId) || string.IsNullOrWhiteSpace(targetUserId) || string.IsNullOrWhiteSpace(serializedAnswer))
            {
                return;
            }

            var targetConnectionId = await _connectionManager.GetConnectionIdAsync(targetUserId);
            if (!string.IsNullOrEmpty(targetConnectionId))
            {
                await Clients.Client(targetConnectionId).SendAsync("receiveAnswer", callerId, serializedAnswer);
            }
        }

        public async Task sendIceCandidate(string targetUserId, string candidate)
        {
            var callerId = Context.UserIdentifier;
            if (string.IsNullOrEmpty(callerId) || string.IsNullOrWhiteSpace(targetUserId) || string.IsNullOrWhiteSpace(candidate))
            {
                return;
            }

            var targetConnectionId = await _connectionManager.GetConnectionIdAsync(targetUserId);
            if (!string.IsNullOrEmpty(targetConnectionId))
            {
                await Clients.Client(targetConnectionId).SendAsync("receiveIceCandidate", callerId, candidate);
            }
        }

        public async Task toggleHand(bool isRaised)
        {
            var userId = Context.UserIdentifier;
            if (string.IsNullOrEmpty(userId))
            {
                throw new HubException("User is not authenticated.");
            }

            var roomIdString = await _connectionManager.GetRoomForConnectionAsync(Context.ConnectionId);
            if (string.IsNullOrEmpty(roomIdString))
            {
                throw new HubException("You must join a room first.");
            }

            await Clients.OthersInGroup(roomIdString).SendAsync("handStateChanged", userId, isRaised);
        }

        public async Task sendReaction(string emoji)
        {
            if (string.IsNullOrWhiteSpace(emoji) || emoji.Length > 16)
            {
                throw new HubException("Invalid reaction.");
            }

            var userId = Context.UserIdentifier;
            if (string.IsNullOrEmpty(userId))
            {
                throw new HubException("User is not authenticated.");
            }

            var roomIdString = await _connectionManager.GetRoomForConnectionAsync(Context.ConnectionId);
            if (string.IsNullOrEmpty(roomIdString))
            {
                throw new HubException("You must join a room first.");
            }

            await Clients.OthersInGroup(roomIdString).SendAsync("receiveReaction", userId, emoji.Trim());
        }

        public async Task sendMessage(string messageContent)
        {
            if (string.IsNullOrWhiteSpace(messageContent))
            {
                throw new HubException("Message content cannot be empty.");
            }

            if (messageContent.Length > MaxMessageLength)
            {
                throw new HubException($"Message content cannot exceed {MaxMessageLength} characters.");
            }

            try
            {
                var senderIdString = Context.UserIdentifier;
                if (string.IsNullOrEmpty(senderIdString) || !Guid.TryParse(senderIdString, out var senderId))
                {
                    _logger.LogWarning("SendMessage Error: SenderId is not a valid Guid.");
                    throw new HubException("Invalid sender identifier.");
                }

                var roomIdString = await _connectionManager.GetRoomForConnectionAsync(Context.ConnectionId);

                if (string.IsNullOrEmpty(roomIdString) || !Guid.TryParse(roomIdString, out var roomId))
                {
                    _logger.LogWarning("SendMessage Error: RoomId could not be found for connection {ConnectionId}.", Context.ConnectionId);
                    throw new HubException("You must join a room before sending messages.");
                }

                var message = new Message
                {
                    Id = Guid.NewGuid(),
                    RoomId = roomId,
                    SenderId = senderId,
                    Content = messageContent.Trim(),
                    SentAt = DateTime.UtcNow
                };

                _context.Messages.Add(message);
                await _context.SaveChangesAsync();

                var sender = await _context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == senderId);
                if (sender == null)
                {
                    _logger.LogWarning("SendMessage Warning: Sender with Id {SenderId} not found in Users table.", senderId);
                    return;
                }

                var senderNameParts = new[] { sender.FirstName, sender.MiddleName, sender.LastName };
                string senderName = string.Join(" ", senderNameParts.Where(s => !string.IsNullOrWhiteSpace(s)));

                var messageDto = new
                {
                    id = message.Id,
                    roomId = message.RoomId,
                    senderId = message.SenderId,
                    content = message.Content,
                    sentAt = message.SentAt,
                    senderName
                };

                await Clients.Group(roomIdString).SendAsync("receiveMessage", messageDto);
            }
            catch (HubException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Critical error in sendMessage for connection {ConnectionId}", Context.ConnectionId);
                throw new HubException("An error occurred while sending the message.");
            }
        }

        private async Task LeaveCurrentRoomAsync(string connectionId)
        {
            var (userId, roomIdStr) = _connectionManager.RemoveConnection(connectionId);

            if (userId != null && roomIdStr != null && Guid.TryParse(roomIdStr, out var roomId))
            {
                if (Context.Items.TryGetValue("ParticipantActivityId", out var activityIdObj) && activityIdObj is Guid activityId)
                {
                    var activity = await _context.ParticipantActivities.FindAsync(activityId);
                    if (activity != null && activity.LeaveTime == null)
                    {
                        activity.LeaveTime = DateTime.UtcNow;
                        await _context.SaveChangesAsync();
                    }
                    Context.Items.Remove("ParticipantActivityId");
                }

                await Groups.RemoveFromGroupAsync(connectionId, roomIdStr);

                var userStillInRoom = await _connectionManager.IsUserInRoomAsync(roomId, userId);
                if (!userStillInRoom)
                {
                    try
                    {
                        var db = _redis.GetDatabase();
                        var redisKey = $"active_users:{roomIdStr}";
                        await db.SetRemoveAsync(redisKey, userId);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Redis unavailable while removing user {UserId} from room {RoomId}", userId, roomIdStr);
                    }

                    await Clients.OthersInGroup(roomIdStr).SendAsync("userLeft", userId);
                    _logger.LogInformation("User {UserId} left room {RoomId}", userId, roomIdStr);
                }

                var roomLock = RoomSessionLocks.GetOrAdd(roomId, _ => new SemaphoreSlim(1, 1));
                await roomLock.WaitAsync();
                try
                {
                    var isRoomEmpty = await _connectionManager.IsRoomEmptyAsync(roomId);
                    if (isRoomEmpty)
                    {
                        var activeSession = await _context.RoomSessions
                            .FirstOrDefaultAsync(rs => rs.RoomId == roomId && rs.EndTime == null);
                        if (activeSession != null)
                        {
                            activeSession.EndTime = DateTime.UtcNow;
                            await _context.SaveChangesAsync();
                        }
                    }
                }
                finally
                {
                    roomLock.Release();
                }
            }
        }

        private async Task<RoomSession> GetOrCreateActiveRoomSession(Guid roomId)
        {
            var roomLock = RoomSessionLocks.GetOrAdd(roomId, _ => new SemaphoreSlim(1, 1));
            await roomLock.WaitAsync();
            try
            {
                var roomSession = await _context.RoomSessions
                    .FirstOrDefaultAsync(rs => rs.RoomId == roomId && rs.EndTime == null);

                if (roomSession == null)
                {
                    roomSession = new RoomSession
                    {
                        Id = Guid.NewGuid(),
                        RoomId = roomId,
                        StartTime = DateTime.UtcNow
                    };
                    _context.RoomSessions.Add(roomSession);
                    await _context.SaveChangesAsync();
                }

                return roomSession;
            }
            finally
            {
                roomLock.Release();
            }
        }

        private string GetIpAddress()
        {
            var httpContext = Context.GetHttpContext();
            if (httpContext == null)
            {
                return "Unknown";
            }

            var cfIp = httpContext.Request.Headers["CF-Connecting-IP"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(cfIp))
            {
                return cfIp;
            }

            var forwardedFor = httpContext.Request.Headers["X-Forwarded-For"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(forwardedFor))
            {
                return forwardedFor.Split(',')[0].Trim();
            }

            return httpContext.Connection.RemoteIpAddress?.ToString() ?? "Unknown";
        }
    }
}