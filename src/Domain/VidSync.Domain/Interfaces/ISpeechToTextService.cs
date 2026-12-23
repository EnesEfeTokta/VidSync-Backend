namespace VidSync.Domain.Interfaces;

public interface ISpeechToTextService
{
    Task<string?> TranscribeChunkAsync(byte[] audioBytes, string language = "tr-TR", CancellationToken cancellationToken = default);
}
