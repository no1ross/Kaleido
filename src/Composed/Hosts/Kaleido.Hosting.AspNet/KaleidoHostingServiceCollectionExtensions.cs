using Kaleido.Eventing;
using Kaleido.Registry.Client;
using Kaleido.Transport.Client.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Hosting.AspNet;

/// <summary>Composes local HTTP capability hosts without choosing stores.</summary>
public static class KaleidoHostingServiceCollectionExtensions
{
    /// <summary>Registers local capabilities and HTTP adapters; a capability publisher with a configured BaseUrl also joins the central Registry.</summary>
    /// <param name="builder">A configured service builder.</param>
    /// <param name="options">Owner-specific registration options; each owner applies its configuration overlay.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddHosting(this IKaleidoBuilder builder, KaleidoHostingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        if (builder.Services.Any(service => service.ServiceType == typeof(KaleidoHttpHostingRole)))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.DuplicateRegistration,
                "A Kaleido HTTP host can register only one capability-service or central-authority role.");
        }

        var chosen = options ?? new KaleidoHostingOptions();
        builder.AddCapabilities(chosen.Server, chosen.Events, chosen.Process, chosen.Queryable)
            .AddHttp(chosen.Http)
            .AddLocalRegistryHttpServer(chosen.LocalReaderPolicy);
        var process = builder.Services.Any(x => x.ServiceType == typeof(IProcessorRuntime));
        var queryable = builder.Services.Any(x => x.ServiceType == typeof(IQueryableService));
        if (process)
        {
            builder.AddProcessHttpServer(chosen.ProcessHttp).AddProcessHttpBindings();
        }

        if (queryable)
        {
            builder.AddQueryableHttpBindings();
        }

        var clients = builder.Services.LastOrDefault(service => service.ServiceType == typeof(KaleidoClientOptions))?.ImplementationInstance as KaleidoClientOptions;
        var baseUrl = clients is null ? builder.Configuration["Kaleido:Client:BaseUrl"] : clients.BaseUrl;
        if ((process || queryable) && baseUrl is not null)
        {
            builder.AddRegistryHttpParticipation();
        }

        builder.Services.AddSingleton(new KaleidoHostingSelection(process, queryable));
        builder.Services.AddSingleton(new KaleidoHttpHostingRole(IsAuthority: false));
        return builder;
    }

}

/// <summary>Code-supplied HTTP host composition options; each owning registration overlays its own configuration.</summary>
public sealed record KaleidoHostingOptions
{
    /// <summary>Shared service authorization mode and default.</summary>
    public KaleidoServerOptions? Server { get; init; }

    /// <summary>Event writer settings when Eventing is installed.</summary>
    public KaleidoEventOptions? Events { get; init; }

    /// <summary>Process capability settings when steps are found.</summary>
    public KaleidoProcessOptions? Process { get; init; }

    /// <summary>Queryable capability settings when sources are found.</summary>
    public KaleidoQueryableOptions? Queryable { get; init; }

    /// <summary>Shared ASP.NET server settings.</summary>
    public KaleidoHttpServerOptions? Http { get; init; }

    /// <summary>Process ASP.NET execution and replay settings when steps are found.</summary>
    public KaleidoProcessHttpOptions? ProcessHttp { get; init; }

    /// <summary>App-only host policy for an unfiltered local Registry read; configuration overrides it.</summary>
    public string? LocalReaderPolicy { get; init; }
}

internal sealed record KaleidoHostingSelection(bool Process, bool Queryable);
