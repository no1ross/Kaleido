using Kaleido.DirectTargets;
using Kaleido.Exceptions;
using Kaleido.Process.Client;
using Kaleido.Queryable.Client;
using Kaleido.Registry.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Clients.Hosting;

internal static class MixedClientRegistration
{
    internal static void EnableIfBoth(this IServiceCollection services, IReadOnlyCollection<KaleidoDirectServiceTarget> configured)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configured);
        var http = services.Any(descriptor => descriptor.ServiceType == typeof(IKaleidoRegistryTargetResolver)
            && Equals(descriptor.ServiceKey, "http"));
        var grpc = services.Any(descriptor => descriptor.ServiceType == typeof(IKaleidoRegistryTargetResolver)
            && Equals(descriptor.ServiceKey, "grpc"));
        if (!http || !grpc)
        {
            return;
        }

        var targets = services.FirstOrDefault(descriptor => descriptor.ServiceType == typeof(KaleidoDirectTargets))?.ImplementationInstance as KaleidoDirectTargets
            ?? throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions, "Mixed direct clients need one approved target list.");
        if (targets.Targets.Any(target => target.Transport is null)
            || (configured.Count > 0 && (configured.Count != targets.Targets.Count
                || configured.Any(target => targets.Find(target.ServiceName, target.ServiceVersion) is not { } approved
                    || !string.Equals(new Uri(target.BaseUrl).AbsoluteUri, new Uri(approved.BaseUrl).AbsoluteUri, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(target.Transport, approved.Transport, StringComparison.OrdinalIgnoreCase)))))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Mixed direct clients require the same approved targets and an explicit http/grpc Transport for each.");
        }

        foreach (var contract in new[] { typeof(IKaleidoRegistryTargetResolver), typeof(IKaleidoProcessorClientFactory), typeof(IKaleidoQueryableClientFactory) })
        {
            if (services.Where(descriptor => descriptor.ServiceType == contract && descriptor.ServiceKey is null).Take(2).Count() != 1
                || !services.Any(descriptor => descriptor.ServiceType == contract && Equals(descriptor.ServiceKey, "http"))
                || !services.Any(descriptor => descriptor.ServiceType == contract && Equals(descriptor.ServiceKey, "grpc")))
            {
                throw new KaleidoConfigurationException(ConfigurationErrorCodes.DuplicateRegistration,
                    "Mixed direct clients require one HTTP and one gRPC adapter for every capability.");
            }
        }

        Replace<IKaleidoRegistryTargetResolver, MixedDirectRegistryTargetResolver>(services);
        Replace<IKaleidoProcessorClientFactory, ConfiguredProcessorClientFactory>(services);
        Replace<IKaleidoQueryableClientFactory, ConfiguredQueryableClientFactory>(services);
    }

    private static void Replace<TContract, TImplementation>(this IServiceCollection services)
        where TContract : class where TImplementation : class, TContract
    {
        var existing = services.Single(descriptor => descriptor.ServiceType == typeof(TContract) && descriptor.ServiceKey is null);
        services.Remove(existing);
        services.AddScoped<TContract, TImplementation>();
    }
}
