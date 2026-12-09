using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using VidSync.Domain.Interfaces;

namespace VidSync.API.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class TestController : ControllerBase
    {
        private readonly IEmailService _emailService;

        public TestController(IEmailService emailService)
        {
            _emailService = emailService;
        }

        [HttpGet]
        public IActionResult Get()
        {
            return Ok("API is working!");
        }

        [Authorize]
        [HttpPost("send-test-email")]
        public async Task<IActionResult> SendTestEmail([FromQuery] string? toEmail = null)
        {
            var recipient = !string.IsNullOrWhiteSpace(toEmail)
                ? toEmail
                : User.FindFirstValue(ClaimTypes.Email);

            if (string.IsNullOrWhiteSpace(recipient))
            {
                return BadRequest(new { message = "Recipient email is required." });
            }

            await _emailService.SendEmailAsync(recipient, "Test Email", "<h1>This is a test email</h1>");
            return Ok("Test email sent.");
        }
    }
}
