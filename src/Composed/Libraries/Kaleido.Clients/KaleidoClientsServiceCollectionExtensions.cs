using Kaleido.Exceptions;
using Kaleido.Process.Client;
using Kaleido.Transport.Client.Configuration;
using Kaleido.Queryable.Client;
using Kaleido.Registry.Client;

namespace Kaleido.Clients;

/// <summary>Composes Registry, Process and Queryable HTTP clients for configured direct targets or BaseUrl-selected central participation.</summary>
public static class KaleidoClientsServiceCollectionExtensions
{
    /// <summary>Registers three HTTP client owners; BaseUrl selects central hydration while direct Targets use verified local catalogs.</summary>
    /// <param name="builder">The configured Kaleido builder.</param>
    /// <param name="options">Direct-target or gateway client settings from code, overlaid by configuration.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddClients(this IKaleidoBuilder builder, KaleidoClientOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddRegistryHttpClient(options);
        var settings = builder.Services.Last(x => x.ServiceType == typeof(KaleidoClientOptions)).ImplementationInstance as KaleidoClientOptions
            ?? throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions, "Kaleido HTTP client settings are missing.");
        if (settings.BaseUrl is not null)
        {
            builder.AddRegistryClient();
        }
        else
        {
            builder.AddLocalRegistryHttpClient(options);
        }

        return builder.AddProcessHttpClient(options).AddQueryableHttpClient(options);
    }
}
