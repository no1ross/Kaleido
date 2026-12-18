using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kaleido.Hosting.AspNet;

/// <summary>Explicit HTTP endpoint composition over local capability owners.</summary>
public static partial class KaleidoEndpointRouteBuilderExtensions
{
    /// <summary>Creates a root for explicitly selected endpoints, or maps the installed service's HTTP capabilities and local registry after AddHosting.</summary>
    /// <param name="endpoints">The host's route builder.</param>
    /// <returns>A builder that shares host conventions across selected endpoint groups.</returns>
    public static IKaleidoHttpEndpointBuilder MapKaleido(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var root = new KaleidoHttpEndpointBuilder(endpoints.MapGroup(string.Empty));
        if (endpoints.ServiceProvider.GetService<KaleidoHttpHostingRole>() is { IsAuthority: true })
        {
            root.MapCentralRegistry();
            return root;
        }

        if (endpoints.ServiceProvider.GetService<KaleidoHostingSelection>() is { } hosted)
        {
            root.Endpoints.MapKaleidoLocalRegistry();
            root.MarkMapped("LocalRegistry");
            if (hosted.Process)
            {
                root.MapProcess();
            }

            if (hosted.Queryable)
            {
                root.MapQueryable();
            }
        }

        endpoints.MapKaleidoHealth();
        return root;
    }

    /// <summary>Maps the local Process execute, step and state endpoints through its HTTP adapter.</summary>
    /// <param name="builder">The Kaleido HTTP composition root.</param>
    /// <returns>The same root, ready for another explicit mapping or host conventions.</returns>
    public static IKaleidoHttpEndpointBuilder MapProcess(this IKaleidoHttpEndpointBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var root = RequireRoot(builder);
        root.RequireAvailable("Process");
        RequireLocalRuntime<IProcessorRuntime>(root.Endpoints, ProcessorErrorCodes.InvalidRegistration, "AddProcess()");
        RequireLocalRuntime<KaleidoHttpServerOptions>(root.Endpoints, ConfigurationErrorCodes.InvalidOptions, "AddHttp()");
        RequireLocalRuntime<KaleidoProcessHttpOptions>(root.Endpoints, ConfigurationErrorCodes.InvalidOptions, "AddProcessHttpServer()");
        ValidateLocalAuthorization(root);
        root.Endpoints.MapProcessor();
        root.MarkMapped("Process");
        return builder;
    }

    /// <summary>Maps the local Queryable source and view endpoints through its HTTP adapter.</summary>
    /// <param name="builder">The Kaleido HTTP composition root.</param>
    /// <returns>The same root, ready for another explicit mapping or host conventions.</returns>
    public static IKaleidoHttpEndpointBuilder MapQueryable(this IKaleidoHttpEndpointBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var root = RequireRoot(builder);
        root.RequireAvailable("Queryable");
        RequireLocalRuntime<IQueryableService>(root.Endpoints, QueryableErrorCodes.InvalidRegistration, "AddQueryable()");
        RequireLocalRuntime<KaleidoHttpServerOptions>(root.Endpoints, ConfigurationErrorCodes.InvalidOptions, "AddHttp()");
        ValidateLocalAuthorization(root);
        root.Endpoints.MapQueryable();
        root.MarkMapped("Queryable");
        return builder;
    }

    /// <summary>Maps only the registered central Registry HTTP adapter on a dedicated authority host.</summary>
    /// <param name="builder">The Kaleido HTTP composition root.</param>
    /// <returns>The same root, ready for authority host conventions.</returns>
    public static IKaleidoHttpEndpointBuilder MapCentralRegistry(this IKaleidoHttpEndpointBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var root = RequireRoot(builder);
        root.RequireAvailable("CentralRegistry");
        var mapper = root.Endpoints.ServiceProvider.GetKeyedService<Action<IEndpointRouteBuilder>>("Kaleido.CentralRegistry")
            ?? throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Call AddCentralRegistry() before mapping the central Registry HTTP endpoints.");
        mapper(root.Endpoints);
        root.MarkMapped("CentralRegistry");
        return builder;
    }

    private static KaleidoHttpEndpointBuilder RequireRoot(IKaleidoHttpEndpointBuilder builder) =>
        builder as KaleidoHttpEndpointBuilder
            ?? throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Use MapKaleido() to create a Kaleido HTTP endpoint composition root.");

    private static void RequireLocalRuntime<TService>(IEndpointRouteBuilder endpoints, string code, string registration)
    {
        if (endpoints.ServiceProvider.GetService<IServiceProviderIsService>()?.IsService(typeof(TService)) != true)
        {
            throw new KaleidoConfigurationException(code, $"Call {registration} before mapping its HTTP endpoints.");
        }
    }

    private static void ValidateLocalAuthorization(KaleidoHttpEndpointBuilder root)
    {
        if (root.LocalAuthorizationChecked)
        {
            return;
        }

        var services = root.Endpoints.ServiceProvider;
        var server = services.GetService<KaleidoServerOptions>()
            ?? throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Call AddServer() before mapping local Kaleido HTTP endpoints.");
        if (server.AuthorizationMode == KaleidoAuthorizationMode.None)
        {
            if (!services.GetRequiredService<IHostEnvironment>().IsDevelopment())
            {
                throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                    "Local Kaleido HTTP endpoints cannot use AuthorizationMode None outside Development.");
            }

            LogAuthorizationDisabled(services.GetRequiredService<ILoggerFactory>().CreateLogger("Kaleido.Hosting.AspNet"));
        }
        else if (services.GetService<IAuthenticationSchemeProvider>()?.GetAllSchemesAsync().GetAwaiter().GetResult().Any() != true)
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.AuthenticationNotConfigured,
                $"AuthorizationMode is {server.AuthorizationMode} but no authentication scheme is registered. Configure AddAuthentication(...) and the host's authentication middleware.");
        }

        root.LocalAuthorizationChecked = true;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "AuthorizationMode is None: Kaleido capability authorization is disabled. Set AuthorizationMode to Authenticated or ZeroTrust for enforcement.")]
    private static partial void LogAuthorizationDisabled(ILogger logger);
}
