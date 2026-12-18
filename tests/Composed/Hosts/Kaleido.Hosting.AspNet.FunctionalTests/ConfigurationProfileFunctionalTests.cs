using Kaleido.Clients;
using Kaleido.Mcp;
using Kaleido.Registry.Router;
using Kaleido.Transport.Client.Calls;
using Kaleido.Transport.Client.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kaleido.Hosting.AspNet.FunctionalTests;

public sealed class ConfigurationProfileFunctionalTests
{
    [Theory]
    [InlineData("direct-service")]
    [InlineData("central-participant")]
    [InlineData("authority")]
    [InlineData("combined-router")]
    [InlineData("mcp-reader")]
    [InlineData("local-development")]
    public async Task CheckedInProfile_BindsItsOwnersAndSelectsTheIntendedHostRole(string profile)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "docs", "guide", "examples", $"{profile}.json")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        var path = Path.Combine(directory.FullName, "docs", "guide", "examples", $"{profile}.json");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        builder.Configuration.AddJsonFile(path);
        var kaleido = builder.Services.AddKaleido(builder.Configuration, new()
        {
            Assemblies = [typeof(KaleidoHttpCompositionFunctionalTests).Assembly],
            TypeFilter = profile == "central-participant"
                ? type => type.Namespace == typeof(Scenarios.ReviewOrderStep).Namespace
                : _ => false,
        });

        switch (profile)
        {
            case "direct-service":
            case "central-participant":
            case "local-development":
                kaleido.AddHosting().AddInMemoryProviders();
                if (profile != "local-development")
                {
                    kaleido.AddClients();
                }
                break;
            case "authority":
                kaleido.AddCentralRegistry().AddInMemoryRegistryStore();
                break;
            case "combined-router":
                kaleido.AddCentralRegistryRouter().AddInMemoryRegistryStore();
                break;
            case "mcp-reader":
                kaleido.AddServer().AddClients().AddHttp().AddMcp();
                break;
        }

        await using var app = builder.Build();
        Assert.Equal(builder.Configuration["Kaleido:ServiceName"], app.Services.GetRequiredService<KaleidoServiceOptions>().ServiceName);
        var hosted = app.Services.GetServices<IHostedService>().Select(service => service.GetType().Name).ToArray();
        var isPublisher = profile == "central-participant";
        Assert.Equal(isPublisher || profile == "mcp-reader", hosted.Contains("CentralRegistrySync"));
        Assert.Equal(isPublisher || profile == "mcp-reader", hosted.Contains("ControlRegistryRegistrar"));

        if (profile is "direct-service" or "central-participant" or "mcp-reader")
        {
            var client = app.Services.GetRequiredService<KaleidoClientOptions>();
            Assert.Equal(profile != "direct-service", client.BaseUrl is not null);
            Assert.Equal(profile == "direct-service", client.Targets.Count != 0);
            Assert.Equal(profile == "mcp-reader" ? KaleidoOnBehalfOfCalls.Exchange : KaleidoOnBehalfOfCalls.Forward, client.OnBehalfOfCalls);
        }

        if (profile is "authority" or "combined-router")
        {
            var authority = app.Services.GetRequiredService<KaleidoRegistryOptions>();
            Assert.Equal("RegistryRegistrantApp", authority.RegistrantPolicy);
            Assert.Equal("RegistryReaderApp", authority.ReaderPolicy);
            Assert.StartsWith("kaleido:registry:", authority.Cache.KeyPrefix, StringComparison.Ordinal);
            Assert.DoesNotContain("CentralRegistrySync", hosted);
        }

        if (profile == "combined-router")
        {
            Assert.Equal("orders", builder.Configuration["Kaleido:Registry:Router:Targets:0:ServiceName"]);
            Assert.Contains("RegistryRouterProxyConfigProvider", hosted);
        }

        if (profile == "mcp-reader")
        {
            Assert.Equal(5, app.Services.GetRequiredService<KaleidoMcpOptions>().MaxElicitationRounds);
        }

        if (profile == "local-development")
        {
            Assert.Equal(KaleidoAuthorizationMode.None, app.Services.GetRequiredService<KaleidoServerOptions>().AuthorizationMode);
            Assert.DoesNotContain("ControlRegistryRegistrar", hosted);
        }
    }
}
