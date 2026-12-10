using Kaleido.Contracts.Registry.V1;
using Kaleido.Observability;
using Kaleido.Process.Context;

namespace Kaleido.Process.UnitTests;

public sealed class ProcessStateSnapshotTests : Kaleido.UnitTests.SutFixture<ProcessStateSnapshot>
{
    protected override ProcessStateSnapshot CreateSut() => new()
    {
        ProcessId = Guid.NewGuid(),
        ServiceName = "catalog",
    };

    [Fact]
    public async Task FilterStepsAsync_PreservesAttemptsButHidesExpiredAndUnknownNeverRunSteps()
    {
        var now = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        var steps = new ProcessStateStep[]
        {
            new() { StepName = "Cutoff", Status = StepExecutionStatus.Completed, FirstExecuted = now },
            new() { StepName = "Expired", Status = StepExecutionStatus.Pending },
            new() { StepName = "Future", Status = StepExecutionStatus.Pending },
            new() { StepName = "Unknown", Status = StepExecutionStatus.Pending },
            new() { StepName = "RemovedButAttempted", Status = StepExecutionStatus.ValidationFailed, FirstExecuted = now },
            new() { StepName = "LegacyAttempt", Status = StepExecutionStatus.Completed },
        };
        static StepDefinition Step(string name, IReadOnlyList<string>? until = null) => new()
        {
            Id = name,
            Availability = new StepAvailabilityDefinition { AvailableUntil = until ?? [] },
            Behavior = new StepBehaviorDefinition { Purpose = "operation" },
        };
        var process = new ProcessDefinition
        {
            Id = "clinic",
            Steps = [Step("Cutoff"), Step("Expired", ["cutoff"]), Step("Future")],
        };
        var checkedSteps = new List<string>();

        var visible = await ProcessStateSnapshot.FilterStepsAsync(steps, process, (step, _) =>
        {
            checkedSteps.Add(step.Id);
            return Task.FromResult(true);
        }, TestContext.Current.CancellationToken);

        Assert.Equal(["Cutoff", "Future", "RemovedButAttempted", "LegacyAttempt"], visible.Select(step => step.StepName));
        Assert.Equal(["Future"], checkedSteps);
        Assert.Equal(6, steps.Length);
    }

    [Fact]
    public void FromContext_KeepsProcessAndStepStateWithoutStoreOnlyMetadata()
    {
        var processId = Guid.NewGuid();
        var now = new DateTimeOffset(2026, 11, 17, 12, 0, 0, TimeSpan.Zero);
        var caller = new KaleidoCaller { Name = "alice", Id = "alice-1" };
        var questions = new InformationRequest { InformationRequestId = "confirm", ExchangeId = "exchange-1" };
        var context = new ProcessContext
        {
            ProcessId = processId,
            ProcessorName = "catalog",
            ProcessorVersion = "1",
            Version = 17,
            LatestRequestId = "internal-request",
            State = ProcessExecutionState.AwaitingInformation,
            RequiredStep = "ConfirmStep",
            RequiredInformationRequest = questions,
            AvailableSteps = ["NextStep"],
            Steps =
            [
                new StepContext { StepName = "ZuluStep", Status = StepExecutionStatus.Pending },
                new StepContext { StepName = "AlphaStep", Status = StepExecutionStatus.Completed, FirstExecuted = now, LastExecuted = now, StartedBy = caller, LastUpdatedBy = caller, LatestRequestId = "private-step-request" },
            ],
            CreatedUtc = now,
            UpdatedUtc = now,
            CreatedBy = caller,
            UpdatedBy = caller,
        };

        var snapshot = ProcessStateSnapshot.FromContext(context);

        Assert.Equal((processId, "catalog", "1"), (snapshot.ProcessId, snapshot.ServiceName, snapshot.ServiceVersion));
        Assert.Equal(ProcessExecutionState.AwaitingInformation, snapshot.State);
        Assert.Equal("ConfirmStep", snapshot.RequiredStep);
        Assert.Same(questions, snapshot.RequiredInformationRequest);
        Assert.Equal(["NextStep"], snapshot.AvailableSteps);
        Assert.Equal(["AlphaStep", "ZuluStep"], snapshot.Steps.Select(step => step.StepName));
        var step = snapshot.Steps.First();
        Assert.Equal(StepExecutionStatus.Completed, step.Status);
        Assert.Equal(now, step.FirstExecuted);
        Assert.Same(caller, step.StartedBy);
        Assert.Equal((now, now), (snapshot.CreatedUtc, snapshot.UpdatedUtc));
        Assert.Same(caller, snapshot.CreatedBy);
        Assert.DoesNotContain(typeof(ProcessStateSnapshot).GetProperties(), property => property.Name is "Version" or "LatestRequestId" or "ExecuteUrl" or "Bindings");
        Assert.DoesNotContain(typeof(ProcessStateStep).GetProperties(), property => property.Name is "LatestRequestId" or "ExecuteUrl" or "Bindings");
    }

    [Fact]
    public void FromContext_AHandOffKeepsTheTargetVersionForLaterStateReads()
    {
        var context = new ProcessContext
        {
            ProcessId = Guid.NewGuid(),
            ProcessorName = "origin",
            ProcessorVersion = "1",
            State = ProcessExecutionState.HandOff,
            TargetProcessorName = "target",
            TargetProcessorVersion = "2",
        };

        var snapshot = ProcessStateSnapshot.FromContext(context);

        Assert.Equal("1", snapshot.ServiceVersion);
        Assert.Equal("target", snapshot.TargetProcessorName);
        Assert.Equal("2", snapshot.TargetProcessorVersion);
    }
}
