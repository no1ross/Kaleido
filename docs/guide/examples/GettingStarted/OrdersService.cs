using Kaleido.Clients;
using Kaleido.Guide.Examples.Callers;
using Kaleido.Guide.Examples.Queries;
using Kaleido.Queryable.Runtime;
using Kaleido.Transport.Client.Calls;
using Kaleido.Transport.Client.Registration;
using Kaleido.Hosting.AspNet;
using Kaleido.Transport.AspNet;
using Kaleido.Mcp;
using Kaleido.Provider.InMemory;
using Kaleido.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Guide.Examples.GettingStarted;

// The getting-started service's registration, as a host's Program.cs would make it.
public static class OrdersService
{
    public static void AddOrders(IServiceCollection services, IConfiguration configuration) =>
        AddOrdersCore(services, configuration);

    // The MCP reader recipe also installs outbound clients; the basic service needs neither gateway nor clients.
    public static void AddOrdersWithCentralRegistry(IServiceCollection services, IConfiguration configuration) =>
        AddOrdersCore(services, configuration).AddClients();

    public static void AddEfCoreQueryExecutor(IServiceCollection services)
    {
        // snippet: queries-ef-core-registration
        services.AddSingleton(typeof(IQueryContextExecutor<>), typeof(EfCoreQueryContextExecutor<>));
        // end snippet
    }

    private static IKaleidoBuilder AddOrdersCore(IServiceCollection services, IConfiguration configuration)
    {
        // snippet: getting-started-host
        services.AddSingleton<OrderBook>();

        var orders = services.AddKaleido(configuration, new()
        {
            ServiceName = "orders",
            ServiceVersion = "1",
            Assemblies = [typeof(OrderSource).Assembly],
        })
            .AddHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } }) // local evaluation only
            .AddInMemoryProviders();  // local evaluation only: nothing survives a restart
        // end snippet
        return orders;
    }

    public static void MapOrders(IEndpointRouteBuilder endpoints)
    {
        // snippet: getting-started-map
        endpoints.MapKaleido();
        // end snippet
    }

    // A reader-only MCP host publishes the orders service's tools from the central Registry
    // and calls its published route through the single gateway client (Kaleido:Client:BaseUrl).
    public static void AddOrdersWithMcp(IServiceCollection services, IConfiguration configuration)
    {
        // snippet: getting-started-mcp
        services.AddAuthentication("Bearer").AddJwtBearer(options =>
        {
            options.Authority = configuration["Authentication:Authority"];
            options.Audience = configuration["Authentication:Audience"];
        });
        services.AddAuthorization();

        services.AddKaleido(configuration, new()
        {
            ServiceName = "mcp-reader",
            ServiceVersion = "1",
            Assemblies = [typeof(OrderSource).Assembly],
            TypeFilter = _ => false,
        })
            .AddServer(new() { AuthorizationMode = KaleidoAuthorizationMode.Authenticated })
            .AddHttp()
            .AddKaleidoClientHandler<TokenExchangeHandler>()
            .AddClients(new() { OnBehalfOfCalls = KaleidoOnBehalfOfCalls.Exchange })
            .AddMcp();
        // end snippet
    }

    public static void MapOrdersWithMcp(WebApplication app)
    {
        // snippet: getting-started-mcp-map
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapKaleidoMcp("/mcp").RequireAuthorization();
        // end snippet
    }
}
