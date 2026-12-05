using Kaleido.UnitTests;

namespace Kaleido.Process.Registry.UnitTests;

public sealed class ProcessStepDefinitionTests
    : SutFixture
{
    private sealed record StepA : IProcessStep;

    private sealed record StepB : IProcessStep;

    private static ProcessStepDefinition CreateSut(Type? stepType = null) =>
        new()
        {
            StepType = stepType ?? typeof(StepA),
            HandlerType = typeof(object),
        };

    // Relationships are collected as types while steps are discovered, resolved to definitions later.
    [Fact]
    public void TheRelationshipTypes_AreCollectedInOrder_EachInItsOwnList()
    {
        var sut = CreateSut();

        sut.AddDependencyType(typeof(StepA));
        sut.AddDependencyType(typeof(StepB));
        sut.AddAvailableAfterType(typeof(StepB));
        sut.AddAvailableUntilType(typeof(StepA));

        Assert.Equal([typeof(StepA), typeof(StepB)], sut.DependencyTypes);
        Assert.Equal([typeof(StepB)], sut.AvailableAfterTypes);
        Assert.Equal([typeof(StepA)], sut.AvailableUntilTypes);
    }

    [Fact]
    public void TheResolvedRelationships_AreCollected_EachInItsOwnList()
    {
        var sut = CreateSut();
        var other = CreateSut(typeof(StepB));

        sut.AddDependency(other);
        sut.AddAvailableAfter(other);
        sut.AddAvailableUntil(sut);

        Assert.Equal([other], sut.Dependencies);
        Assert.Equal([other], sut.AvailableAfter);
        Assert.Equal([sut], sut.AvailableUntil);
    }

    [Fact]
    public void MultipleAvailabilityRules_RetainTheirTargetsAndOrder()
    {
        var sut = CreateSut();
        var other = CreateSut(typeof(StepB));

        sut.AddAvailableAfterType(typeof(StepA));
        sut.AddAvailableAfterType(typeof(StepB));
        sut.AddAvailableUntilType(typeof(StepB));
        sut.AddAvailableUntilType(typeof(StepA));
        sut.AddAvailableAfter(sut);
        sut.AddAvailableAfter(other);
        sut.AddAvailableUntil(other);
        sut.AddAvailableUntil(sut);

        Assert.Equal([typeof(StepA), typeof(StepB)], sut.AvailableAfterTypes);
        Assert.Equal([typeof(StepB), typeof(StepA)], sut.AvailableUntilTypes);
        Assert.Equal([sut, other], sut.AvailableAfter);
        Assert.Equal([other, sut], sut.AvailableUntil);
    }

    [Fact]
    public void ANewDefinition_HasNoRelationships()
    {
        var sut = CreateSut();

        Assert.Empty(sut.DependencyTypes);
        Assert.Empty(sut.AvailableAfterTypes);
        Assert.Empty(sut.AvailableUntilTypes);
        Assert.Empty(sut.Dependencies);
        Assert.Empty(sut.AvailableAfter);
        Assert.Empty(sut.AvailableUntil);
    }
}
