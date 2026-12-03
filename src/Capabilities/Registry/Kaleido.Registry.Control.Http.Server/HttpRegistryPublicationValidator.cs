namespace Kaleido.Registry.Control.Http.Server;

internal sealed class HttpRegistryPublicationValidator : IRegistryTransportPublicationValidator
{
    public string Transport => "http";

    public RegistryTransportRoute? DefaultRoute(RegistryInstanceRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        return new RegistryTransportRoute { Transport = Transport, GatewayRoute = "/" };
    }

    public string? Validate(RegistryInstanceRegistration registration, RegistryTransportRoute route)
    {
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentNullException.ThrowIfNull(route);
        if (!string.Equals(route.GatewayRoute, "/", StringComparison.Ordinal))
        {
            return "The HTTP transport route must use the service-local root '/' without an origin or version prefix.";
        }

        if (registration.Processes.Any(process => InvalidBindings(process.Bindings)
                || process.InitialSteps?.Any(InvalidStep) != false
                || process.Steps?.Any(InvalidDetailedStep) == true)
            || registration.Queryables.Any(queryable => InvalidBindings(queryable.Bindings)
                || queryable.Fields is null || queryable.Parameters is null || queryable.OutputFields is null
                || queryable.Views?.Any(view => view?.Parameters is null || view.OutputFields is null
                    || InvalidBindings(view.Bindings)) != false))
        {
            return "Capability descriptions and HTTP bindings must have non-null collections and named operations and methods.";
        }

        var processes = registration.Processes.SelectMany(process =>
            process.Bindings.Http.Select(operation => operation.Path)
                .Concat(process.InitialSteps.SelectMany(step => step.Bindings.Http.Select(operation => operation.Path)))
                .Concat((process.Steps ?? []).SelectMany(step => step.Bindings.Http.Select(operation => operation.Path)
                    .Concat(step.Dependencies.SelectMany(related => related.Bindings.Http.Select(operation => operation.Path)))
                    .Concat(step.AvailableAfter.SelectMany(related => related.Bindings.Http.Select(operation => operation.Path)))
                    .Concat(step.AvailableUntil.SelectMany(related => related.Bindings.Http.Select(operation => operation.Path))))));
        var queryables = registration.Queryables.SelectMany(queryable =>
            queryable.Bindings.Http.Select(operation => operation.Path)
                .Concat(queryable.Views.SelectMany(view => view.Bindings.Http.Select(operation => operation.Path))));
        return processes.Any(path => !ValidPublishedPath(path, "/processes/"))
            || queryables.Any(path => !ValidPublishedPath(path, "/queryable/"))
            ? "A capability HTTP path must be safe and beneath /processes/ or /queryable/, respectively."
            : null;
    }

    private static bool InvalidStep(ProcessStepContract? step) =>
        step is null || InvalidBindings(step.Bindings);

    private static bool InvalidDetailedStep(ProcessStepResponse? step) =>
        step is null || InvalidStep(step)
        || step.Fields?.Any(field => field is null) != false
        || step.Dependencies?.Any(InvalidStep) != false
        || step.AvailableAfter?.Any(InvalidStep) != false
        || step.AvailableUntil?.Any(InvalidStep) != false;

    private static bool InvalidBindings(RegistryTransportBindings? bindings) =>
        bindings?.Http is not { } operations || operations.Any(operation => operation is null
            || string.IsNullOrWhiteSpace(operation.Operation) || string.IsNullOrWhiteSpace(operation.Method));

    private static bool ValidPublishedPath(string? path, string prefix) =>
        path?.StartsWith(prefix, StringComparison.Ordinal) == true
        && path.IndexOfAny(['%', '\\', '?', '#']) < 0
        && path.Split('/').Skip(1).All(segment => segment.Length > 0 && segment is not ("." or ".."));
}
