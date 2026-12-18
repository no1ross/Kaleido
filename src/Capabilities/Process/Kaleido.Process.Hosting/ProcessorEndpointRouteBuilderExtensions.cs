using System.Reflection;
using Kaleido.Contracts.Registry.V1;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kaleido.Process.Hosting;

/// <summary>Maps Process execution and state endpoints over the locally registered runtime.</summary>
public static partial class ProcessorEndpointRouteBuilderExtensions
{
    /// <summary>Maps this service's local Process endpoints without requiring central Registry participation.</summary>
    /// <param name="endpoints">The ASP.NET route builder.</param>
    /// <returns>The Process route group for host conventions.</returns>
    public static RouteGroupBuilder MapProcessor(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var registry = endpoints.ServiceProvider.GetService<IProcessorStepRegistry>()
            ?? throw new KaleidoConfigurationException(ProcessorErrorCodes.InvalidRegistration,
                "Cannot map Process endpoints without AddProcess().");
        if (!endpoints.ServiceProvider.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IProcessIdempotencyStore)))
        {
            throw new KaleidoConfigurationException(ConfigurationErrorCodes.InvalidOptions,
                "Choose an IProcessIdempotencyStore with AddIdempotencyStore<T>() before MapProcessor().");
        }

        var definitions = endpoints.ServiceProvider.GetRequiredService<IProcessV1Definitions>();
        var serviceName = endpoints.ServiceProvider.GetRequiredService<KaleidoServiceOptions>().ServiceName;
        var process = definitions.Process();
        var authorizations = process.Steps.ToDictionary(step => step.Id,
            step => step.Access.ToAuthorization(serviceName), StringComparer.OrdinalIgnoreCase);
        var server = endpoints.ServiceProvider.GetRequiredService<KaleidoServerOptions>();
        const string prefix = ProcessContractUrls.ProcessesPrefix;
        var group = endpoints.MapGroup(prefix)
            .AddEndpointFilter<KaleidoExceptionEndpointFilter>()
            .AddEndpointFilter<ProcessHttpExceptionEndpointFilter>()
            .AddEndpointFilter<KaleidoCorrelationEndpointFilter>()
            .AddEndpointFilter<KaleidoJsonEndpointFilter>()
            .AddEndpointFilter<KaleidoCallerContextEndpointFilter>();
        LogMapped(endpoints, prefix, process);

        var requireCaller = !authorizations.Values.Any(authorization => authorization.AllowAnonymous);
        group.MapExecuteEndpoint(server, requireCaller);
        group.MapProcessStateEndpoint(server, requireCaller);

        foreach (var step in registry.Registrations)
        {
            var published = definitions.Step(step.StepType);
            var authorization = authorizations[published.Id];
            if (server.AuthorizationMode == KaleidoAuthorizationMode.ZeroTrust && !authorization.IsExplicit())
            {
                continue;
            }

            var method = typeof(ProcessorEndpointRouteBuilderExtensions).GetMethod(nameof(MapStep), BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new KaleidoFrameworkException(FrameworkErrorCodes.ReflectionError, "Cannot map the Process step endpoint.");
            method.MakeGenericMethod(step.StepType).Invoke(null, [group, published, authorization, server]);
        }

        endpoints.MapKaleidoHealth();
        return group;
    }

    private static void MapExecuteEndpoint(this RouteGroupBuilder group, KaleidoServerOptions server, bool requireCaller)
    {
        var execute = group.MapPost(ProcessRoutePaths.Execute,
                async (KaleidoJsonBody<ExecuteProcessRequest> request, IProcessExecutionService service, CancellationToken cancellationToken) =>
                    Results.Ok(await service.ExecuteAsync(request.Value, cancellationToken)))
            .AddEndpointFilter<ProcessIdempotencyEndpointFilter>()
            .WithName(ProcessEndpointNames.ExecuteEndpointName)
            .WithTags("Processes")
            .Accepts<ExecuteProcessRequest>("application/json")
            .Produces<ProcessResult>()
            .WithSummary("Execute one or more process steps.")
            .WithDescription("Executes one or more process steps from a single request. " +
                "Submit all information currently available and let the process determine what can happen next.");
        if (requireCaller)
        {
            execute.RequireKaleidoAuthorization(server);
        }
    }

    private static void MapProcessStateEndpoint(this RouteGroupBuilder group, KaleidoServerOptions server, bool requireCaller)
    {
        var state = group.MapGet(ProcessRoutePaths.Process,
                async (string processId, IProcessStateService service, CancellationToken cancellationToken) =>
                {
                    var id = Guid.TryParse(processId, out var parsed)
                        ? parsed
                        : throw new BadHttpRequestException($"The process id '{processId}' is not a valid GUID.");
                    var process = await service.GetCurrentState(id, cancellationToken);
                    return process is null ? Results.NotFound() : Results.Ok(process);
                })
            .WithName(ProcessEndpointNames.ProcessEndpointName)
            .WithTags("Processes")
            .Produces<ProcessStateSnapshot>()
            .Produces(StatusCodes.Status404NotFound)
            .WithSummary("Get processor process state.")
            .WithDescription("Returns the current state of a processor process, including recorded step statuses " +
                "and currently available next steps. This endpoint does not execute any process step.");
        if (requireCaller)
        {
            state.RequireKaleidoAuthorization(server);
        }
    }

    private static void LogMapped(IEndpointRouteBuilder endpoints, string prefix, ProcessDefinition process)
    {
        var logger = endpoints.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Kaleido.Process.Startup");
        if (logger.IsEnabled(LogLevel.Information))
        {
            LogEndpointsMapped(logger, prefix, process.Steps.Count, process.InitialSteps.Count);
        }
    }

    private static void MapStep<TStep>(IEndpointRouteBuilder endpoints, StepDefinition step, AuthorizationMetadata authorization, KaleidoServerOptions options)
        where TStep : class
    {
        var displayName = step.DisplayName ?? step.Id;
        endpoints.MapPost(ProcessRoutePaths.ExecuteStep(step.Id.ToLowerInvariant()),
                async (KaleidoJsonBody<ExecuteStepRequest<TStep>> request, IProcessExecutionService service, CancellationToken cancellationToken) =>
                    Results.Ok(await service.ExecuteStepAsync(request.Value, cancellationToken)))
            .AddEndpointFilter<ProcessIdempotencyEndpointFilter>()
            .WithKaleidoAuthorization(authorization, options)
            .WithName(ProcessEndpointNames.StepExecutionEndpointName(step.Id.ToLowerInvariant()))
            .WithTags(displayName)
            .WithSummary($"Execute {displayName}.")
            .WithDescription($"Executes the '{displayName}' process step. " +
                "Send a JSON body with a required processStep property containing the step input. " +
                "To resume, send X-Kaleido-Process-Id as a request header; omit it to create a new process. " +
                "The ProcessResult includes processId, state, requiredStep, availableSteps and step outcomes; " +
                "the process id is echoed in the X-Kaleido-Process-Id response header.")
            .Accepts<ExecuteStepRequest<TStep>>("application/json")
            .Produces<ProcessResult>();
    }

    // Only locally representable V1 access may become an ASP.NET or runtime authorization rule.
    internal static AuthorizationMetadata ToAuthorization(this AccessDefinition? access, string serviceName)
    {
        if (access is null or { Mode: "unspecified", Requirements.Count: 0 })
        {
            return AuthorizationMetadata.Unspecified;
        }

        if (access is { Mode: "anonymous", Requirements.Count: 0 })
        {
            return new AuthorizationMetadata(Policy: null, Roles: []) { AllowAnonymous = true };
        }

        if (access is not { Mode: "restricted", Requirements.Count: >= 1 and <= 2 })
        {
            throw new KaleidoConfigurationException(ProcessorErrorCodes.InvalidRegistration,
                "Process V1 access cannot be represented by local authorization.");
        }

        string[] roles = [];
        string? policy = null;
        foreach (var requirement in access.Requirements)
        {
            if (requirement is { Type: "role", Namespace: null, Match: "any" }
                && roles.Length == 0 && requirement.Values.Count > 0
                && requirement.Values.All(value => !string.IsNullOrWhiteSpace(value)))
            {
                roles = requirement.Values.ToArray();
            }
            else if (requirement is { Type: "policy-reference", Match: "all" }
                && string.Equals(requirement.Namespace, serviceName, StringComparison.Ordinal)
                && policy is null && requirement.Values.Count == 1
                && !string.IsNullOrWhiteSpace(requirement.Values[0]))
            {
                policy = requirement.Values[0];
            }
            else
            {
                throw new KaleidoConfigurationException(ProcessorErrorCodes.InvalidRegistration,
                "Process V1 access cannot be represented by local authorization.");
            }
        }

        return new AuthorizationMetadata(policy, roles);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Process endpoints mapped at route prefix {RoutePrefix} with {ProcessStepCount} process steps and {InitialStepCount} initial steps.")]
    private static partial void LogEndpointsMapped(ILogger logger, string routePrefix, int processStepCount, int initialStepCount);
}
