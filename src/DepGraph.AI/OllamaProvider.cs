using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace DepGraph.AI;

public sealed class OllamaProvider : IAiProvider
{
    private const int MaxResponseCharacters = 256_000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly Uri _endpoint;
    private readonly string _model;
    private readonly HttpClient _client;

    /// <remarks>The supplied client must disable proxies and redirects to keep requests local.</remarks>
    public OllamaProvider(Uri endpoint, string model, HttpClient client)
    {
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme != Uri.UriSchemeHttp || endpoint.Host != "127.0.0.1" ||
            !string.IsNullOrEmpty(endpoint.UserInfo) || !string.IsNullOrEmpty(endpoint.Query) ||
            !string.IsNullOrEmpty(endpoint.Fragment))
            throw new ArgumentException("The model endpoint must be an HTTP URL on 127.0.0.1 without credentials, query, or fragment.", nameof(endpoint));
        if (string.IsNullOrWhiteSpace(model) || model.Length > 200)
            throw new ArgumentException("A model name of at most 200 characters is required.", nameof(model));

        _endpoint = endpoint;
        _model = model.Trim();
        _client = client;
    }

    public AiRequest PrepareRequest(string instructions, string context)
    {
        var body = JsonSerializer.Serialize(new
        {
            model = _model,
            stream = false,
            response_format = new { type = "json_object" },
            messages = new[]
            {
                new { role = "system", content = instructions },
                new { role = "user", content = context }
            }
        }, JsonOptions);
        return new AiRequest(_endpoint.ToString(), _model, body);
    }

    public async Task<string> GenerateAsync(AiRequest request, CancellationToken cancellationToken)
    {
        if (!string.Equals(request.Endpoint, _endpoint.ToString(), StringComparison.Ordinal) ||
            !string.Equals(request.Model, _model, StringComparison.Ordinal))
            throw new ArgumentException("The reviewed request does not match the configured model endpoint.");

        using var message = new HttpRequestMessage(HttpMethod.Post, _endpoint);
        message.Content = new StringContent(request.Body, Encoding.UTF8, "application/json");
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await _client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"The local model server returned HTTP {(int)response.StatusCode}.",
                null, response.StatusCode);
        if (response.Content.Headers.ContentLength > MaxResponseCharacters * 4L)
            throw new InvalidDataException("The local model response is too large.");
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var buffer = new char[4096];
        var text = new StringBuilder();
        int read;
        while ((read = await reader.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (text.Length + read > MaxResponseCharacters)
                throw new InvalidDataException("The local model response is too large.");
            text.Append(buffer, 0, read);
        }

        using var envelope = JsonDocument.Parse(text.ToString());
        if (envelope.RootElement.ValueKind != JsonValueKind.Object ||
            !envelope.RootElement.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0 ||
            choices[0].ValueKind != JsonValueKind.Object ||
            !choices[0].TryGetProperty("message", out var modelMessage) ||
            modelMessage.ValueKind != JsonValueKind.Object ||
            !modelMessage.TryGetProperty("content", out var content) ||
            content.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("The local model returned an invalid response.");
        return content.GetString()!;
    }
}
