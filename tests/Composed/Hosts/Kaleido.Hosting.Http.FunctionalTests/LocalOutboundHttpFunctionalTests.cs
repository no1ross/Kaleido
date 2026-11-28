using System.Net;
using Kaleido.Clients.Http;
using Kaleido.Process.Client;
using Kaleido.Queryable.Client;
using Kaleido.Registry.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;

namespace Kaleido.Hosting.Http.FunctionalTests;

public sealed class LocalOutboundHttpFunctionalTests
{
    [Fact]
    public async Task KnownVersion_CallsOnlyTheTargetsLocalCatalogWithoutACentralAuthority()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "catalog",
            ServiceVersion = "2",
            Assemblies = [typeof(LocalOutboundHttpFunctionalTests).Assembly],
            TypeFilter = type => type == typeof(Scenarios.CatalogSource)
                || type == typeof(Scenarios.ReviewOrderStep)
                || type == typeof(Scenarios.ReviewOrderHandler),
        })
            .AddHttpHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } })
            .AddInMemoryProviders();
        await using var target = builder.Build();
        target.MapKaleido();
        await target.StartAsync(TestContext.Current.CancellationToken);

        using var consumer = Host.CreateDefaultBuilder()
            .UseDefaultServiceProvider((_, options) =>
            {
                options.ValidateScopes = true;
                options.ValidateOnBuild = true;
            })
            .ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Kaleido:BaseUrl"] = "https://localhost/",
            }))
            .ConfigureServices((context, services) =>
            {
                services.AddKaleido(context.Configuration, new()
                {
                    ServiceName = "reader",
                    ServiceVersion = "1",
                    Assemblies = [typeof(LocalOutboundHttpFunctionalTests).Assembly],
                    TypeFilter = _ => false,
                }).AddHttpClients();
                services.Configure<HttpClientFactoryOptions>("kaleido-registry", options =>
                    options.HttpMessageHandlerBuilderActions.Add(handlers => handlers.PrimaryHandler = target.GetTestServer().CreateHandler()));
                services.Configure<HttpClientFactoryOptions>("kaleido-queryable", options =>
                    options.HttpMessageHandlerBuilderActions.Add(handlers => handlers.PrimaryHandler = target.GetTestServer().CreateHandler()));
                services.Configure<HttpClientFactoryOptions>("kaleido-process", options =>
                    options.HttpMessageHandlerBuilderActions.Add(handlers => handlers.PrimaryHandler = target.GetTestServer().CreateHandler()));
            })
            .Build();
        await consumer.StartAsync(TestContext.Current.CancellationToken);
        using var scope = consumer.Services.CreateScope();
        var factory = scope.ServiceProvider.GetRequiredService<IKaleidoQueryableClientFactory>();
        var client = factory.GetClient("catalog", "2");

        var result = await client.QuerySourceAsync<Scenarios.CatalogRecord>(nameof(Scenarios.CatalogSource), new QueryRequest(), TestContext.Current.CancellationToken);

        Assert.Equal("one", Assert.Single(result.Results).Name);
        var processor = scope.ServiceProvider.GetRequiredService<IKaleidoProcessorClientFactory>();
        var step = await processor.GetClient("catalog", "2").ExecuteStepAsync(
            new Scenarios.ReviewOrderStep { Code = "A-1" }, processId: null, idempotencyKey: null,
            TestContext.Current.CancellationToken);
        Assert.Equal(StepExecutionStatus.Completed, Assert.Single(step.Steps).ExecutionStatus);
        await Assert.ThrowsAsync<KaleidoRegistryClientException>(() =>
            factory.GetClient("catalog").QuerySourceAsync<Scenarios.CatalogRecord>(nameof(Scenarios.CatalogSource), new QueryRequest(), TestContext.Current.CancellationToken));
        using var central = await target.GetTestClient().GetAsync("/registry", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, central.StatusCode);
        await consumer.StopAsync(TestContext.Current.CancellationToken);
    }
}
