namespace VidSync.API.DTOs;

public class TranscriptSegmentDto
{
    public Guid Id { get; set; }
    public Guid RoomId { get; set; }
    public Guid SpeakerId { get; set; }
    public string Text { get; set; } = null!;
    public string Language { get; set; } = null!;
    public DateTime SpokenAt { get; set; }
    public string SpeakerName { get; set; } = null!;
}
