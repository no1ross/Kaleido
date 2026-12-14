using Kaleido.Contracts.Registry.V1;
using Kaleido.Registry;
using Kaleido.Transport.AspNet.Authorization;
using Kaleido.Process.Registry;
using Microsoft.Extensions.Logging;

namespace Kaleido.Process.Hosting.UnitTests;

// #524: a caller is never described a step they may not run.
public sealed class ProcessContinuationFilterTests : Kaleido.UnitTests.SutFixture
{
    private static readonly Guid ProcessId = Guid.Parse("6b1f0a3c-2d4e-4f58-9a7b-0c1d2e3f4a5b");
    private static readonly AuthorizationMetadata Clerks = new(null, ["clerk"]);
    private static readonly AuthorizationMetadata Admins = new(null, ["admin"]);

    private readonly Mock<IProcessV1Definitions> definitions = new();
    private readonly Dictionary<string, StepDefinition> steps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Mock<IKaleidoAuthorizer> authorizer = new();
    private readonly Mock<ILogger<ProcessContinuationFilter>> logger = new();

    public ProcessContinuationFilterTests()
    {
        definitions.Setup(x => x.Find(It.IsAny<string>()))
            .Returns((string name) => steps.GetValueOrDefault(name));
        // The caller is a clerk.
        authorizer.Setup(x => x.IsEnforced).Returns(true);
        authorizer.Setup(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((AuthorizationMetadata? authorization, CancellationToken _) => authorization?.Roles.SequenceEqual(Clerks.Roles) == true);
        authorizer.Setup(x => x.FilterAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<Func<string, AuthorizationMetadata?>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IEnumerable<string> items, Func<string, AuthorizationMetadata?> rule, CancellationToken _) =>
                (IReadOnlyList<string>)items.Where(name => rule(name)?.Roles.SequenceEqual(Clerks.Roles) == true).ToArray());
        logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
    }

    private ProcessContinuationFilter CreateSut() => new(definitions.Object,
        new KaleidoServiceOptions { ServiceName = "test-processor" }, authorizer.Object, logger.Object);

    private string Step(string name, AuthorizationMetadata rule)
    {
        steps[name] = new StepDefinition
        {
            Id = name,
            Behavior = new StepBehaviorDefinition { Purpose = "operation" },
            Availability = new StepAvailabilityDefinition(),
            Access = new AccessDefinition
            {
                Mode = "restricted",
                Requirements = [new AccessRequirement { Type = "role", Match = "any", Values = rule.Roles }],
            },
        };
        return name;
    }

    private string Required(string name, AuthorizationMetadata rule) => Step(name, rule);

    private string[] Warnings() =>
        [.. logger.Invocations
            .Where(x => x.Method.Name == nameof(ILogger.Log) && (LogLevel)x.Arguments[0] == LogLevel.Warning)
            .Select(x => x.Arguments[2]?.ToString() ?? string.Empty)];

    [Fact]
    public async Task ARequiredStepTheCallerMayRun_IsKept_WithoutANotice()
    {
        var required = Required("Review", Clerks);

        var continuation = await CreateSut().FilterAsync(ProcessId, required, [], null, TestContext.Current.CancellationToken);

        Assert.Same(required, continuation.RequiredStep);
        Assert.Null(continuation.Notice);
        Assert.Empty(Warnings());
    }

    // The required step is left out and not named; the notice says only that the caller may not go on.
    [Fact]
    public async Task ARequiredStepTheCallerMayNotRun_IsLeftOut_WithTheNotice_AndAWarningNamingIt()
    {
        var continuation = await CreateSut().FilterAsync(ProcessId, Required("Approve", Admins), [], null, TestContext.Current.CancellationToken);

        Assert.Null(continuation.RequiredStep);
        Assert.Equal(ProcessorErrorCodes.NotPermitted, continuation.Notice?.Code);
        Assert.DoesNotContain("Approve", continuation.Notice?.Message, StringComparison.Ordinal);
        Assert.Contains(Warnings(), x => x.Contains("Approve", StringComparison.Ordinal) && x.Contains(ProcessId.ToString(), StringComparison.Ordinal));
    }

    // Some available steps the caller may run: only those are listed, and nothing is wrong.
    [Fact]
    public async Task AvailableStepsTheCallerMayNotRun_AreLeftOut_WithoutANotice_WhileOthersRemain()
    {
        var continuation = await CreateSut().FilterAsync(ProcessId, null, [Step("Note", Clerks), Step("Approve", Admins)], null, TestContext.Current.CancellationToken);

        Assert.Equal(["Note"], continuation.AvailableSteps);
        Assert.Null(continuation.Notice);
        Assert.Empty(Warnings());
    }

    [Fact]
    public async Task NoAvailableStepTheCallerMayRun_LeavesAnEmptyList_WithTheNotice_AndAWarningNamingThem()
    {
        var continuation = await CreateSut().FilterAsync(ProcessId, null, [Step("Approve", Admins), Step("Reject", Admins)], null, TestContext.Current.CancellationToken);

        Assert.Empty(continuation.AvailableSteps);
        Assert.Equal(ProcessContinuationFilter.NotPermitted, continuation.Notice);
        Assert.Contains(Warnings(), x => x.Contains("Approve, Reject", StringComparison.Ordinal));
    }

