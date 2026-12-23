using System.Security.Claims;
using VidSync.Domain.Interfaces;

namespace VidSync.API.Endpoints;

public static class TestEndpoints
{
    public static IEndpointRouteBuilder MapTestEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/test").WithTags("Test");

        group.MapGet("/", () => Results.Ok("API is working!"));

        group.MapPost("/send-test-email", async (
            ClaimsPrincipal user,
            IEmailService emailService,
            string? toEmail = null) =>
        {
            var recipient = !string.IsNullOrWhiteSpace(toEmail)
                ? toEmail
                : user.FindFirstValue(ClaimTypes.Email);

            if (string.IsNullOrWhiteSpace(recipient))
            {
                return Results.BadRequest(new { message = "Recipient email is required." });
            }

            await emailService.SendEmailAsync(recipient, "Test Email", "<h1>This is a test email</h1>");
            return Results.Ok("Test email sent.");
        }).RequireAuthorization();

        return app;
    }
}
