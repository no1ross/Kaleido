using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Process.Http.UnitTests;

public sealed class ProcessHttpRegistryBindingContributorTests : Kaleido.UnitTests.SutFixture
{
    private static ProcessHttpRegistryBindingContributor CreateSut() => new();

    [Fact]
    public void Bind_AddsOnlyHttpOperationsToThePublishedProcessAndSteps()
    {
        var input = new ValueDefinition
        {
            Id = "memberId",
            Presence = new PresenceDefinition { Required = true, Nullable = false },
            Schema = new ValueSchema { Type = "string" },
        };
        var step = new StepDefinition
        {
            Id = "Approve",
            Availability = new StepAvailabilityDefinition(),
            Behavior = new StepBehaviorDefinition { Purpose = "operation" },
            Inputs = [input],
        };
        var published = new ProcessDefinition
        {
            Id = "orders",
            Description = "Order fulfillment",
            InitialSteps = ["Approve"],
            Steps = [step],
        };

        var result = CreateSut().Bind(published);

        Assert.Equal("Order fulfillment", result.Description);
        Assert.Equal(["execute", "state"], result.Bindings.Select(x => x.Operation));
        Assert.Equal(["POST", "GET"], result.Bindings.Select(x => x.Http?.Method));
        Assert.Equal(["/processes/execute", "/processes/{processId}"], result.Bindings.Select(x => x.Http?.Path));
        Assert.Equal(["Approve"], result.InitialSteps);
        var bound = Assert.Single(Assert.Single(result.Steps).Bindings);
        Assert.Equal(("http", "execute", "POST", "/processes/steps/approve"),
            (bound.Transport, bound.Operation, bound.Http?.Method, bound.Http?.Path));
        Assert.Same(input, Assert.Single(result.Steps).Inputs.Single());
        Assert.Empty(published.Bindings);
        Assert.Empty(step.Bindings);
    }

    [Fact]
    public void Bind_PreservesOtherTransportBindingsWithoutChangingRules()
    {
        var other = new BindingDefinition { Transport = "grpc", Operation = "query" };
        var step = new StepDefinition
        {
            Id = "Review",
            Availability = new StepAvailabilityDefinition { DependsOn = ["Approve"] },
            Behavior = new StepBehaviorDefinition { Purpose = "operation", Repeatable = true },
            Bindings = [other],
        };
        var source = new ProcessDefinition { Id = "orders", Steps = [step], Bindings = [other] };

        var bound = CreateSut().Bind(source);

        Assert.Same(other, bound.Bindings[0]);
        Assert.Same(other, Assert.Single(bound.Steps).Bindings[0]);
        Assert.Equal(["Approve"], Assert.Single(bound.Steps).Availability.DependsOn);
        Assert.True(Assert.Single(bound.Steps).Behavior.Repeatable);
        Assert.Empty(step.Availability.AvailableAfter);
    }
}
