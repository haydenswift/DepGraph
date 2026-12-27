using System.Net;
using System.Security.Cryptography;
using DepGraph.AI;
using DepGraph.Api.Analysis;
using DepGraph.Api.Integrations;
using DepGraph.Api.Upgrade;
using DepGraph.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace DepGraph.Api;

public sealed class DashboardServer : IAsyncDisposable
{
    private readonly WebApplication _app;

    private DashboardServer(WebApplication app, string address)
    {
        _app = app;
        Address = address;
    }

    public string Address { get; }

    public static async Task<DashboardServer> StartAsync(
        string repository, AnalysisDocument? analysis, string? model, Uri endpoint, int port,
        CancellationToken cancellationToken = default, bool endpointOverride = false)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        IIntegrationStore store = new SqliteIntegrationStore(repository);
        var saved = await store.LoadAsync(cancellationToken);
        var commandLine = model is null && !endpointOverride ? null
            : new OllamaCommandLineOverride(model?.Trim(), OllamaIntegrationService.Validate(
                new UpdateOllamaIntegrationRequest(true, model ?? "placeholder", endpoint.ToString())).Endpoint);
        var activeConnection = saved.Connections.FirstOrDefault(item => item.Id == saved.ActiveId);
        var effective = OllamaIntegrationService.Resolve(activeConnection is null ? null
            : new OllamaSettings(true, activeConnection.Model, activeConnection.Endpoint), commandLine);
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = [],
            ApplicationName = typeof(DashboardServer).Assembly.FullName,
            EnvironmentName = Environments.Production
        });
        builder.Configuration.Sources.Clear();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, port);
            options.Limits.MaxRequestBodySize = 64 * 1024;
        });
        builder.Services.AddProblemDetails();
        builder.Services.AddOpenApi();
        builder.Services.AddSingleton(_ =>
            new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
            {
                Timeout = TimeSpan.FromMinutes(2)
            });
        builder.Services.AddSingleton(services =>
            new DashboardState(analysis, effective is { Enabled: true }
                ? new OllamaProvider(new Uri(effective.Endpoint), effective.Model, services.GetRequiredService<HttpClient>())
                : null));
        builder.Services.AddSingleton<IOllamaIntegrationService>(services =>
            new OllamaIntegrationService(store, services.GetRequiredService<DashboardState>(),
                services.GetRequiredService<HttpClient>(), saved, commandLine));
        builder.Services.AddSingleton(services => new AnalysisCoordinator(
            repository, services.GetRequiredService<DashboardState>(),
            services.GetRequiredService<Microsoft.Extensions.Logging.ILogger<AnalysisCoordinator>>()));
        var app = builder.Build();
        try
        {
            app.UseExceptionHandler();
            app.UseStatusCodePages();
            app.MapUpgradeEndpoints(app.Services.GetRequiredService<DashboardState>(), token);
            app.MapAnalysisEndpoints();
            app.MapIntegrationEndpoints();
            app.MapOpenApi();
            await app.StartAsync(cancellationToken);
            var address = app.Services.GetRequiredService<IServer>().Features
                .Get<IServerAddressesFeature>()!.Addresses.Single();
            return new DashboardServer(app, address);
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    public Task WaitForShutdownAsync(CancellationToken cancellationToken = default) =>
        _app.WaitForShutdownAsync(cancellationToken);

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
