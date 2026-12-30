using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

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

        app.MapPost("/api/upgrade-bundle", Results<FileContentHttpResult, ProblemHttpResult> (
            PackageHandoffBundleRequest request) =>
        {
            try
            {
                var bundle = dashboard.CreatePackageHandoffBundle(request.PackageId);
                return TypedResults.File(bundle.Content, "application/zip", bundle.FileName);
            }
            catch (ArgumentException exception)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, detail: exception.Message);
            }
            catch (InvalidOperationException exception)
            {
                return TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, detail: exception.Message);
            }
        }).WithName("DownloadPackageHandoffBundle")
            .WithSummary("Download generated package knowledge as an AI handoff bundle");

        app.MapPost("/api/upgrade-context", () => TypedResults.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            detail: "AI upgrade planning is not currently available."))
            .WithName("CreateUpgradeContext");
        app.MapPost("/api/upgrade-plan", () => TypedResults.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            detail: "AI upgrade planning is not currently available."))
            .WithName("CreateUpgradePlan");
    }

    private sealed record PackageHandoffBundleRequest(string PackageId);
}
