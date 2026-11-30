using Kaleido.Http.Client.Configuration;
using Kaleido.Process.Http.Client;
using Kaleido.Queryable.Http.Client;
using Kaleido.Registry.Http.Client;

namespace Kaleido.Clients.Http;

/// <summary>Composes Registry, Process and Queryable HTTP clients for configured direct targets or an explicitly opted-in gateway.</summary>
public static class KaleidoClientsHttpServiceCollectionExtensions
{
    /// <summary>Registers the three HTTP client owners without silently joining the central Registry.</summary>
    /// <param name="builder">The configured Kaleido builder.</param>
    /// <param name="options">Direct-target or gateway client settings from code, overlaid by configuration.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddHttpClients(this IKaleidoBuilder builder, KaleidoClientOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddLocalRegistryHttpClient(options)
            .AddProcessHttpClient(options)
            .AddQueryableHttpClient(options);
    }
}
