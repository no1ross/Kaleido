using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Http.Resilience;
using Polly.CircuitBreaker;

namespace Kaleido.Transport.Client.Registration;

/// <summary>Shared gateway HTTP client configuration and credential-handler pipeline.</summary>
public static class KaleidoHttpClientPipelineServiceCollectionExtensions
{
    /// <summary>Configures the gateway, resilience and caller-credential policy for installed Kaleido HTTP clients.</summary>
    /// <param name="builder">The Kaleido builder.</param>
    /// <param name="options">Code settings overridden by the <c>Kaleido:Client</c> section.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddKaleidoHttpClientPipeline(this IKaleidoBuilder builder, KaleidoClientOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var services = builder.Services;
        if (services.Any(x => x.ServiceType == typeof(KaleidoClientOptions)))
        {
            return builder;
        }

        var configured = builder.BindOptions(options).Snapshot();
        if (string.IsNullOrWhiteSpace(configured.BaseUrl) && configured.Targets.Count == 0)
        {
            throw new KaleidoConfigurationException(HttpClientErrorCodes.MissingBaseUrl,
                "Configure Kaleido:Client:BaseUrl for central participation or Kaleido:Client:Targets for direct service calls.");
        }

        if (configured.BaseUrl is { } baseUrl && (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var gateway)
            || gateway.Scheme is not ("http" or "https") || gateway.UserInfo.Length > 0))
        {
            throw new KaleidoConfigurationException(HttpClientErrorCodes.InvalidClientOptions, "Kaleido:Client:BaseUrl must be an absolute http or https gateway URL without embedded credentials.");
        }

        var transport = builder.Configuration.GetSection("Kaleido:Http")
            .BindOver(new KaleidoHttpTransportOptions(), ConfigurationErrorCodes.InvalidHttpOptions).Transport;
        if (!Enum.IsDefined(transport))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidHttpOptions,
                "Kaleido:Http:Transport must be RequireHttps or SecuredByPlatform.");
        }

        if (transport == KaleidoHttpTransport.RequireHttps
            && ((configured.BaseUrl is { } url && Uri.TryCreate(url, UriKind.Absolute, out var address) && !string.Equals(address.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                || configured.Targets.Any(target => !string.Equals(new Uri(target.BaseUrl, UriKind.Absolute).Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))))
        {
            throw new KaleidoConfigurationException(HttpClientErrorCodes.InvalidClientOptions,
                "Kaleido:Client:BaseUrl and Targets require HTTPS unless Kaleido:Http:Transport is explicitly SecuredByPlatform.");
        }

        services.AddSingleton(configured);
        services.TryAddSingleton<KaleidoDependencyState>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHttpMessageHandlerBuilderFilter, KaleidoClientHandlerFilter>());
        return builder;
    }

    /// <summary>Adds a host credential handler to Kaleido's named HTTP clients, never unrelated clients.</summary>
    /// <typeparam name="THandler">The host's transient credential handler.</typeparam>
    /// <param name="builder">The Kaleido builder.</param>
    /// <returns>The same builder.</returns>
    public static IKaleidoBuilder AddKaleidoClientHandler<THandler>(this IKaleidoBuilder builder) where THandler : DelegatingHandler
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddTransient<THandler>();
        if (!builder.Services.Any(x => x.ImplementationInstance is KaleidoClientHandlerRegistration existing && existing.HandlerType == typeof(THandler)))
        {
            builder.Services.AddSingleton(new KaleidoClientHandlerRegistration(typeof(THandler)));
        }

        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHttpMessageHandlerBuilderFilter, KaleidoClientHandlerFilter>());
        return builder;
    }

    internal static IHttpClientBuilder AddKaleidoNamedClient(this IKaleidoBuilder builder, string name)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var settings = builder.Services.LastOrDefault(x => x.ServiceType == typeof(KaleidoClientOptions))?.ImplementationInstance as KaleidoClientOptions
            ?? throw new KaleidoConfigurationException(HttpClientErrorCodes.InvalidClientOptions, "Call AddKaleidoHttpClientPipeline() before registering a Kaleido HTTP client.");
        var client = builder.Services.AddHttpClient(name, http =>
        {
            http.BaseAddress = settings.BaseUrl is { } baseUrl ? new Uri(baseUrl.TrimEnd('/') + "/", UriKind.Absolute) : null;
            http.Timeout = settings.Resilience.Enabled ? Timeout.InfiniteTimeSpan : settings.Resilience.TotalTimeout;
        });
        client.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

        builder.Services.TryAddTransient<KaleidoDependencyObservationHandler>();
        client.AddHttpMessageHandler<KaleidoDependencyObservationHandler>();
        builder.Services.TryAddTransient<KaleidoClientCallLoggingHandler>();
        client.AddHttpMessageHandler<KaleidoClientCallLoggingHandler>();
        if (settings.Resilience.Enabled)
        {
            client.AddResilienceHandler("kaleido", (pipeline, context) =>
            {
                var state = context.ServiceProvider.GetRequiredService<KaleidoDependencyState>();
                var circuit = new CircuitBreakerStateProvider();
                pipeline.AddSafeResilience(settings.Resilience, circuit);
                state.Track(context.InstanceName, circuit);
                context.OnPipelineDisposed(() => state.Untrack(context.InstanceName, circuit));
            }).SelectPipelineByAuthority();
        }

        builder.Services.TryAddKeyedTransient<KaleidoOnBehalfOfGuard>(name);
        if (!builder.Services.Any(x => x.ImplementationInstance is KaleidoHttpClientName registered && string.Equals(registered.Name, name, StringComparison.Ordinal)))
        {
            builder.Services.AddSingleton(new KaleidoHttpClientName(name));
        }

        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHttpMessageHandlerBuilderFilter, KaleidoClientHandlerFilter>());
        return client;
    }

    internal static string RequireServiceName(this object? key) =>
        key is string name && !string.IsNullOrWhiteSpace(name)
            ? name
            : throw new KaleidoConfigurationException(HttpClientErrorCodes.UnknownClient, "A keyed Kaleido client requires a service name.");
}
