using Kaleido.Transport.Client.Configuration;
using Kaleido.Process.Client;
using Kaleido.Queryable.Client;
using Kaleido.Registry.Client;

namespace Kaleido.Clients;

/// <summary>Composes Registry, Process and Queryable HTTP clients for configured direct targets or an explicitly opted-in gateway.</summary>
public static class KaleidoClientsServiceCollectionExtensions
{
    /// <summary>Registers the three HTTP client owners without silently joining the central Registry.</summary>
    /// <param name="builder">The configured Kaleido builder.</param>
    /// <param name="options">Direct-target or gateway client settings from code, overlaid by configuration.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddClients(this IKaleidoBuilder builder, KaleidoClientOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddLocalRegistryHttpClient(options)
            .AddProcessHttpClient(options)
            .AddQueryableHttpClient(options);
        return builder;
    }
}
