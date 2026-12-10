using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Process.Grpc.UnitTests;

public sealed class ProcessGrpcRegistryBindingContributorTests : SutFixture
{
    private static ProcessGrpcRegistryBindingContributor CreateSut() => new();

    [Fact]
    public void Bind_AddsExecuteAndStateMethodsWithoutChangingProcessRules()
    {
        var original = new BindingDefinition
        {
            Transport = "http",
            Operation = "execute",
            Http = new HttpBindingDefinition { Method = "POST", Path = "/processes/execute" },
        };
        var step = new StepDefinition
        {
            Id = "Approve",
            Availability = new StepAvailabilityDefinition { DependsOn = ["Start"] },
            Behavior = new StepBehaviorDefinition { Purpose = "operation" },
            Bindings = [original],
        };
        var process = new ProcessDefinition { Id = "orders", Steps = [step], Bindings = [original] };

        var published = CreateSut().Bind(process);

        Assert.Same(original, published.Bindings[0]);
        var execute = Assert.Single(published.Bindings, binding => binding.Transport == "grpc" && binding.Operation == "execute");
        Assert.Equal(("execute", "kaleido.process.v1.KaleidoProcess", "Execute"),
            (execute.Operation, execute.Grpc?.Service, execute.Grpc?.Method));
        var state = Assert.Single(published.Bindings, binding => binding.Operation == "state");
        Assert.Equal(("grpc", "kaleido.process.v1.KaleidoProcess", "GetState"),
            (state.Transport, state.Grpc?.Service, state.Grpc?.Method));
        Assert.Equal(["Start"], Assert.Single(published.Steps).Availability.DependsOn);
        var stepBinding = Assert.Single(Assert.Single(published.Steps).Bindings, binding => binding.Transport == "grpc");
        Assert.Equal((execute.Operation, execute.Grpc), (stepBinding.Operation, stepBinding.Grpc));
        Assert.Same(original, published.Steps[0].Bindings[0]);
        Assert.Single(process.Bindings);
        Assert.Single(step.Bindings);
    }
}
