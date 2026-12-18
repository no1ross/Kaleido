using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Yarp.ReverseProxy.Configuration;

namespace Kaleido.Registry.Router;

/// <summary>Opt-in ASP.NET composition for a trusted central Registry authority with YARP routing.</summary>
public static class KaleidoRegistryRouterServiceCollectionExtensions
{
    /// <summary>Installs a central authority and a separate YARP router using only host-approved service-version origins.</summary>
    /// <param name="builder">The configured authority builder.</param>
    /// <param name="routerOptions">Router options from code, overlaid by <c>Kaleido:Registry:Router</c> configuration.</param>
    /// <param name="registryOptions">The neutral authority's options.</param>
    /// <param name="serverOptions">The host's authorization mode and defaults.</param>
    /// <param name="httpOptions">The shared inbound HTTP options.</param>
    /// <returns>The same builder; choose an authority store and map the combined endpoints explicitly.</returns>
    public static IKaleidoBuilder AddCentralRegistryRouter(this IKaleidoBuilder builder,
        KaleidoRegistryRouterOptions? routerOptions = null,
        KaleidoRegistryOptions? registryOptions = null,
        KaleidoServerOptions? serverOptions = null,
        KaleidoHttpServerOptions? httpOptions = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        _ = builder.BindOptions(routerOptions).Snapshot();
        var supplied = routerOptions ?? new KaleidoRegistryRouterOptions();
        var codeOptions = supplied with
        {
            Targets = supplied.Targets is null ? [] : [.. supplied.Targets.OfType<KaleidoRegistryRouterTargetOptions>().Select(target => target with { })],
        };
        builder.AddCentralRegistry(registryOptions, serverOptions, httpOptions);
        var transport = (builder.Services.Last(descriptor => descriptor.ServiceType == typeof(KaleidoHttpServerOptions))
            .ImplementationInstance as KaleidoHttpServerOptions)?.Transport ?? KaleidoHttpTransport.RequireHttps;
        KaleidoRegistryRouterOptions.ValidateTransport(builder.BindOptions(routerOptions), transport);
        builder.Services.TryAddSingleton<IConfiguration>(builder.Configuration);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(codeOptions);
        builder.Services.AddReverseProxy();
        builder.Services.AddSingleton<RegistryRouterProxyConfigProvider>();
        builder.Services.AddSingleton<IRegistryHealthExpectations>(services => services.GetRequiredService<RegistryRouterProxyConfigProvider>());
        builder.Services.AddSingleton<IProxyConfigProvider>(services => services.GetRequiredService<RegistryRouterProxyConfigProvider>());
        builder.Services.AddSingleton<IHostedService>(services => services.GetRequiredService<RegistryRouterProxyConfigProvider>());
        return builder;
    }
}
