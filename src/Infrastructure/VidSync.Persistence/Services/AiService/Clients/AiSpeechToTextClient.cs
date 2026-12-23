using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using VidSync.Domain.Interfaces;

namespace VidSync.Persistence.Services.AiService.Clients;

public class AiSpeechToTextClient : ISpeechToTextService
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<AiSpeechToTextClient> _logger;

    public AiSpeechToTextClient(HttpClient httpClient, ILogger<AiSpeechToTextClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    public async Task<string?> TranscribeChunkAsync(byte[] audioBytes, string language = "tr-TR", CancellationToken cancellationToken = default)
    {
        if (audioBytes == null || audioBytes.Length == 0)
        {
            return null;
        }

        try
        {
            using var content = new MultipartFormDataContent();
            var audioContent = new ByteArrayContent(audioBytes);
            audioContent.Headers.ContentType = MediaTypeHeaderValue.Parse("audio/webm");
            content.Add(audioContent, "file", "chunk.webm");
            content.Add(new StringContent(language), "language");

            using var response = await _httpClient.PostAsync("transcribe", content, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("AI STT endpoint returned status {StatusCode}", response.StatusCode);
                return null;
            }

            var result = await response.Content.ReadFromJsonAsync<TranscriptionApiResponse>(cancellationToken: cancellationToken);
            return string.IsNullOrWhiteSpace(result?.Text) ? null : result.Text.Trim();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to transcribe audio chunk via AI service");
            return null;
        }
    }

    private sealed class TranscriptionApiResponse
    {
        [JsonPropertyName("text")]
        public string? Text { get; set; }
    }
}
