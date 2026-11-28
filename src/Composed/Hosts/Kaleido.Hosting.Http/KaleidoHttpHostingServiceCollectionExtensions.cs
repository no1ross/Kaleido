using Kaleido.Eventing;
using Kaleido.Process.Http;
using Kaleido.Queryable.Http;
using Kaleido.Registry.Server;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Hosting.Http;

/// <summary>Composes complete HTTP capability or central Registry hosts without choosing stores.</summary>
public static class KaleidoHttpHostingServiceCollectionExtensions
{
    /// <summary>Registers the local capabilities, HTTP adapters and this service version's local registry in one call.</summary>
    /// <param name="builder">A configured service builder.</param>
    /// <param name="options">Owner-specific registration options; each owner applies its configuration overlay.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddHttpHosting(this IKaleidoBuilder builder, KaleidoHttpHostingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var chosen = options ?? new KaleidoHttpHostingOptions();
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

        builder.Services.AddSingleton(new KaleidoHttpHostingSelection(process, queryable));
        return builder;
    }

    /// <summary>Registers a standalone central Registry HTTP host; the host chooses its authority store separately.</summary>
    /// <param name="builder">A configured Registry authority builder.</param>
    /// <param name="serverOptions">Neutral authorization settings.</param>
    /// <param name="httpOptions">Shared HTTP server settings.</param>
    /// <param name="registryOptions">Central Registry authority settings.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddCentralRegistryHttpHosting(
        this IKaleidoBuilder builder,
        KaleidoServerOptions? serverOptions = null,
        KaleidoHttpServerOptions? httpOptions = null,
        KaleidoRegistryOptions? registryOptions = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddServer(serverOptions).AddHttp(httpOptions).AddControlRegistry(registryOptions).AddRegistryHttpServer();
    }
}

/// <summary>Code-supplied HTTP host composition options; each owning registration overlays its own configuration.</summary>
public sealed record KaleidoHttpHostingOptions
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

internal sealed record KaleidoHttpHostingSelection(bool Process, bool Queryable);
