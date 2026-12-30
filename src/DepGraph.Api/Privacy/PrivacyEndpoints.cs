using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace DepGraph.Api.Privacy;

internal static class PrivacyEndpoints
{
    public static void MapPrivacyEndpoints(this WebApplication app)
    {
        app.MapGet("/api/privacy", async (PrivacyService service, ILoggerFactory logger, CancellationToken cancellationToken) =>
            await Execute(() => service.GetAsync(cancellationToken), logger));
        app.MapPut("/api/privacy", async (PrivacySettings settings, PrivacyService service, ILoggerFactory logger, CancellationToken cancellationToken) =>
            await Execute(() => service.SaveAsync(settings, cancellationToken), logger));
        app.MapPost("/api/privacy/osv/refresh", async (PrivacyService service, ILoggerFactory logger, CancellationToken cancellationToken) =>
            await Execute(() => service.RefreshAsync(cancellationToken), logger));
    }

    private static async Task<IResult> Execute(Func<Task<PrivacyStatus>> operation, ILoggerFactory logger)
    {
        try { return TypedResults.Ok(await operation()); }
        catch (InvalidOperationException exception)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status403Forbidden, detail: exception.Message);
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidDataException or IOException or JsonException or UnauthorizedAccessException)
        {
            logger.CreateLogger("Privacy").LogWarning(exception, "Privacy settings or OSV dataset operation failed.");
            return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway,
                detail: "Could not read settings or update the OSV dataset. Check the service logs and local files.");
        }
        catch (OperationCanceledException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status504GatewayTimeout,
                detail: "The OSV operation timed out or was cancelled.");
        }
    }
}
