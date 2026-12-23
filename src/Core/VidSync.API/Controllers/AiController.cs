using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VidSync.Domain.Interfaces;

namespace VidSync.API.Controllers;

[Route("api/[controller]")]
[ApiController]
[Authorize]
public class AiController : ControllerBase
{
    private readonly IAiServiceClient _aiServiceClient;

    public AiController(IAiServiceClient aiServiceClient)
    {
        _aiServiceClient = aiServiceClient;
    }

    public sealed class ChatbotRequest
    {
        [Required]
        [MaxLength(2000)]
        public string Query { get; set; } = string.Empty;
    }

    [HttpPost("chatbot")]
    public async Task<IActionResult> Chatbot([FromBody] ChatbotRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Query))
        {
            return BadRequest(new { message = "Query cannot be empty." });
        }

        try
        {
            var reply = await _aiServiceClient.AskChatbotAsync(request.Query.Trim(), cancellationToken);
            return Ok(new { response = reply });
        }
        catch (HttpRequestException ex)
        {
            return StatusCode(502, new { message = "AI service is currently unavailable.", detail = ex.Message });
        }
    }
}
