using Kaleido.Contracts.Registry.V1;
using Kaleido.Grpc.V1;
using Kaleido.Registry.Server;

namespace Kaleido.Registry.Control.Grpc.Server;

internal sealed class GrpcRegistryPublicationValidator : IRegistryTransportPublicationValidator
{
    private static readonly string ProcessService = KaleidoProcess.Descriptor.FullName;
    private static readonly string ExecuteMethod = KaleidoProcess.Descriptor.Methods.Single(method => string.Equals(method.Name, "Execute", StringComparison.Ordinal)).Name;
    private static readonly string QueryService = KaleidoQueryable.Descriptor.FullName;
    private static readonly string QueryMethod = KaleidoQueryable.Descriptor.Methods.Single(method => string.Equals(method.Name, "Query", StringComparison.Ordinal)).Name;

    public string Transport => "grpc";

    public TransportRouteDefinition? DefaultRoute(RegistryRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        return Bindings(registration).Any(binding => IsGrpc(binding)) ? new TransportRouteDefinition { Transport = Transport } : null;
    }

    public string? Validate(RegistryRegistration registration, TransportRouteDefinition route)
    {
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentNullException.ThrowIfNull(route);
        if (!string.Equals(route.Transport, Transport, StringComparison.OrdinalIgnoreCase) || route.Http is not null)
        {
            return "A gRPC route must name only the grpc transport, without an HTTP root or a destination.";
        }

        if (registration.Processes.Any(process => process is null || process.Bindings is null || process.Steps is null ||
            process.Bindings.Any(binding => IsGrpc(binding) && !Valid(binding, ProcessService, ExecuteMethod, "execute")) ||
            process.Steps.Any(step => step?.Bindings?.Any(binding => IsGrpc(binding) &&
                !Valid(binding, ProcessService, ExecuteMethod, "execute")) != false)) ||
            registration.Queryables.Any(queryable => queryable is null || queryable.Bindings is null || queryable.Views is null ||
                queryable.Bindings.Any(binding => IsGrpc(binding) && !Valid(binding, QueryService, QueryMethod, "query")) ||
                queryable.Views.Any(view => view?.Bindings?.Any(binding => IsGrpc(binding) &&
                    !Valid(binding, QueryService, QueryMethod, "query")) != false)))
        {
            return "A gRPC binding must name a supported capability operation, protobuf service and method without HTTP details.";
        }

        return Bindings(registration).Any(IsGrpc)
            ? null
            : "A gRPC route has no callable gRPC capability binding.";
    }

    private static bool IsGrpc(BindingDefinition? binding) =>
        string.Equals(binding?.Transport, "grpc", StringComparison.OrdinalIgnoreCase);

    private static bool Valid(BindingDefinition binding, string service, string method, string operation) =>
        binding.Http is null && binding.Grpc is { } grpc
        && string.Equals(binding.Operation, operation, StringComparison.Ordinal)
        && string.Equals(grpc.Service, service, StringComparison.Ordinal)
        && string.Equals(grpc.Method, method, StringComparison.Ordinal);

    private static IEnumerable<BindingDefinition> Bindings(RegistryRegistration registration) =>
        registration.Processes.SelectMany(process => (process.Bindings ?? [])
                .Concat((process.Steps ?? []).Where(step => step is not null).SelectMany(step => step.Bindings ?? [])))
            .Concat(registration.Queryables.SelectMany(queryable => (queryable.Bindings ?? [])
                .Concat((queryable.Views ?? []).Where(view => view is not null).SelectMany(view => view.Bindings ?? []))));
}
