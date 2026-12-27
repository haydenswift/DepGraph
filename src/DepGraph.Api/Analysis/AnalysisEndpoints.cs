using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace DepGraph.Api.Analysis;

internal static class AnalysisEndpoints
{
    public static void MapAnalysisEndpoints(this WebApplication app)
    {
        app.MapGet("/api/analysis", (AnalysisCoordinator analysis) => TypedResults.Ok(analysis.GetStatus()))
            .WithName("GetAnalysisStatus")
            .WithSummary("Get analysis progress");

        app.MapPost("/api/analysis", Results<Accepted<AnalysisStatusResponse>, Conflict<AnalysisStatusResponse>>
            (AnalysisCoordinator analysis) =>
        {
            if (!analysis.TryStart())
                return TypedResults.Conflict(analysis.GetStatus());
            return TypedResults.Accepted("/api/analysis", analysis.GetStatus());
        }).WithName("StartAnalysis")
            .WithSummary("Start repository analysis and regenerate the offline report");
    }
}
