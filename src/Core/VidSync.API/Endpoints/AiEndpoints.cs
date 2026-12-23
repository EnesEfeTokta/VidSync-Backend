namespace VidSync.API.Endpoints;

public static class AiEndpoints
{
    public static IEndpointRouteBuilder MapAiEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/ai")
            .WithTags("AI")
            .RequireAuthorization();

        group.MapPost("/chatbot", (ChatbotRequest request) =>
        {
            if (string.IsNullOrWhiteSpace(request.Query))
            {
                return Results.BadRequest(new { message = "Query cannot be empty." });
            }

            return Results.Ok(new
            {
                response = $"AI chatbot endpoint active. Received query: {request.Query}"
            });
        });

        return app;
    }

    public sealed record ChatbotRequest(string Query);
}