    // Nothing to continue with (a hand-off, an ended process): nothing to tell.
    [Fact]
    public async Task NothingToContinueWith_HasNoNotice()
    {
        var continuation = await CreateSut().FilterAsync(ProcessId, null, [], null, TestContext.Current.CancellationToken);

        Assert.Null(continuation.RequiredStep);
        Assert.Empty(continuation.AvailableSteps);
        Assert.Null(continuation.Notice);
    }

    [Fact]
    public async Task FilterStepsAsync_HidesNeverRunDeniedAndExpiredStepsButKeepsAttemptedHistory()
    {
        Step("Admin", Admins);
        Step("Clerk", Clerks);
        Step("Cutoff", Clerks);
        Step("Expired", Clerks);
        steps["Expired"] = steps["Expired"] with
        {
            Availability = new StepAvailabilityDefinition { AvailableUntil = ["Cutoff"] },
        };
        definitions.Setup(x => x.Process()).Returns(new ProcessDefinition { Id = "test-processor", Steps = [.. steps.Values] });
        var now = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        IReadOnlyCollection<ProcessStateStep> history =
        [
            new ProcessStateStep { StepName = "Admin", Status = StepExecutionStatus.Pending },
            new ProcessStateStep { StepName = "Clerk", Status = StepExecutionStatus.Pending },
            new ProcessStateStep { StepName = "Expired", Status = StepExecutionStatus.Pending },
            new ProcessStateStep { StepName = "Cutoff", Status = StepExecutionStatus.Completed, FirstExecuted = now },
            new ProcessStateStep { StepName = "FormerAdmin", Status = StepExecutionStatus.ValidationFailed, FirstExecuted = now },
        ];

        var visible = await CreateSut().FilterStepsAsync(history, TestContext.Current.CancellationToken);

        Assert.Equal(["Clerk", "Cutoff", "FormerAdmin"], visible.Select(step => step.StepName));
        Assert.Equal(5, history.Count);
    }

    [Fact]
    public async Task FilterStepsAsync_ClosesNeverRunStepAfterCutoffEvenWithoutAuthorizationEnforcement()
    {
        authorizer.Setup(x => x.IsEnforced).Returns(false);
        Step("Cutoff", Clerks);
        Step("Expired", Admins);
        steps["Expired"] = steps["Expired"] with
        {
            Availability = new StepAvailabilityDefinition { AvailableUntil = ["Cutoff"] },
        };
        definitions.Setup(x => x.Process()).Returns(new ProcessDefinition { Id = "test-processor", Steps = [.. steps.Values] });
        IReadOnlyCollection<ProcessStateStep> history =
        [
            new ProcessStateStep { StepName = "Cutoff", Status = StepExecutionStatus.Completed, FirstExecuted = DateTimeOffset.UnixEpoch },
            new ProcessStateStep { StepName = "Expired", Status = StepExecutionStatus.Pending },
        ];

        var visible = await CreateSut().FilterStepsAsync(history, TestContext.Current.CancellationToken);

        Assert.Equal(["Cutoff"], visible.Select(step => step.StepName));
        authorizer.Verify(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task WhenAuthorizationIsNotEnforced_EverythingIsKept()
    {
        authorizer.Setup(x => x.IsEnforced).Returns(false);
        var required = Required("Approve", Admins);
        IReadOnlyCollection<string> available = [Step("Reject", Admins)];

        var continuation = await CreateSut().FilterAsync(ProcessId, required, available, null, TestContext.Current.CancellationToken);

        Assert.Same(required, continuation.RequiredStep);
        Assert.Same(available, continuation.AvailableSteps);
        Assert.Null(continuation.Notice);
    }

    [Fact]
    public async Task HandOffToAnotherService_UsesTheTargetsAlreadyFilteredStepNames()
    {
        var continuation = await CreateSut().FilterAsync(ProcessId, "ExternalStep", ["ExternalStep"], "target", TestContext.Current.CancellationToken);

        Assert.Equal("ExternalStep", continuation.RequiredStep);
        Assert.Equal(["ExternalStep"], continuation.AvailableSteps);
        authorizer.Verify(x => x.CanAccessAsync(It.IsAny<AuthorizationMetadata?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnUnknownNextStep_IsAFrameworkError(bool required)
    {
        var step = "Ghost-Step";
        var exception = await Assert.ThrowsAsync<KaleidoFrameworkException>(() => CreateSut().FilterAsync(
            ProcessId, required ? step : null, required ? [] : [step], null, TestContext.Current.CancellationToken));

        Assert.Equal(FrameworkErrorCodes.MissingRegistration, exception.Code);
        Assert.Contains(step, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FilterAsync_WithoutTheAvailableSteps_Throws()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => CreateSut().FilterAsync(ProcessId, null, null!, null, TestContext.Current.CancellationToken));
    }
}
