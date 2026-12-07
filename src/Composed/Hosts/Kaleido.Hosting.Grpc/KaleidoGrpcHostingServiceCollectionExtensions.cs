using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Hosting.Grpc;

/// <summary>Composes actual local Process, Queryable and Registry gRPC endpoints without HTTP or provider defaults.</summary>
public static class KaleidoGrpcHostingServiceCollectionExtensions
{
    /// <summary>Installs a gRPC-only service or adds gRPC endpoints to an already explicit neutral/HTTP capability host.</summary>
    /// <param name="builder">The service's configured Kaleido builder.</param>
    /// <param name="options">Neutral owner settings for a gRPC-only host and gRPC-specific Process/Registry settings.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddGrpcHosting(this IKaleidoBuilder builder, KaleidoGrpcHostingOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        if (services.Any(service => service.ServiceType == typeof(KaleidoGrpcHostingSelection)))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.DuplicateRegistration,
                "AddGrpcHosting() can be called only once per capability host.");
        }

        var chosen = options ?? new KaleidoGrpcHostingOptions();
        var readerPolicy = builder.Configuration["Kaleido:Registry:LocalReaderPolicy"] ?? chosen.LocalReaderPolicy;
        if (string.IsNullOrWhiteSpace(readerPolicy))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "A gRPC capability host requires an explicit app-only Kaleido:Registry:LocalReaderPolicy.");
        }

        if (services.Any(service => service.ServiceType == typeof(KaleidoServerOptions)))
        {
            if (chosen is { Server: not null } or { Events: not null } or { Process: not null } or { Queryable: not null })
            {
                throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                    "Configure neutral capability options on AddCapabilities() or AddHttpHosting() before adding gRPC to that host.");
            }
        }
        else
        {
            if (services.Any(service => service.ServiceType == typeof(IProcessorRuntime)
                || service.ServiceType == typeof(IQueryableService)))
            {
                throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                    "Call AddServer() before composing gRPC over already registered capability runtimes.");
            }

            builder.AddCapabilities(chosen.Server, chosen.Events, chosen.Process, chosen.Queryable);
        }

        builder.AddLocalRegistryGrpcServer(readerPolicy).AddLocalRegistryGrpcDiscovery();
        var process = services.Any(service => service.ServiceType == typeof(IProcessorRuntime));
        var queryable = services.Any(service => service.ServiceType == typeof(IQueryableService));
        if (process)
        {
            builder.AddProcessGrpcServer(chosen.ProcessGrpc);
        }

        if (queryable)
        {
            builder.AddQueryableGrpcServer();
        }

        services.AddSingleton(new KaleidoGrpcHostingSelection(process, queryable));
        return builder;
    }
}

/// <summary>Owner-specific settings for an explicitly configured local gRPC capability host.</summary>
public sealed record KaleidoGrpcHostingOptions
{
    /// <summary>Transport-neutral authorization settings for a gRPC-only host.</summary>
    public KaleidoServerOptions? Server { get; init; }

    /// <summary>Eventing settings for a gRPC-only host with capabilities.</summary>
    public KaleidoEventOptions? Events { get; init; }

    /// <summary>Process settings for a gRPC-only host with steps.</summary>
    public KaleidoProcessOptions? Process { get; init; }

    /// <summary>Queryable settings for a gRPC-only host with sources.</summary>
    public KaleidoQueryableOptions? Queryable { get; init; }

    /// <summary>gRPC-specific Process replay and response settings.</summary>
    public KaleidoProcessGrpcOptions? ProcessGrpc { get; init; }

    /// <summary>App-only host policy for unfiltered local Registry V1 reads; host configuration overrides this value.</summary>
    public string? LocalReaderPolicy { get; init; }
}
