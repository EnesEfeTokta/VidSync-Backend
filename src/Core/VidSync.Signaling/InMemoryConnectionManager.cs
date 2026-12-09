using System.Collections.Concurrent;

namespace VidSync.Signaling
{
    public class InMemoryConnectionManager : IConnectionManager
    {
        private readonly ConcurrentDictionary<string, string> _connectionToRoomMap = new();
        private readonly ConcurrentDictionary<string, string> _connectionToUserMap = new();
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _userConnectionsMap = new();

        public void AddConnection(string connectionId, string userId, Guid roomId)
        {
            var roomIdStr = roomId.ToString();
            _connectionToUserMap[connectionId] = userId;
            _connectionToRoomMap[connectionId] = roomIdStr;

            var connections = _userConnectionsMap.GetOrAdd(userId, _ => new ConcurrentDictionary<string, byte>());
            connections[connectionId] = 0;
        }

        public (string? UserId, string? RoomId) RemoveConnection(string connectionId)
        {
            _connectionToRoomMap.TryRemove(connectionId, out var roomId);
            if (_connectionToUserMap.TryRemove(connectionId, out var userId))
            {
                if (_userConnectionsMap.TryGetValue(userId, out var connections))
                {
                    connections.TryRemove(connectionId, out _);
                    if (connections.IsEmpty)
                    {
                        _userConnectionsMap.TryRemove(userId, out _);
                    }
                }
            }
            return (userId, roomId);
        }

        public Task<string?> GetConnectionIdAsync(string userId)
        {
            if (_userConnectionsMap.TryGetValue(userId, out var connections))
            {
                var connectionId = connections.Keys.FirstOrDefault();
                return Task.FromResult<string?>(connectionId);
            }
            return Task.FromResult<string?>(null);
        }

        public Task<IEnumerable<string>> GetUsersInRoomAsync(Guid roomId, string? excludeConnectionId = null)
        {
            var roomIdStr = roomId.ToString();
            var users = _connectionToRoomMap
                .Where(kvp => kvp.Value == roomIdStr && kvp.Key != excludeConnectionId)
                .Select(kvp => _connectionToUserMap.GetValueOrDefault(kvp.Key))
                .Where(userId => userId != null)
                .Select(userId => userId!)
                .Distinct()
                .ToList();

            return Task.FromResult<IEnumerable<string>>(users);
        }

        public Task<string?> GetRoomForConnectionAsync(string connectionId)
        {
            _connectionToRoomMap.TryGetValue(connectionId, out var roomId);
            return Task.FromResult(roomId);
        }

        public Task<bool> IsUserInRoomAsync(Guid roomId, string userId)
        {
            var roomIdStr = roomId.ToString();
            var isInRoom = _connectionToRoomMap.Any(kvp =>
                kvp.Value == roomIdStr &&
                _connectionToUserMap.TryGetValue(kvp.Key, out var mappedUserId) &&
                mappedUserId == userId);

            return Task.FromResult(isInRoom);
        }

        public Task<bool> IsRoomEmptyAsync(Guid roomId)
        {
            var roomIdStr = roomId.ToString();
            var isEmpty = !_connectionToRoomMap.Values.Any(r => r == roomIdStr);
            return Task.FromResult(isEmpty);
        }
    }
}