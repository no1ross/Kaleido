using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Kaleido.Registry;

/// <summary>Registers the service-local Registry independently of a transport or central authority.</summary>
public static class KaleidoRegistryServiceCollectionExtensions
{
    /// <summary>Builds and validates this service's Registry V1 definition when the host starts.</summary>
    /// <remarks>Calling this twice keeps the same local composer and validator. Process and Queryable contribute their definitions separately.</remarks>
    /// <param name="builder">The Kaleido builder with its configured service identity.</param>
    /// <returns>The same builder for capability and transport registration.</returns>
    public static IKaleidoBuilder AddLocalRegistry(this IKaleidoBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var services = builder.Services;
        services.TryAddSingleton<IRegistryV1ValueProjector, RegistryV1ValueProjector>();
        services.TryAddSingleton<IRegistryV1DefinitionValidator, RegistryV1DefinitionValidator>();
        services.TryAddSingleton<IRegistryV1ValueEvaluator, RegistryV1ValueEvaluator>();
        services.TryAddSingleton<IRegistryV1DefinitionSource, KaleidoLocalRegistry>();
        services.TryAddSingleton<IRegistryV1RouteSource, KaleidoLocalRegistryRoutes>();
        services.TryAddSingleton<IKaleidoLocalRegistrySnapshot, KaleidoLocalRegistrySnapshot>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, KaleidoLocalRegistryStartup>());
        return builder;
    }
}
