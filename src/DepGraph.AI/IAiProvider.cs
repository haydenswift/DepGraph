namespace DepGraph.AI;

public sealed record AiRequest(string Endpoint, string Model, string Body);

public interface IAiProvider
{
    AiRequest PrepareRequest(string instructions, string context);

    // Generate must send the prepared request without changing its reviewed destination or body.
    Task<string> GenerateAsync(AiRequest request, CancellationToken cancellationToken);
}
