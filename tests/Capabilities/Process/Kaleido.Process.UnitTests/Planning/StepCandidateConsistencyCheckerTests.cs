using Kaleido.Contracts.Registry.V1;
using Kaleido.Process.Context;
using Kaleido.Process.Registry;

using Kaleido.UnitTests;

namespace Kaleido.Process.Planning.UnitTests;

public sealed class StepCandidateConsistencyCheckerTests
    : SutFixture
{
    private readonly Dictionary<Type, StepDefinition> _steps = [];

    [Fact]
    public void Validate_WhenCandidateAlreadyInvalid_SkipsValidation()
    {
        var checker =
            CreateSut();

        var candidate =
            StepCandidate.Invalid(
                "step-a",
                ProcessorErrorCodes.InvalidRequest,
                "already invalid");

        checker.Validate(
            [candidate],
            new ProcessContext
            {
                ProcessId = Guid.NewGuid(),
                ProcessorName = "test-processor"
            });

        Assert.Equal(
            StepCandidateStatus.Invalid,
            candidate.Status);

        Assert.Single(candidate.Messages);
    }

    [Fact]
    public void Validate_WhenStepWasPreviouslyCompleted_MarksCandidateSatisfied()
    {
        var checker =
            CreateSut();

        var registration =
            CreateRegistration<StepA>("step-a");

        var candidate =
            CreateCandidate(
                registration);

        var context =
            new ProcessContext
            {
                ProcessId = Guid.NewGuid(),
                ProcessorName = "test-processor",
                Steps =
                [
                    new StepContext
                    {
                        StepName = "step-a",
                        Status = StepExecutionStatus.Completed
                    }
                ]
            };

        checker.Validate(
            [candidate],
            context);

        Assert.Equal(
            StepCandidateStatus.Satisfied,
            candidate.Status);
    }

    [Fact]
    public void Validate_WhenHistoricalStepIsNotCompleted_DoesNotMarkSatisfied()
    {
        var checker =
            CreateSut();

        var registration =
            CreateRegistration<StepA>("step-a");

        var candidate =
            CreateCandidate(registration);

        var context =
            new ProcessContext
            {
                ProcessId = Guid.NewGuid(),
                ProcessorName = "test-processor",
                Steps =
                [
                    new StepContext
                    {
                        StepName = "step-a",
                        Status = StepExecutionStatus.Pending
                    }
                ]
            };

        checker.Validate(
            [candidate],
            context);

        Assert.NotEqual(
            StepCandidateStatus.Satisfied,
            candidate.Status);
    }

    [Fact]
    public void Validate_WhenDependencySatisfiedByHistory_RemainsValid()
    {
        var dependency =
            CreateRegistration<StepA>("step-a");

        var target =
            CreateRegistration<StepB>("step-b", [dependency]);

        var checker =
            CreateSut();

        var candidate =
            CreateCandidate(target);

        var context =
            new ProcessContext
            {
                ProcessId = Guid.NewGuid(),
                ProcessorName = "test-processor",
                Steps =
                [
                    new StepContext
                    {
                        StepName = "step-a",
                        Status = StepExecutionStatus.Completed
                    }
                ]
            };

        checker.Validate(
            [candidate],
            context);

        Assert.False(candidate.HasErrors);
    }

    [Fact]
    public void Validate_WhenDependencySatisfiedByCandidate_RemainsValid()
    {
        var dependency =
            CreateRegistration<StepA>("step-a");

        var target =
            CreateRegistration<StepB>("step-b", [dependency]);

        var checker =
            CreateSut();

        var dependencyCandidate =
            CreateCandidate(dependency);

        var targetCandidate =
            CreateCandidate(target);

        checker.Validate(
            [
                dependencyCandidate,
                targetCandidate
            ],
            new ProcessContext
            {
                ProcessId = Guid.NewGuid(),
                ProcessorName = "test-processor"
            });

        Assert.False(targetCandidate.HasErrors);
    }

    [Fact]
    public void Validate_WhenDependencyCandidateIsInvalid_DependencyNotSatisfied()
    {
        var dependency =
            CreateRegistration<StepA>("step-a");

        var target =
            CreateRegistration<StepB>("step-b", [dependency]);

        var checker =
            CreateSut();

        var dependencyCandidate =
            new StepCandidate
            {
                StepName = "step-a",
                Registration = dependency,
                Status = StepCandidateStatus.Invalid,
                Step = new object()
            };

        dependencyCandidate.AddError(
            ProcessorErrorCodes.InvalidRequest,
            "invalid");

        var targetCandidate =
            CreateCandidate(target);

        checker.Validate(
            [
                dependencyCandidate,
                targetCandidate
            ],
            new ProcessContext { ProcessId = Guid.NewGuid(), ProcessorName = "test-processor" });

        Assert.Equal(
            StepCandidateStatus.Invalid,
            targetCandidate.Status);

        Assert.Contains(
            targetCandidate.Messages,
            x => x.Code ==
                 ProcessorErrorCodes.DependencyNotSatisfied);
    }

    [Fact]
    public void Validate_WhenDependencyNotSatisfied_MarksCandidateInvalid()
    {
        var dependency =
            CreateRegistration<StepA>("step-a");

        var target =
            CreateRegistration<StepB>(
                "step-b",
                [dependency]);

        var checker =
            CreateSut();

        var candidate =
            CreateCandidate(target);

        checker.Validate(
            [candidate],
            new ProcessContext { ProcessId = Guid.NewGuid(), ProcessorName = "test-processor" });

        Assert.Equal(
            StepCandidateStatus.Invalid,
            candidate.Status);

        Assert.True(candidate.HasErrors);

        Assert.Contains(
            candidate.Messages,
            x => x.Code ==
                 ProcessorErrorCodes.DependencyNotSatisfied);
    }

    [Fact]
    public void Validate_WhenMultipleDependenciesMissing_AddsErrorForEachDependency()
    {
        var stepA =
            CreateRegistration<StepA>("step-a");

        var stepB =
            CreateRegistration<StepB>("step-b");

        var stepC =
            CreateRegistration<StepC>("step-c", [stepA, stepB]);

        var checker =
            CreateSut();

        var candidate =
            CreateCandidate(stepC);

        checker.Validate(
            [candidate],
            new ProcessContext { ProcessId = Guid.NewGuid(), ProcessorName = "test-processor" });

        Assert.Equal(
            StepCandidateStatus.Invalid,
            candidate.Status);

        Assert.Equal(
            2,
            candidate.Messages.Count(x =>
                x.Code ==
                ProcessorErrorCodes.DependencyNotSatisfied));
    }

    [Fact]
    public void Validate_WhenRepeatableStepPreviouslyCompleted_RemainsBuilt()
    {
        var checker =
            CreateSut();

        var registration =
            CreateRegistration<StepA>(
                "step-a",
                repeatable: true);

        var candidate =
            CreateCandidate(
                registration);

        var context =
            new ProcessContext
            {
                ProcessId = Guid.NewGuid(),
                ProcessorName = "test-processor",
                Steps =
                [
                    new StepContext
                {
                    StepName = "step-a",
                    Status = StepExecutionStatus.Completed
                }
                ]
            };

        checker.Validate(
            [candidate],
            context);

        Assert.Equal(
            StepCandidateStatus.Built,
            candidate.Status);
    }

    [Fact]
    public void Validate_WhenRepeatableStepPreviouslyCompleted_AddsRepeatableMessage()
    {
        var checker =
            CreateSut();

        var registration =
            CreateRegistration<StepA>(
                "step-a",
                repeatable: true);

        var candidate =
            CreateCandidate(
                registration);

        var context =
            new ProcessContext
            {
                ProcessId = Guid.NewGuid(),
                ProcessorName = "test-processor",
                Steps =
                [
                    new StepContext
                {
                    StepName = "step-a",
                    Status = StepExecutionStatus.Completed
                }
                ]
            };

        checker.Validate(
            [candidate],
            context);

        Assert.Contains(
            candidate.Messages,
            x => x.Code ==
                 ProcessorErrorCodes.RepeatableStep);
    }

    [Fact]
    public void Validate_WhenCircularDependencyExists_DoesNotDetectCircularDependency()
    {
        // Current implementation does NOT detect circular dependencies
        // This test documents the current behavior
        // A depends on B, B depends on A - this should be detected but currently isn't

        var checker = CreateSut();

        var stepA = CreateRegistration<StepA>("step-a");
        var stepB = CreateRegistration<StepB>("step-b");

        var registrationA = CreateRegistration<StepA>("step-a", [stepB]);
        var registrationB = CreateRegistration<StepB>("step-b", [stepA]);

        var candidateA = CreateCandidate(registrationA);
        var candidateB = CreateCandidate(registrationB);

        var context = new ProcessContext
        {
            ProcessId = Guid.NewGuid(),
            ProcessorName = "test-processor"
        };

        // KNOWN-BROKEN: circular dependency detection is not implemented.
        // This test asserts current behavior — if a future fix detects the
        // cycle and marks candidates invalid, update this test accordingly
        // (it is not a regression).
        checker.Validate([candidateA, candidateB], context);

        // Both candidates remain valid (current behavior)
        Assert.Equal(StepCandidateStatus.Built, candidateA.Status);
        Assert.Equal(StepCandidateStatus.Built, candidateB.Status);
    }

    [Fact]
    public void Validate_WhenAValidCandidateHasNoRegistration_ThrowsAFrameworkException()
    {
        var candidate = new StepCandidate { StepName = "step-a", Status = StepCandidateStatus.Built };

        var exception =
            Assert.Throws<Kaleido.Exceptions.KaleidoFrameworkException>(() =>
                CreateSut().Validate([candidate], new ProcessContext { ProcessId = Guid.NewGuid(), ProcessorName = "test-processor" }));

        Assert.Equal(Kaleido.Exceptions.FrameworkErrorCodes.MissingRegistration, exception.Code);
        Assert.Contains("step-a", exception.Message);
    }

    [Fact]
    public void Validate_AnInvalidCandidateWithoutARegistration_DoesNotSatisfyADependency()
    {
        var dependency = CreateRegistration<StepA>("step-a");
        var target = CreateCandidate(CreateRegistration<StepB>("step-b", [dependency]));
        var unregistered = StepCandidate.Invalid("unknown", ProcessorErrorCodes.InvalidRequest, "unknown step");

        CreateSut().Validate([unregistered, target], new ProcessContext { ProcessId = Guid.NewGuid(), ProcessorName = "test-processor" });

        Assert.Equal(StepCandidateStatus.Invalid, target.Status);
        Assert.Contains(target.Messages, x => x.Code == ProcessorErrorCodes.DependencyNotSatisfied);
    }

    private StepCandidateConsistencyChecker CreateSut()
    {
        var definitions = new Mock<IProcessV1Definitions>();
        definitions.Setup(x => x.Step(It.IsAny<Type>()))
            .Returns((Type type) => _steps[type]);
        return new StepCandidateConsistencyChecker(definitions.Object);
    }

    private ProcessStepRegistration CreateRegistration<TStep>(
        string name,
        IReadOnlyCollection<ProcessStepRegistration>? dependencies = null,
        bool repeatable = false)
    {
        _steps[typeof(TStep)] = new StepDefinition
        {
            Id = name,
            Availability = new StepAvailabilityDefinition
            {
                DependsOn = (dependencies ?? []).Select(x => _steps[x.StepType].Id).ToArray()
            },
            Behavior = new StepBehaviorDefinition { Purpose = "operation", Repeatable = repeatable }
        };
        return new ProcessStepRegistration(typeof(TStep), typeof(object), typeof(object));
    }

    private StepCandidate CreateCandidate(
        ProcessStepRegistration registration)
    {
        return new StepCandidate
        {
            StepName = _steps[registration.StepType].Id,
            Registration = registration,
            Status = StepCandidateStatus.Built,
            Step = new object()
        };
    }

    private sealed class StepA;

    private sealed class StepB;

    private sealed class StepC;
}
