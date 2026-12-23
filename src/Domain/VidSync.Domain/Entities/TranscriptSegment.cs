namespace VidSync.Domain.Entities;

public class TranscriptSegment
{
    public Guid Id { get; set; }
    public Guid RoomId { get; set; }
    public Guid SpeakerId { get; set; }
    public string Text { get; set; } = null!;
    public string Language { get; set; } = "tr-TR";
    public DateTime SpokenAt { get; set; }
    public User Speaker { get; set; } = null!;
    public Room Room { get; set; } = null!;
}
