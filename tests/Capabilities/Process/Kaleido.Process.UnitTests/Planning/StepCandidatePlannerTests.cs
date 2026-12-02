using Kaleido.Contracts.Registry.V1;
using Kaleido.Process.Registry;

using Kaleido.UnitTests;

namespace Kaleido.Process.Planning.UnitTests;

public sealed class StepCandidatePlannerTests
    : SutFixture
{
    private readonly Dictionary<Type, StepDefinition> _steps = [];

    [Fact]
    public void Build_WhenNoCandidates_ReturnsEmptyCollection()
    {
        var planner =
            CreateSut();

        var result =
            planner.Build([]);

        Assert.Empty(result);
    }

    [Fact]
    public void Build_WhenCandidateIsBuilt_IncludesInExecutionPlan()
    {
        var planner =
            CreateSut();

        var candidate =
            CreateCandidate<StepA>(
                StepCandidateStatus.Built);

        var result =
            planner.Build([candidate]);

        var planned =
            Assert.Single(result);

        Assert.True(planned.IncludedInExecutionPlan);
    }

    [Fact]
    public void Build_WhenCandidateIsInvalid_DoesNotIncludeInExecutionPlan()
    {
        var planner =
            CreateSut();

        var candidate =
            CreateCandidate<StepA>(
                StepCandidateStatus.Invalid);

        var result =
            planner.Build([candidate]);

        var returned =
            Assert.Single(result);

        Assert.False(returned.IncludedInExecutionPlan);
    }

    [Fact]
    public void Build_WhenCandidateIsSatisfied_DoesNotIncludeInExecutionPlan()
    {
        var planner =
            CreateSut();

        var candidate =
            CreateCandidate<StepA>(
                StepCandidateStatus.Satisfied);

        var result =
            planner.Build([candidate]);

        var returned =
            Assert.Single(result);

        Assert.False(returned.IncludedInExecutionPlan);
    }

    [Fact]
    public void Build_WhenMultipleBuiltCandidates_AllIncludedInExecutionPlan()
    {
        var planner =
            CreateSut();

        var candidateA =
            CreateCandidate<StepA>(
                StepCandidateStatus.Built);

        var candidateB =
            CreateCandidate<StepB>(
                StepCandidateStatus.Built);

        var result =
            planner.Build(
            [
                candidateA,
                candidateB
            ]);

        Assert.All(
            result,
            candidate =>
                Assert.True(candidate.IncludedInExecutionPlan));
    }

    [Fact]
    public void Build_WhenMixedStatuses_OnlyBuiltCandidatesIncludedInExecutionPlan()
    {
        var planner =
            CreateSut();

        var built =
            CreateCandidate<StepA>(
                StepCandidateStatus.Built);

        var invalid =
            CreateCandidate<StepB>(
                StepCandidateStatus.Invalid);

        var satisfied =
            CreateCandidate<StepC>(
                StepCandidateStatus.Satisfied);

        var result =
            planner.Build(
            [
                built,
                invalid,
                satisfied
            ]);

        Assert.True(built.IncludedInExecutionPlan);
        Assert.False(invalid.IncludedInExecutionPlan);
        Assert.False(satisfied.IncludedInExecutionPlan);

        Assert.Equal(3, result.Count);
    }

    [Fact]
    public void Build_WhenDependencyExists_OrdersDependencyBeforeDependent()
    {
        var registrationA =
            CreateRegistration<StepA>("step-a");

        var planner =
            CreateSut();

        var stepB =
            CreateCandidate<StepB>(
                StepCandidateStatus.Built,
                [registrationA]);

        var stepA =
            CreateCandidate<StepA>(
                StepCandidateStatus.Built);

        var result =
            planner.Build(
            [
                stepB,
            stepA
            ]);

        Assert.Equal(
            typeof(StepA),
            result.ElementAt(0).Registration!.StepType);

        Assert.Equal(
            typeof(StepB),
            result.ElementAt(1).Registration!.StepType);
    }

    [Fact]
    public void Build_WhenMultipleDependencyLevels_OrdersEntireDependencyChain()
    {
        var registrationA =
            CreateRegistration<StepA>("step-a");

        var registrationB =
            CreateRegistration<StepB>(
                "step-b",
                [registrationA]);

        var registrationC =
            CreateRegistration<StepC>(
                "step-c",
                [registrationB]);

        var planner =
            CreateSut();

        var stepC =
            CreateCandidate(
                StepCandidateStatus.Built,
                registrationC);

        var stepA =
            CreateCandidate(
                StepCandidateStatus.Built,
                registrationA);

        var stepB =
            CreateCandidate(
                StepCandidateStatus.Built,
                registrationB);

        var result =
            planner.Build(
            [
                stepC,
            stepA,
            stepB
            ]);

        Assert.Equal(
            typeof(StepA),
            result.ElementAt(0).Registration!.StepType);

        Assert.Equal(
            typeof(StepB),
            result.ElementAt(1).Registration!.StepType);

        Assert.Equal(
            typeof(StepC),
            result.ElementAt(2).Registration!.StepType);
    }

    [Fact]
    public void Build_WhenDependencyNotInCandidateList_IgnoresMissingDependency()
    {
        var dependency =
            CreateRegistration<StepA>("step-a");

        var planner =
            CreateSut();

        var stepB =
            CreateCandidate<StepB>(
                StepCandidateStatus.Built,
                [dependency]);

        var result =
            planner.Build([stepB]);

        var candidate =
            Assert.Single(result);

        Assert.Same(stepB, candidate);
        Assert.True(candidate.IncludedInExecutionPlan);
    }

    [Fact]
    public void Build_WhenNonExecutableCandidatesExist_ReturnsThemAfterPlannedCandidates()
    {
        var planner =
            CreateSut();

        var built =
            CreateCandidate<StepA>(
                StepCandidateStatus.Built);

        var invalid =
            CreateCandidate<StepB>(
                StepCandidateStatus.Invalid);

        var satisfied =
            CreateCandidate<StepC>(
                StepCandidateStatus.Satisfied);

        var result =
            planner.Build(
            [
                built,
                invalid,
                satisfied
            ]);

        Assert.Equal(
            StepCandidateStatus.Built,
            result.ElementAt(0).Status);

        Assert.Contains(
            result,
            x => x.Status == StepCandidateStatus.Invalid);

        Assert.Contains(
            result,
            x => x.Status == StepCandidateStatus.Satisfied);
    }

    [Fact]
    public void Build_WhenABuiltCandidateHasNoRegistration_ThrowsAFrameworkException()
    {
        var candidate = new StepCandidate { StepName = "orphan", Status = StepCandidateStatus.Built };

        var exception = Assert.Throws<Kaleido.Exceptions.KaleidoFrameworkException>(() => CreateSut().Build([candidate]));

        Assert.Equal(Kaleido.Exceptions.FrameworkErrorCodes.MissingRegistration, exception.Code);
        Assert.Contains("orphan", exception.Message);
    }

    private StepCandidatePlanner CreateSut()
    {
        var definitions = new Mock<IProcessV1Definitions>();
        definitions.Setup(x => x.Step(It.IsAny<Type>()))
            .Returns((Type type) => _steps[type]);
        return new StepCandidatePlanner(definitions.Object);
    }

    private StepCandidate CreateCandidate<TStep>(
        StepCandidateStatus status,
        IReadOnlyCollection<ProcessStepRegistration>? dependencies = null)
    {
        var registration = dependencies is null && _steps.ContainsKey(typeof(TStep))
            ? new ProcessStepRegistration(typeof(TStep), typeof(object), typeof(object))
            : CreateRegistration<TStep>(typeof(TStep).Name, dependencies);
        return CreateCandidate(status, registration);
    }

    private ProcessStepRegistration CreateRegistration<TStep>(
        string name,
        IReadOnlyCollection<ProcessStepRegistration>? dependencies = null)
    {
        _steps[typeof(TStep)] = new StepDefinition
        {
            Id = name,
            Availability = new StepAvailabilityDefinition
            {
                DependsOn = (dependencies ?? []).Select(x => _steps[x.StepType].Id).ToArray()
            },
            Behavior = new StepBehaviorDefinition { Purpose = "operation" }
        };
        return new ProcessStepRegistration(typeof(TStep), typeof(object), typeof(object));
    }

    private static StepCandidate CreateCandidate(
        StepCandidateStatus status,
        ProcessStepRegistration registration)
    {
        return new StepCandidate
        {
            StepName = registration.StepType.Name,
            Status = status,
            Step = new object(),
            Registration = registration
        };
    }

    private sealed class StepA;

    private sealed class StepB;

    private sealed class StepC;
}
