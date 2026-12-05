using Kaleido.Contracts.Registry.V1;
using Kaleido.Process.Context;
using Kaleido.Process.Registry;

using Kaleido.UnitTests;

namespace Kaleido.Process.Execution.UnitTests;

public sealed class StepAvailabilityResolverTests
    : SutFixture
{
    private readonly Dictionary<ProcessStepRegistration, StepDefinition> _steps = [];

    [Fact]
    public void ResolveCurrent_UsesOnlyCompletedSteps()
    {
        var initial = CreateRegistration<TestStepA>("step-a");
        var after = CreateRegistration<TestStepB>("step-b", dependencies: [initial]);

        var resolver = CreateSut(initial, after);

        Assert.Equal(["step-a"], resolver.ResolveCurrent(CreateContext()));
        Assert.Equal(["step-b"], resolver.ResolveCurrent(CreateContext(("step-a", StepExecutionStatus.Completed))));
    }

    [Fact]
    public void ResolveCurrent_NeverOffersAnInformationStep()
    {
        var resolver =
            CreateSut(
                CreateRegistration<TestStepA>("step-a"),
                CreateRegistration<TestInformationStep>("info-step", repeatable: true));

        Assert.Equal(["step-a"], resolver.ResolveCurrent(CreateContext()));
    }

    [Fact]
    public void ResolveCurrent_KeepsAFailedStepAvailableForRetry()
    {
        var resolver = CreateSut(CreateRegistration<TestStepA>("step-a"));

        Assert.Equal(["step-a"], resolver.ResolveCurrent(CreateContext(("step-a", StepExecutionStatus.Exception))));
    }

    [Fact]
    public void Resolve_WhenCandidateHasNoDependencies_ReturnsCandidate()
    {
        var currentRegistration =
            CreateRegistration<TestStepA>(
                "step-a");

        var nextRegistration =
            CreateRegistration<TestStepB>(
                "step-b");

        var current =
            CreateCandidate(
                "step-a",
                currentRegistration);

        var next =
            CreateCandidate(
                "step-b",
                nextRegistration);

        var resolver = CreateSut(nextRegistration);

        var result =
            resolver.Resolve(
                current,
                [next],
                CreateContext());

        AssertContainsStep(result, "step-b");
    }

    [Fact]
    public void Resolve_WhenDependencyIsCurrentCandidate_ReturnsCandidate()
    {
        var currentRegistration =
            CreateRegistration<TestStepA>(
                "step-a");

        var dependentRegistration =
            CreateRegistration<TestStepB>(
                "step-b",
                dependencies:
                [
                    currentRegistration
                ]);

        var current =
            CreateCandidate(
                "step-a",
                currentRegistration);

        var dependent =
            CreateCandidate(
                "step-b",
                dependentRegistration);

        var resolver = CreateSut(dependentRegistration);

        var result =
            resolver.Resolve(
                current,
                [dependent],
                CreateContext());

        AssertContainsStep(result, "step-b");
    }

    [Fact]
    public void Resolve_WhenDependencyIsCompletedInContext_ReturnsCandidate()
    {
        var completedRegistration =
            CreateRegistration<TestStepA>(
                "step-a");

        var currentRegistration =
            CreateRegistration<TestStepB>(
                "step-b");

        var dependentRegistration =
            CreateRegistration<TestStepC>(
                "step-c",
                dependencies:
                [
                    completedRegistration
                ]);

        var current =
            CreateCandidate(
                "step-b",
                currentRegistration);

        var dependent =
            CreateCandidate(
                "step-c",
                dependentRegistration);

        var resolver = CreateSut(completedRegistration, dependentRegistration);

        var result =
            resolver.Resolve(
                current,
                [dependent],
                CreateContext(
                    ("step-a", StepExecutionStatus.Completed)));

        AssertContainsStep(result, "step-c");
    }

    [Fact]
    public void Resolve_WhenDependencyIsNotCompleted_DoesNotReturnCandidate()
    {
        var missingDependencyRegistration =
            CreateRegistration<TestStepA>(
                "step-a");

        var currentRegistration =
            CreateRegistration<TestStepB>(
                "step-b");

        var dependentRegistration =
            CreateRegistration<TestStepC>(
                "step-c",
                dependencies:
                [
                    missingDependencyRegistration
                ]);

        var current =
            CreateCandidate(
                "step-b",
                currentRegistration);

        var dependent =
            CreateCandidate(
                "step-c",
                dependentRegistration);

        var resolver = CreateSut();

        var result =
            resolver.Resolve(
                current,
                [dependent],
                CreateContext());

        AssertDoesNotContainStep(result, "step-c");
    }

    [Fact]
    public void Resolve_WhenStepAlreadyCompleted_DoesNotReturnCandidate()
    {
        var completedRegistration =
            CreateRegistration<TestStepA>(
                "step-a");

        var currentRegistration =
            CreateRegistration<TestStepB>(
                "step-b");

        var completedCandidate =
            CreateCandidate(
                "step-a",
                completedRegistration);

        var current =
            CreateCandidate(
                "step-b",
                currentRegistration);

        var resolver = CreateSut(completedRegistration);

        var result =
            resolver.Resolve(
                current,
                [completedCandidate],
                CreateContext(
                    ("step-a", StepExecutionStatus.Completed)));

        AssertDoesNotContainStep(result, "step-a");
    }

    [Fact]
    public void Resolve_WhenCandidateIsCurrentCandidate_DoesNotReturnCurrentCandidate()
    {
        var currentRegistration =
            CreateRegistration<TestStepA>(
                "step-a");

        var current =
            CreateCandidate(
                "step-a",
                currentRegistration);

        var resolver = CreateSut();

        var result =
            resolver.Resolve(
                current,
                [current],
                CreateContext());

        AssertDoesNotContainStep(result, "step-a");
    }

    [Fact]
    public void Resolve_WhenAvailableAfterIsCurrentCandidate_ReturnsCandidate()
    {
        var currentRegistration =
            CreateRegistration<TestStepA>(
                "step-a");

        var availableAfterRegistration =
            CreateRegistration<TestStepB>(
                "step-b",
                availableAfter:
                [
                    currentRegistration
                ]);

        var current =
            CreateCandidate(
                "step-a",
                currentRegistration);

        var availableAfter =
            CreateCandidate(
                "step-b",
                availableAfterRegistration);

        var resolver = CreateSut(availableAfterRegistration);

        var result =
            resolver.Resolve(
                current,
                [availableAfter],
                CreateContext());

        AssertContainsStep(result, "step-b");
    }

    [Fact]
    public void Resolve_WhenAvailableAfterIsCompletedInContext_ReturnsCandidate()
    {
        var completedRegistration =
            CreateRegistration<TestStepA>(
                "step-a");

        var currentRegistration =
            CreateRegistration<TestStepB>(
                "step-b");

        var availableAfterRegistration =
            CreateRegistration<TestStepC>(
                "step-c",
                availableAfter:
                [
                    completedRegistration
                ]);

        var current =
            CreateCandidate(
                "step-b",
                currentRegistration);

        var availableAfter =
            CreateCandidate(
                "step-c",
                availableAfterRegistration);

        var resolver = CreateSut(completedRegistration, availableAfterRegistration);

        var result =
            resolver.Resolve(
                current,
                [availableAfter],
                CreateContext(
                    ("step-a", StepExecutionStatus.Completed)));

        AssertContainsStep(result, "step-c");
    }

    [Fact]
    public void Resolve_WhenAvailableAfterIsNotCompleted_DoesNotReturnCandidate()
    {
        var requiredPriorRegistration =
            CreateRegistration<TestStepA>(
                "step-a");

        var currentRegistration =
            CreateRegistration<TestStepB>(
                "step-b");

        var availableAfterRegistration =
            CreateRegistration<TestStepC>(
                "step-c",
                availableAfter:
                [
                    requiredPriorRegistration
                ]);

        var current =
            CreateCandidate(
                "step-b",
                currentRegistration);

        var availableAfter =
            CreateCandidate(
                "step-c",
                availableAfterRegistration);

        var resolver = CreateSut();

        var result =
            resolver.Resolve(
                current,
                [availableAfter],
                CreateContext());

        AssertDoesNotContainStep(result, "step-c");
    }

    [Fact]
    public void Resolve_WhenAvailableUntilIsNotCompleted_ReturnsCandidate()
    {
        var untilRegistration =
            CreateRegistration<TestStepA>(
                "step-a");

        var currentRegistration =
            CreateRegistration<TestStepB>(
                "step-b");

        var availableUntilRegistration =
            CreateRegistration<TestStepC>(
                "step-c",
                availableUntil:
                [
                    untilRegistration
                ]);

        var current =
            CreateCandidate(
                "step-b",
                currentRegistration);

        var availableUntil =
            CreateCandidate(
                "step-c",
                availableUntilRegistration);

        var resolver = CreateSut(availableUntilRegistration);

        var result =
            resolver.Resolve(
                current,
                [availableUntil],
                CreateContext());

        AssertContainsStep(result, "step-c");
    }

    [Fact]
    public void Resolve_WhenAvailableUntilIsCompletedInContext_DoesNotReturnCandidate()
    {
        var completedRegistration =
            CreateRegistration<TestStepA>(
                "step-a");

        var currentRegistration =
            CreateRegistration<TestStepB>(
                "step-b");

        var availableUntilRegistration =
            CreateRegistration<TestStepC>(
                "step-c",
                availableUntil:
                [
                    completedRegistration
                ]);

        var current =
            CreateCandidate(
                "step-b",
                currentRegistration);

        var availableUntil =
            CreateCandidate(
                "step-c",
                availableUntilRegistration);

        var resolver = CreateSut(completedRegistration);

        var result =
            resolver.Resolve(
                current,
                [availableUntil],
                CreateContext(
                    ("step-a", StepExecutionStatus.Completed)));

        AssertDoesNotContainStep(result, "step-c");
    }

    [Fact]
    public void Resolve_WhenAvailableUntilIsCurrentCandidate_DoesNotReturnCandidate()
    {
        var currentRegistration =
            CreateRegistration<TestStepA>(
                "step-a");

        var availableUntilRegistration =
            CreateRegistration<TestStepB>(
                "step-b",
                availableUntil:
                [
                    currentRegistration
                ]);

        var current =
            CreateCandidate(
                "step-a",
                currentRegistration);

        var availableUntil =
            CreateCandidate(
                "step-b",
                availableUntilRegistration);

        var resolver = CreateSut();

        var result =
            resolver.Resolve(
                current,
                [availableUntil],
                CreateContext());

        AssertDoesNotContainStep(result, "step-b");
    }

    [Fact]
    public void Resolve_WhenMultipleRulesAreSatisfied_ReturnsCandidate()
    {
        var dependencyRegistration =
            CreateRegistration<TestStepA>(
                "step-a");

        var availableAfterRegistration =
            CreateRegistration<TestStepB>(
                "step-b");

        var currentRegistration =
            CreateRegistration<TestStepC>(
                "step-c");

        var availableUntilRegistration =
            CreateRegistration<TestStepD>(
                "step-d");

        var candidateRegistration =
            CreateRegistration<TestStepE>(
                "step-e",
                dependencies:
                [
                    dependencyRegistration
                ],
                availableAfter:
                [
                    availableAfterRegistration
                ],
                availableUntil:
                [
                    availableUntilRegistration
                ]);

        var current =
            CreateCandidate(
                "step-c",
                currentRegistration);

        var candidate =
            CreateCandidate(
                "step-e",
                candidateRegistration);

        var resolver = CreateSut(dependencyRegistration, availableAfterRegistration, candidateRegistration);

        var result =
            resolver.Resolve(
                current,
                [candidate],
                CreateContext(
                    ("step-a", StepExecutionStatus.Completed),
                    ("step-b", StepExecutionStatus.Completed)));

        AssertContainsStep(result, "step-e");
    }

    [Fact]
    public void Resolve_WhenAnyRuleIsNotSatisfied_DoesNotReturnCandidate()
    {
        var dependencyRegistration =
            CreateRegistration<TestStepA>(
                "step-a");

        var availableAfterRegistration =
            CreateRegistration<TestStepB>(
                "step-b");

        var currentRegistration =
            CreateRegistration<TestStepC>(
                "step-c");

        var candidateRegistration =
            CreateRegistration<TestStepD>(
                "step-d",
                dependencies:
                [
                    dependencyRegistration
                ],
                availableAfter:
                [
                    availableAfterRegistration
                ]);

        var current =
            CreateCandidate(
                "step-c",
                currentRegistration);

        var candidate =
            CreateCandidate(
                "step-d",
                candidateRegistration);

        var resolver = CreateSut(dependencyRegistration);

        var result =
            resolver.Resolve(
                current,
                [candidate],
                CreateContext(
                    ("step-a", StepExecutionStatus.Completed)));

        AssertDoesNotContainStep(result, "step-d");
    }

    [Fact]
    public void Resolve_WhenDuplicateStepNamesExist_ReturnsDistinctNames()
    {
        var currentRegistration =
            CreateRegistration<TestStepA>(
                "step-a");

        var registration1 =
            CreateRegistration<TestStepB>(
                "step-b");

        var registration2 =
            CreateRegistration<TestStepC>(
                "STEP-B");

        var current =
            CreateCandidate(
                "step-a",
                currentRegistration);

        var candidate1 =
            CreateCandidate(
                "step-b",
                registration1);

        var candidate2 =
            CreateCandidate(
                "STEP-B",
                registration2);

        var resolver = CreateSut(currentRegistration, registration1, registration2);

        var result =
            resolver.Resolve(
                current,
                [candidate1, candidate2],
                CreateContext());

        Assert.Single(result);
        AssertContainsStep(result, "step-b");
    }

    [Fact]
    public void Resolve_WhenRepeatableStepPreviouslyCompleted_ReturnsStep()
    {
        var registration =
            CreateRegistration<TestStepA>(
                "step-a",
                repeatable: true);

        var candidate =
            CreateCandidate(
                "step-a",
                registration);

        var resolver = CreateSut(registration);

        var result =
            resolver.Resolve(
                candidate,
                [],
                CreateContext(
                    ("step-a", StepExecutionStatus.Completed)));

        AssertContainsStep(result, "step-a");
    }

    [Fact]
    public void Resolve_WhenRepeatableStepPreviouslyCompleted_StillRespectsAvailableUntil()
    {
        var closedRegistration =
            CreateRegistration<TestStepA>(
                "step-a");

        var repeatableRegistration =
            CreateRegistration<TestStepB>(
                "step-b",
                availableUntil:
                [
                    closedRegistration
                ],
                repeatable: true);

        var candidate =
            CreateCandidate(
                "step-b",
                repeatableRegistration);

        var resolver = CreateSut(closedRegistration, repeatableRegistration);

        var result =
            resolver.Resolve(
                candidate,
                [],
                CreateContext(
                    ("step-a", StepExecutionStatus.Completed),
                    ("step-b", StepExecutionStatus.Completed)));

        AssertDoesNotContainStep(result, "step-b");
    }

    [Fact]
    public void Resolve_ReturnsStepNames()
    {
        var currentRegistration =
            CreateRegistration<TestStepA>(
                "step-a");

        var nextRegistration =
            CreateRegistration<TestStepB>(
                "step-b");

        var current =
            CreateCandidate(
                "step-a",
                currentRegistration);

        var resolver = CreateSut(nextRegistration);

        var result =
            resolver.Resolve(
                current,
                [],
                CreateContext());

        AssertContainsStep(result, "step-b");
    }

    private static StepCandidate CreateCandidate(
        string stepName,
        ProcessStepRegistration? registration)
    {
        return new StepCandidate
        {
            StepName = stepName,
            Registration = registration,
            Step = new object()
        };
    }

    private ProcessStepRegistration CreateRegistration<TStep>(
        string name,
        IReadOnlyCollection<ProcessStepRegistration>? dependencies = null,
        IReadOnlyCollection<ProcessStepRegistration>? availableAfter = null,
        IReadOnlyCollection<ProcessStepRegistration>? availableUntil = null,
        bool repeatable = false)
    {
        var registration = new ProcessStepRegistration(typeof(TStep), typeof(TestStepResponse), typeof(TestStepHandler));
        _steps.Add(registration, new StepDefinition
        {
            Id = name,
            Availability = new StepAvailabilityDefinition
            {
                DependsOn = (dependencies ?? []).Select(x => _steps[x].Id).ToArray(),
                AvailableAfter = (availableAfter ?? []).Select(x => _steps[x].Id).ToArray(),
                AvailableUntil = (availableUntil ?? []).Select(x => _steps[x].Id).ToArray()
            },
            Behavior = new StepBehaviorDefinition
            {
                Purpose = typeof(IInformationStep).IsAssignableFrom(typeof(TStep)) ? "information" : "operation",
                Repeatable = repeatable
            }
        });
        return registration;
    }

    private static ProcessContext CreateContext(
        params (string StepName, StepExecutionStatus Status)[] steps)
    {
        return new ProcessContext
        {
            ProcessId = Guid.NewGuid(),
            ProcessorName = "test-processor",
            Steps =
                steps
                    .Select(x =>
                        new StepContext
                        {
                            StepName = x.StepName,
                            Status = x.Status
                        })
                    .ToArray()
        };
    }

    private StepAvailabilityResolver CreateSut(
        params ProcessStepRegistration[] registrations)
    {
        var steps = registrations.Select(x => _steps[x]).ToArray();
        var definitions = new Mock<IProcessV1Definitions>();
        definitions.Setup(x => x.Process()).Returns(new ProcessDefinition { Id = "test-processor", Steps = steps });
        definitions.Setup(x => x.Find(It.IsAny<string>()))
            .Returns((string id) => steps.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase)));
        return new StepAvailabilityResolver(definitions.Object);
    }

    /// <summary>
    /// Checks that the result contains the given step name.
    /// </summary>
    private static void AssertContainsStep(
        IReadOnlyCollection<string> result,
        string stepName)
    {
        Assert.Contains(
            result,
            x => string.Equals(x, stepName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Checks that the result does not contain the given step name.
    /// </summary>
    private static void AssertDoesNotContainStep(
        IReadOnlyCollection<string> result,
        string stepName)
    {
        Assert.DoesNotContain(
            result,
            x => string.Equals(x, stepName, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class TestStepA
    {
    }

    private sealed class TestStepB
    {
    }

    private sealed class TestStepC
    {
    }

    private sealed class TestStepD
    {
    }

    private sealed class TestStepE
    {
    }

    private sealed class TestInformationStep : IInformationStep
    {
        public required string InformationRequestId { get; init; }
        public string ExchangeId { get; init; } = string.Empty;

        public IReadOnlyList<InformationResponseItem> Items { get; init; } = [];
    }

    private sealed class TestStepResponse
    {
    }

    private sealed class TestStepHandler
    {
    }
}
