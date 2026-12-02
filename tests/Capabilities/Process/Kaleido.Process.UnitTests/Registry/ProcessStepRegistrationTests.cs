using Kaleido.UnitTests;

namespace Kaleido.Process.Registry.UnitTests;

public sealed class ProcessStepRegistrationTests : SutFixture
{
    private static ProcessStepRegistration CreateSut(
        Type stepType,
        Type? resultType = null,
        Func<Task, IProcessStepHandlerResult>? result = null,
        Func<object, object, ProcessStepContext, CancellationToken, Task>? invoke = null) =>
        new(stepType, resultType, typeof(object), result, invoke);

    [Fact]
    public void Registration_RetainsOnlyPrivateClrExecutionHandles()
    {
        var registration = CreateSut(typeof(TestStep), typeof(TestResult));

        Assert.Equal(typeof(TestStep), registration.StepType);
        Assert.Equal(typeof(TestResult), registration.StepResultType);
        Assert.Equal(typeof(object), registration.HandlerType);
        Assert.DoesNotContain(typeof(ProcessStepRegistration).GetProperties(), property =>
            property.Name is "Metadata" or "Dependencies" or "AvailableAfter" or "AvailableUntil" or "Repeatable");
    }

    [Fact]
    public void Registration_RetainsTheHandlerInvocationDelegates()
    {
        Func<Task, IProcessStepHandlerResult> result = _ => throw new NotSupportedException();
        Func<object, object, ProcessStepContext, CancellationToken, Task> invoke = (_, _, _, _) => Task.CompletedTask;

        var registration = CreateSut(typeof(TestStep), result: result, invoke: invoke);

        Assert.Same(result, registration.GetResultFromTask);
        Assert.Same(invoke, registration.InvokeHandlerAsync);
    }

    private sealed record TestStep : IProcessStep;

    private sealed record TestResult;
}
