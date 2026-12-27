using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DepGraph.AI.Upgrade;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging;

namespace DepGraph.Api.Upgrade;

internal static class UpgradeEndpoints
{
    public static void MapUpgradeEndpoints(this WebApplication app, DashboardState dashboard, string token)
    {
        app.Use(async (context, next) =>
        {
            var expectedHost = $"127.0.0.1:{context.Connection.LocalPort}";
            if (context.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote) ||
                !string.Equals(context.Request.Host.Value, expectedHost, StringComparison.Ordinal))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["X-Frame-Options"] = "DENY";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers.ContentSecurityPolicy =
                "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; img-src data:; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

            if (context.Request.Path.StartsWithSegments("/api"))
            {
                var origin = $"http://{expectedHost}";
                var suppliedOrigin = context.Request.Headers.Origin.ToString();
                var supplied = Encoding.UTF8.GetBytes(context.Request.Headers["X-DepGraph-Token"].ToString());
                var expected = Encoding.UTF8.GetBytes(token);
                if (!(string.Equals(suppliedOrigin, origin, StringComparison.Ordinal) ||
                    (HttpMethods.IsGet(context.Request.Method) && suppliedOrigin.Length == 0)) ||
                    !CryptographicOperations.FixedTimeEquals(supplied, expected))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }
            }
            await next();
        });

        app.MapGet("/", () => TypedResults.Content(dashboard.GenerateHtml(token), "text/html; charset=utf-8"))
            .WithName("GetDashboard")
            .WithSummary("Open the local dashboard");

        app.MapPost("/api/upgrade-context", Results<Ok<UpgradeContextResponse>, ProblemHttpResult> (
            CreateUpgradeContextRequest request, CancellationToken cancellationToken) =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return TypedResults.Ok(dashboard.GetUpgradeService().CreateContext(request));
            }
            catch (ArgumentException exception)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, detail: exception.Message);
            }
            catch (InvalidOperationException exception)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, detail: exception.Message);
            }
        }).WithName("CreateUpgradeContext")
            .WithSummary("Preview the exact local model request");

        app.MapPost("/api/upgrade-plan", async Task<Results<Ok<UpgradePlanResponse>, ProblemHttpResult>> (
            CreateUpgradePlanRequest request, ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            try
            {
                return TypedResults.Ok(await dashboard.GetUpgradeService().CreatePlanAsync(request, cancellationToken));
            }
            catch (ArgumentException exception)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, detail: exception.Message);
            }
            catch (InvalidOperationException exception)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, detail: exception.Message);
            }
            catch (Exception exception) when (exception is HttpRequestException or JsonException or InvalidDataException)
            {
                loggerFactory.CreateLogger("UpgradePlan").LogWarning(exception, "Local model request failed.");
                return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway,
                    detail: "The local model request failed or returned an invalid plan. Check the service logs.");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status504GatewayTimeout,
                    detail: "The local model request timed out.");
            }
        }).WithName("CreateUpgradePlan")
            .WithSummary("Generate a plan using a previously reviewed context");
    }
}
