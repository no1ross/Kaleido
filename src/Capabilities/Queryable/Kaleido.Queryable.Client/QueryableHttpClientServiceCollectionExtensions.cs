using Kaleido.Exceptions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kaleido.Queryable.Client;

/// <summary>Registers the Queryable outbound HTTP client against an explicitly hydrated Registry participant.</summary>
public static class QueryableHttpClientServiceCollectionExtensions
{
    /// <summary>Installs the named gateway client and scoped Queryable factory without starting Registry participation.</summary>
    /// <param name="builder">The host builder.</param>
    /// <param name="options">Shared gateway settings from code, overridden by configuration.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddQueryableHttpClient(this IKaleidoBuilder builder, KaleidoClientOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var existing = builder.Services.Where(service => service.ServiceType == typeof(IKaleidoQueryableClientFactory)
            && service.ServiceKey is null).Take(2).ToArray();
        if (existing.Length > 0)
        {
            if (existing.Length == 1 && existing[0].ImplementationType == typeof(HttpQueryableClientFactory))
            {
                return builder;
            }

            throw new KaleidoConfigurationException(ConfigurationErrorCodes.DuplicateRegistration,
                "Only one Queryable client factory may be registered.");
        }

        builder.AddKaleidoHttpClientPipeline(options);
        builder.AddKaleidoNamedClient(HttpQueryableClient.ClientName);
        builder.Services.TryAddKeyedScoped<IKaleidoQueryableClientFactory, HttpQueryableClientFactory>("http");
        builder.Services.TryAddScoped<IKaleidoQueryableClientFactory, HttpQueryableClientFactory>();
        builder.Services.AddKeyedScoped<IKaleidoQueryableClient>(KeyedService.AnyKey,
            (provider, key) => provider.GetRequiredService<IKaleidoQueryableClientFactory>()
                .GetClient(key.RequireServiceName()));
        return builder;
    }
}
