using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Control.Http.Server;

internal sealed class HttpRegistryPublicationValidator : IRegistryTransportPublicationValidator
{
    public string Transport => "http";

    public TransportRouteDefinition? DefaultRoute(RegistryRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        return new TransportRouteDefinition { Transport = Transport, Http = new HttpRouteDefinition { BasePath = "/" } };
    }

    public string? Validate(RegistryRegistration registration, TransportRouteDefinition route)
    {
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentNullException.ThrowIfNull(route);
        if (!string.Equals(route.Http?.BasePath, "/", StringComparison.Ordinal))
        {
            return "The HTTP transport route must use the service-local root '/' without an origin or version prefix.";
        }

        if (registration.Processes.Any(process => process is null || InvalidProcess(process))
            || registration.Queryables.Any(queryable => queryable is null || InvalidQueryable(queryable)))
        {
            return "Capability descriptions and HTTP bindings must have non-null collections and named operations and methods.";
        }

        var processes = registration.Processes.SelectMany(process => process.Bindings
            .Concat(process.Steps.SelectMany(step => step.Bindings)));
        var queryables = registration.Queryables.SelectMany(queryable => queryable.Bindings
            .Concat(queryable.Views.SelectMany(view => view.Bindings)));
        return processes.Any(binding => IsHttp(binding) && !ValidPublishedPath(binding.Http?.Path, "/processes/"))
            || queryables.Any(binding => IsHttp(binding) && !ValidPublishedPath(binding.Http?.Path, "/queryable/"))
            ? "A capability HTTP path must be safe and beneath /processes/ or /queryable/, respectively."
            : null;
    }

    private static bool InvalidProcess(ProcessDefinition process) =>
        InvalidBindings(process.Bindings)
        || process.InitialSteps?.Any(id => string.IsNullOrWhiteSpace(id)) != false
        || process.Steps?.Any(step => step is null || InvalidStep(step)) != false;

    private static bool InvalidStep(StepDefinition step) =>
        InvalidBindings(step.Bindings)
        || step.Inputs?.Any(input => input is null) != false
        || step.Availability is null
        || step.Availability.DependsOn?.Any(id => string.IsNullOrWhiteSpace(id)) != false
        || step.Availability.AvailableAfter?.Any(id => string.IsNullOrWhiteSpace(id)) != false
        || step.Availability.AvailableUntil?.Any(id => string.IsNullOrWhiteSpace(id)) != false;

    private static bool InvalidQueryable(QueryableDefinition queryable) =>
        InvalidBindings(queryable.Bindings)
        || queryable.Fields?.Any(field => field is null) != false
        || queryable.Parameters?.Any(parameter => parameter is null) != false
        || queryable.Views?.Any(view => view is null || view.Parameters?.Any(parameter => parameter is null) != false
            || view.Result is null || InvalidBindings(view.Bindings)) != false;

    private static bool InvalidBindings(IReadOnlyList<BindingDefinition>? bindings) =>
        bindings?.Any(binding => binding is null
            || string.IsNullOrWhiteSpace(binding.Transport) || string.IsNullOrWhiteSpace(binding.Operation)
            || (IsHttp(binding) && (binding.Http is null || binding.Grpc is not null || string.IsNullOrWhiteSpace(binding.Http.Method)))) != false;

    private static bool IsHttp(BindingDefinition binding) =>
        string.Equals(binding.Transport, "http", StringComparison.OrdinalIgnoreCase);

    private static bool ValidPublishedPath(string? path, string prefix) =>
        path?.StartsWith(prefix, StringComparison.Ordinal) == true
        && path.IndexOfAny(['%', '\\', '?', '#']) < 0
        && path.Split('/').Skip(1).All(segment => segment.Length > 0 && segment is not ("." or ".."));
}
