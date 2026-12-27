using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging;

namespace DepGraph.Api.Integrations;

internal static class IntegrationEndpoints
{
    public static void MapIntegrationEndpoints(this WebApplication app)
    {
        app.MapGet("/api/integrations/ollama", (IOllamaIntegrationService service, CancellationToken cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return TypedResults.Ok(service.Get());
        }).WithName("GetOllamaIntegration")
            .WithSummary("Get saved and active Ollama settings");

        app.MapPut("/api/integrations/ollama",
            async Task<Results<Ok<OllamaIntegrationResponse>, ProblemHttpResult>> (
                UpdateOllamaIntegrationRequest request, IOllamaIntegrationService service,
                CancellationToken cancellationToken) =>
        {
            try
            {
                return TypedResults.Ok(await service.SaveAsync(request, cancellationToken));
            }
            catch (ArgumentException exception)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, detail: exception.Message);
            }
        }).WithName("SaveOllamaIntegration")
            .WithSummary("Save or disable the Ollama integration");

        app.MapPost("/api/integrations/ollama/test",
            async Task<Results<Ok<OllamaConnectionResponse>, ProblemHttpResult>> (
                UpdateOllamaIntegrationRequest request, IOllamaIntegrationService service,
                ILoggerFactory loggerFactory, CancellationToken cancellationToken) =>
        {
            try
            {
                return TypedResults.Ok(await service.TestAsync(request, cancellationToken));
            }
            catch (ArgumentException exception)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, detail: exception.Message);
            }
            catch (HttpRequestException exception)
            {
                loggerFactory.CreateLogger("OllamaIntegration").LogWarning(exception, "Ollama connection test failed.");
                return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway,
                    detail: exception.StatusCode is null
                        ? "Could not connect to Ollama. Check the server and service logs."
                        : "The server responded but could not provide the Ollama model inventory. Check the service logs.");
            }
            catch (Exception exception) when (exception is JsonException or InvalidDataException)
            {
                loggerFactory.CreateLogger("OllamaIntegration").LogWarning(exception, "Invalid Ollama model inventory.");
                return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway,
                    detail: "The server returned an invalid Ollama model inventory. Check the service logs.");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status504GatewayTimeout,
                    detail: "The Ollama connection test timed out.");
            }
        }).WithName("TestOllamaIntegration")
            .WithSummary("Check server reachability and model availability without inference");
    }
}
