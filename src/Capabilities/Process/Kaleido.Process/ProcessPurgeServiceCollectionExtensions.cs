using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Process;

/// <summary>Registers opt-in cleanup of ended Process state.</summary>
public static class ProcessPurgeServiceCollectionExtensions
{
    /// <summary>
    /// Runs one bounded background purge for this service's current version and explicitly named
    /// retired versions. Plain <c>AddProcess()</c> never enables deletion.
    /// </summary>
    /// <param name="builder">A builder that already registered Process and its context store.</param>
    /// <param name="options">Code defaults overridden by <c>Kaleido:Process:Purge</c>.</param>
    /// <returns>The same builder.</returns>
    /// <exception cref="KaleidoConfigurationException">Process is missing, cleanup was already registered, or its settings are invalid.</exception>
    public static IKaleidoBuilder AddProcessPurge(this IKaleidoBuilder builder, KaleidoProcessPurgeOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        if (!services.Any(descriptor => descriptor.ServiceType == typeof(IProcessorRuntime)))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Call AddProcess() with registered steps before AddProcessPurge().");
        }

        if (!services.Any(descriptor => descriptor.ServiceType == typeof(IProcessContextStore)))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Choose a Process context store before AddProcessPurge().");
        }

        if (services.Any(descriptor => descriptor.ServiceType == typeof(KaleidoProcessPurgeOptions)))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.DuplicateRegistration,
                "AddProcessPurge() may be called only once per host.");
        }

        var configured = builder.BindOptions(options).Snapshot();
        if (configured.RetiredVersions.Contains(builder.ServiceOptions.ServiceVersion, StringComparer.Ordinal))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Kaleido:Process:Purge:RetiredVersions must not repeat this service's current version.");
        }

        services.AddSingleton(configured);
        services.AddHostedService<ProcessorPurgeService>();
        return builder;
    }
}
