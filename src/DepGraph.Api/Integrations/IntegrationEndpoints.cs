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
        app.MapGet("/api/integrations", (IOllamaIntegrationService service, CancellationToken cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return TypedResults.Ok(service.GetConnections());
        }).WithName("ListIntegrations").WithSummary("List saved AI connections and the effective configuration");

        app.MapGet("/api/integrations/{id}",
            Results<Ok<IntegrationConnection>, NotFound> (string id, IOllamaIntegrationService service,
                CancellationToken cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var connection = service.GetConnections().Connections.FirstOrDefault(item => item.Id == id);
            return connection is null ? TypedResults.NotFound() : TypedResults.Ok(connection);
        }).WithName("GetIntegration").WithSummary("Get a saved AI connection");

        app.MapPost("/api/integrations",
            async Task<Results<Created<IntegrationConnection>, ProblemHttpResult>> (
                SaveIntegrationRequest request, IOllamaIntegrationService service, CancellationToken cancellationToken) =>
        {
            try
            {
                var connection = await service.CreateAsync(request, cancellationToken);
                return TypedResults.Created($"/api/integrations/{connection.Id}", connection);
            }
            catch (ArgumentException exception)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, detail: exception.Message);
            }
            catch (IntegrationWriteConflictException exception)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, detail: exception.Message);
            }
        }).WithName("CreateIntegration").WithSummary("Create and activate an AI connection");

        app.MapPut("/api/integrations/{id}",
            async Task<Results<Ok<IntegrationConnection>, NotFound, ProblemHttpResult>> (
                string id, SaveIntegrationRequest request, IOllamaIntegrationService service, CancellationToken cancellationToken) =>
        {
            try { return TypedResults.Ok(await service.UpdateAsync(id, request, cancellationToken)); }
            catch (KeyNotFoundException) { return TypedResults.NotFound(); }
            catch (ArgumentException exception)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, detail: exception.Message);
            }
            catch (IntegrationWriteConflictException exception)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, detail: exception.Message);
            }
        }).WithName("UpdateIntegration").WithSummary("Update a saved AI connection");

        app.MapPut("/api/integrations/{id}/activation",
            async Task<Results<Ok<IntegrationListResponse>, NotFound, ProblemHttpResult>> (
                string id, IOllamaIntegrationService service, CancellationToken cancellationToken) =>
        {
            try { return TypedResults.Ok(await service.ActivateAsync(id, cancellationToken)); }
            catch (KeyNotFoundException) { return TypedResults.NotFound(); }
            catch (IntegrationWriteConflictException exception)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, detail: exception.Message);
            }
        }).WithName("ActivateIntegration").WithSummary("Activate a saved AI connection");

        app.MapDelete("/api/integrations/active",
            async Task<Results<Ok<IntegrationListResponse>, ProblemHttpResult>> (
                IOllamaIntegrationService service, CancellationToken cancellationToken) =>
        {
            try { return TypedResults.Ok(await service.ActivateAsync(null, cancellationToken)); }
            catch (IntegrationWriteConflictException exception)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, detail: exception.Message);
            }
        })
            .WithName("DisableIntegration").WithSummary("Disable the active AI connection");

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
            catch (IntegrationWriteConflictException exception)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, detail: exception.Message);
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
