namespace Kaleido.Process.Registry;

/// <summary>
/// Private CLR execution handles for a registered step. Its identity, availability, behavior,
/// input rules and authorization live only in the cached Registry V1 step definition.
/// </summary>
/// <param name="StepType">The step's CLR input type.</param>
/// <param name="StepResultType">The handler's typed response, or null when it has none.</param>
/// <param name="HandlerType">The handler resolved from dependency injection for each invocation.</param>
/// <param name="GetResultFromTask">Reads the handler result from its completed task.</param>
/// <param name="InvokeHandlerAsync">Invokes the handler with the step, context and cancellation token.</param>
[ExcludeFromCodeCoverage]
internal sealed record ProcessStepRegistration(
    Type StepType,
    Type? StepResultType,
    Type HandlerType,
    Func<Task, IProcessStepHandlerResult>? GetResultFromTask = null,
    Func<object, object, ProcessStepContext, CancellationToken, Task>? InvokeHandlerAsync = null);
