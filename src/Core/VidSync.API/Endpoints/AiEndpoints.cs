using VidSync.API.Services;
using VidSync.Domain.Interfaces;

namespace VidSync.API.Endpoints;

public static class AiEndpoints
{
    public static IEndpointRouteBuilder MapAiEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/ai")
            .WithTags("AI")
            .RequireAuthorization();

        group.MapPost("/chatbot", async (
            ChatbotRequest request,
            IAiServiceClient aiServiceClient,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.Query))
            {
                return Results.BadRequest(new { message = "Query cannot be empty." });
            }

            try
            {
                var answer = await aiServiceClient.AskChatbotAsync(request.Query.Trim(), cancellationToken);
                return Results.Ok(new { response = answer });
            }
            catch (HttpRequestException ex)
            {
                return Results.Json(
                    new { message = "The AI chatbot service is currently unavailable.", details = ex.Message },
                    statusCode: StatusCodes.Status502BadGateway);
            }
        });

        group.MapGet("/models", async (
            IOllamaService ollamaService,
            ModelPullBackgroundService pullService,
            CancellationToken cancellationToken) =>
        {
            var models = await ollamaService.GetModelsWithCompatibilityAsync(cancellationToken);
            var activeModel = await ollamaService.GetActiveModelAsync(cancellationToken);
            var pullStatus = pullService.GetCurrentStatus();

            return Results.Ok(new
            {
                activeModel,
                pullStatus,
                models
            });
        });

        group.MapPost("/models/pull", async (
            PullModelRequest request,
            IOllamaService ollamaService,
            ModelPullBackgroundService pullService,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.ModelTag))
            {
                return Results.BadRequest(new { message = "ModelTag cannot be empty." });
            }

            var tag = request.ModelTag.Trim();
            if (!request.Force)
            {
                var models = await ollamaService.GetModelsWithCompatibilityAsync(cancellationToken);
                var catalogMatch = models.FirstOrDefault(m => string.Equals(m.Tag, tag, StringComparison.OrdinalIgnoreCase));
                if (catalogMatch != null && !catalogMatch.IsCompatible)
                {
                    return Results.BadRequest(new
                    {
                        message = $"Model '{tag}' is not compatible with current server resources: {catalogMatch.CompatibilityReason}"
                    });
                }
            }

            if (!pullService.TryEnqueuePull(tag))
            {
                return Results.Conflict(new { message = "Another model download is already in progress." });
            }

            return Results.Accepted($"/api/ai/models/pull-status", new
            {
                message = $"Model '{tag}' download started.",
                modelTag = tag
            });
        });

        group.MapGet("/models/pull-status", (ModelPullBackgroundService pullService) =>
        {
            var status = pullService.GetCurrentStatus();
            return status == null
                ? Results.Ok(new { status = "idle" })
                : Results.Ok(status);
        });

        group.MapPost("/models/select", async (
            SelectModelRequest request,
            IOllamaService ollamaService,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.ModelTag))
            {
                return Results.BadRequest(new { message = "ModelTag cannot be empty." });
            }

            await ollamaService.SetActiveModelAsync(request.ModelTag, cancellationToken);
            return Results.Ok(new { activeModel = request.ModelTag.Trim() });
        });

        group.MapDelete("/models/{*modelTag}", async (
            string modelTag,
            IOllamaService ollamaService,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(modelTag))
            {
                return Results.BadRequest(new { message = "ModelTag cannot be empty." });
            }

            try
            {
                await ollamaService.DeleteModelAsync(modelTag, cancellationToken);
                return Results.NoContent();
            }
            catch (HttpRequestException ex)
            {
                return Results.Json(
                    new { message = "Failed to delete model from Ollama.", details = ex.Message },
                    statusCode: StatusCodes.Status502BadGateway);
            }
        });

        return app;
    }

    public sealed record ChatbotRequest(string Query);
    public sealed record PullModelRequest(string ModelTag, bool Force = false);
    public sealed record SelectModelRequest(string ModelTag);
}
