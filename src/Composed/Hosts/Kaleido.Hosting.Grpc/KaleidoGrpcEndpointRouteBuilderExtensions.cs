using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kaleido.Hosting.Grpc;

/// <summary>Maps only the explicitly installed gRPC Process, Queryable and local Registry endpoints.</summary>
public static partial class KaleidoGrpcEndpointRouteBuilderExtensions
{
    /// <summary>Maps the gRPC-owned RPCs after stores, ASP.NET authentication and neutral capabilities are configured.</summary>
    /// <param name="endpoints">The service's route builder.</param>
    /// <returns>The same builder for host-specific endpoint configuration.</returns>
    public static IEndpointRouteBuilder MapKaleidoGrpc(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var selection = endpoints.ServiceProvider.GetService<KaleidoGrpcHostingSelection>()
            ?? throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Call AddGrpcHosting() before mapping the composed gRPC service.");
        var services = endpoints.ServiceProvider;
        var server = services.GetRequiredService<KaleidoServerOptions>();
        if (server.AuthorizationMode == KaleidoAuthorizationMode.None)
        {
            LogAuthorizationDisabled(services.GetRequiredService<ILoggerFactory>().CreateLogger("Kaleido.Hosting.Grpc"));
        }
        else if (services.GetService<IAuthenticationSchemeProvider>()?.GetAllSchemesAsync().GetAwaiter().GetResult().Any() != true)
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.AuthenticationNotConfigured,
                "A gRPC capability host enforcing authorization must register an ASP.NET authentication scheme.");
        }

        selection.MarkMapped();
        endpoints.MapKaleidoLocalRegistryGrpc();
        endpoints.MapKaleidoLocalRegistryDiscoveryGrpc();
        if (selection.Process)
        {
            endpoints.MapProcessGrpc();
        }

        if (selection.Queryable)
        {
            endpoints.MapQueryableGrpc();
        }

        return endpoints;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "AuthorizationMode is None: Kaleido gRPC capability authorization is disabled. Set AuthorizationMode to Authenticated or ZeroTrust for enforcement.")]
    private static partial void LogAuthorizationDisabled(ILogger logger);
}
