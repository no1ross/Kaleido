using System.ComponentModel.DataAnnotations;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;
using Kaleido.Process.Registry;
using Kaleido.Registry;
using Kaleido.UnitTests;

namespace Kaleido.Process.Planning.UnitTests;

public sealed class StepCandidateValidatorTests : SutFixture
{
    private readonly Mock<IProcessV1Definitions> _definitions = new();
    private readonly Mock<IRegistryV1ValueEvaluator> _evaluator = new();

    private StepCandidateValidator Sut => CreateSut();

    private StepCandidateValidator CreateSut() => new(_definitions.Object, _evaluator.Object);

    [Fact]
    public void Validate_WhenCandidatesAreNull_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => Sut.Validate(null!));
    }

    [Fact]
    public void Validate_WhenEmpty_DoesNotConsultDefinitionsOrEvaluator()
    {
        Sut.Validate([]);

        _definitions.VerifyNoOtherCalls();
        _evaluator.VerifyNoOtherCalls();
    }

    [Fact]
    public void Validate_WhenCandidateAlreadyInvalid_SkipsEvenWithoutHydratedStepOrRegistration()
    {
        var candidate = StepCandidate.Invalid("test-step", ProcessorErrorCodes.InvalidRequest, "Already invalid.");

        Sut.Validate([candidate]);

        Assert.Equal(StepCandidateStatus.Invalid, candidate.Status);
        Assert.Equal(ProcessorErrorCodes.InvalidRequest, Assert.Single(candidate.Messages).Code);
        _definitions.VerifyNoOtherCalls();
        _evaluator.VerifyNoOtherCalls();
    }

    [Fact]
    public void Validate_WhenCandidateHasNoHydratedStep_ThrowsBeforeLookingUpDefinition()
    {
        var candidate = new StepCandidate { StepName = "test-step", Status = StepCandidateStatus.Built };

        var exception = Assert.Throws<KaleidoFrameworkException>(() => Sut.Validate([candidate]));

        Assert.Equal(FrameworkErrorCodes.MissingRegistration, exception.Code);
        Assert.Equal("Candidate 'test-step' does not contain a hydrated step.", exception.Message);
        _definitions.VerifyNoOtherCalls();
        _evaluator.VerifyNoOtherCalls();
    }

    [Fact]
    public void Validate_WhenCandidateHasNoRegistration_ThrowsBeforeLookingUpDefinition()
    {
        var candidate = new StepCandidate { StepName = "test-step", Status = StepCandidateStatus.Built, Step = new PlainStep() };

        var exception = Assert.Throws<KaleidoFrameworkException>(() => Sut.Validate([candidate]));

        Assert.Equal(FrameworkErrorCodes.MissingRegistration, exception.Code);
        Assert.Equal("Candidate 'test-step' has no registered CLR step type.", exception.Message);
        _definitions.VerifyNoOtherCalls();
        _evaluator.VerifyNoOtherCalls();
    }

    [Fact]
    public void Validate_WhenPublishedInputsAreEmpty_DoesNotInspectClrAnnotationsOrObjectRules()
    {
        var step = new AnnotatedStep();
        var candidate = CreateCandidate(step);
        _definitions.Setup(x => x.Step(typeof(AnnotatedStep))).Returns(Definition());

        Sut.Validate([candidate]);

        Assert.Equal(StepCandidateStatus.Built, candidate.Status);
        Assert.False(candidate.HasErrors);
        Assert.Empty(candidate.Messages);
        _evaluator.VerifyNoOtherCalls();
    }

    [Fact]
    public void Validate_WhenClrAttributesRejectButV1Accepts_DoesNotRunAnnotationsOrObjectValidation()
    {
        var step = new AnnotatedStep { Name = null, Quantity = 0 };
        var input = Input("name", required: false, nullable: true);
        var candidate = CreateCandidate(step);
        Register(input, nameof(AnnotatedStep.Name));
        _evaluator.Setup(x => x.Validate(input, null, true, _definitions.Object)).Returns([]);

        Sut.Validate([candidate]);

        Assert.Equal(StepCandidateStatus.Built, candidate.Status);
        Assert.Empty(candidate.Messages);
        _evaluator.Verify(x => x.Validate(input, null, true, _definitions.Object), Times.Once);
    }

    [Fact]
    public void Validate_WhenClrHasNoAttributesButV1Rejects_UsesPublishedViolation()
    {
        var step = new PlainStep { Name = "long name" };
        var input = Input("name", required: false, nullable: false, maxLength: 3);
        var candidate = CreateCandidate(step);
        Register(input, nameof(PlainStep.Name), typeof(PlainStep));
        _evaluator.Setup(x => x.Validate(input, step.Name, true, _definitions.Object))
            .Returns([new RegistryV1ValueViolation("name", RegistryV1ViolationKind.Length)]);

        Sut.Validate([candidate]);

        Assert.Equal(StepCandidateStatus.Invalid, candidate.Status);
        Assert.True(candidate.HasErrors);
        Assert.Equal(ProcessorErrorCodes.InvalidLength, Assert.Single(candidate.Messages).Code);
    }

    [Fact]
    public void Validate_PassesSamePublishedDefinitionValueAndReaderToEvaluator()
    {
        var step = new PlainStep { Name = "actual" };
        var input = Input("published-name", required: true, nullable: false);
        var candidate = CreateCandidate(step);
        Register(input, nameof(PlainStep.Name), typeof(PlainStep));
        _evaluator.Setup(x => x.Validate(input, step.Name, true, _definitions.Object)).Returns([]);

        Sut.Validate([candidate]);

        _definitions.Verify(x => x.Step(typeof(PlainStep)), Times.Once);
        _definitions.Verify(x => x.Input(typeof(PlainStep), "published-name"), Times.Once);
        _evaluator.Verify(x => x.Validate(input, step.Name, true, _definitions.Object), Times.Once);
        Assert.Equal(StepCandidateStatus.Built, candidate.Status);
        Assert.Empty(candidate.Messages);
        _evaluator.VerifyNoOtherCalls();
    }

    [Fact]
    public void Validate_UsesRegistrationTypeRatherThanHydratedRuntimeTypeOrCandidateName()
    {
        var step = new DerivedStep { Name = "actual" };
        var input = Input("published-name", required: true, nullable: false);
        var candidate = CreateCandidate(step, typeof(PlainStep));
        Register(input, nameof(PlainStep.Name), typeof(PlainStep));
        _evaluator.Setup(x => x.Validate(input, step.Name, true, _definitions.Object)).Returns([]);

        Sut.Validate([candidate]);

        _definitions.Verify(x => x.Step(typeof(PlainStep)), Times.Once);
        _definitions.Verify(x => x.Input(typeof(PlainStep), "published-name"), Times.Once);
        _definitions.VerifyNoOtherCalls();
        Assert.Equal(StepCandidateStatus.Built, candidate.Status);
    }

    [Theory]
    [InlineData((int)RegistryV1ViolationKind.Required, true, ProcessorErrorCodes.Required)]
    [InlineData((int)RegistryV1ViolationKind.Required, false, ProcessorErrorCodes.Required)]
    [InlineData((int)RegistryV1ViolationKind.Null, true, ProcessorErrorCodes.Required)]
    [InlineData((int)RegistryV1ViolationKind.Null, false, ProcessorErrorCodes.ValidationFailed)]
    [InlineData((int)RegistryV1ViolationKind.Length, false, ProcessorErrorCodes.InvalidLength)]
    [InlineData((int)RegistryV1ViolationKind.Count, false, ProcessorErrorCodes.InvalidLength)]
    [InlineData((int)RegistryV1ViolationKind.Range, false, ProcessorErrorCodes.OutOfRange)]
    [InlineData((int)RegistryV1ViolationKind.Type, false, ProcessorErrorCodes.InvalidFormat)]
    [InlineData((int)RegistryV1ViolationKind.Choice, false, ProcessorErrorCodes.ValidationFailed)]
    public void Validate_MapsV1ViolationKindsToStableProcessorCodes(
        int violationKind, bool required, string code)
    {
        var kind = (RegistryV1ViolationKind)violationKind;
        var step = new PlainStep { Name = "value" };
        var input = Input("published-name", required, nullable: false);
        var candidate = CreateCandidate(step);
        Register(input, nameof(PlainStep.Name), typeof(PlainStep));
        _evaluator.Setup(x => x.Validate(input, step.Name, true, _definitions.Object))
            .Returns([new RegistryV1ValueViolation("published-name", kind)]);

        Sut.Validate([candidate]);

        Assert.Equal(StepCandidateStatus.Invalid, candidate.Status);
        Assert.True(candidate.HasErrors);
        var message = Assert.Single(candidate.Messages);
        Assert.Equal(code, message.Code);
        Assert.Equal($"Step input 'published-name' is not valid ({kind}).", message.Message);
    }

    [Fact]
    public void Validate_WhenMultipleViolationsShareAValue_AddsOneMessagePerViolationEvenWithSamePath()
    {
        var step = new PlainStep { Name = "x" };
        var input = Input("name", required: true, nullable: false);
        var candidate = CreateCandidate(step);
        Register(input, nameof(PlainStep.Name), typeof(PlainStep));
        _evaluator.Setup(x => x.Validate(input, step.Name, true, _definitions.Object)).Returns(
        [
            new RegistryV1ValueViolation("name", RegistryV1ViolationKind.Type),
            new RegistryV1ValueViolation("name", RegistryV1ViolationKind.Length),
            new RegistryV1ValueViolation("name", RegistryV1ViolationKind.Choice)
        ]);

        Sut.Validate([candidate]);

        Assert.Equal(StepCandidateStatus.Invalid, candidate.Status);
        Assert.Equal(
            [ProcessorErrorCodes.InvalidFormat, ProcessorErrorCodes.InvalidLength, ProcessorErrorCodes.ValidationFailed],
            candidate.Messages.Select(x => x.Code));
    }

    [Fact]
    public void Validate_WhenSeveralPublishedInputsExist_UsesEachInputAndItsBoundClrProperty()
    {
        var step = new PlainStep { Name = "Alice", Quantity = 0 };
        var name = Input("name", required: true, nullable: false);
        var quantity = Input("quantity", required: false, nullable: false);
        var candidate = CreateCandidate(step);
        _definitions.Setup(x => x.Step(typeof(PlainStep))).Returns(Definition(name, quantity));
        _definitions.Setup(x => x.Input(typeof(PlainStep), name.Id)).Returns(typeof(PlainStep).GetProperty(nameof(PlainStep.Name)) ?? throw new InvalidOperationException());
        _definitions.Setup(x => x.Input(typeof(PlainStep), quantity.Id)).Returns(typeof(PlainStep).GetProperty(nameof(PlainStep.Quantity)) ?? throw new InvalidOperationException());
        _evaluator.Setup(x => x.Validate(name, step.Name, true, _definitions.Object)).Returns([]);
        _evaluator.Setup(x => x.Validate(quantity, step.Quantity, true, _definitions.Object))
            .Returns([new RegistryV1ValueViolation("quantity", RegistryV1ViolationKind.Range)]);

        Sut.Validate([candidate]);

        Assert.Equal(ProcessorErrorCodes.OutOfRange, Assert.Single(candidate.Messages).Code);
        _evaluator.Verify(x => x.Validate(name, step.Name, true, _definitions.Object), Times.Once);
        _evaluator.Verify(x => x.Validate(quantity, step.Quantity, true, _definitions.Object), Times.Once);
    }

    [Fact]
    public void Validate_WhenOneCandidateFails_StillValidatesTheRemainingCandidates()
    {
        var input = Input("name", required: true, nullable: false);
        var first = CreateCandidate(new PlainStep { Name = "bad" });
        var second = CreateCandidate(new PlainStep { Name = "good" });
        Register(input, nameof(PlainStep.Name), typeof(PlainStep));
        _evaluator.Setup(x => x.Validate(input, "bad", true, _definitions.Object))
            .Returns([new RegistryV1ValueViolation("name", RegistryV1ViolationKind.Required)]);
        _evaluator.Setup(x => x.Validate(input, "good", true, _definitions.Object)).Returns([]);

        Sut.Validate([first, second]);

        Assert.Equal(StepCandidateStatus.Invalid, first.Status);
        Assert.Equal(ProcessorErrorCodes.Required, Assert.Single(first.Messages).Code);
        Assert.Equal(StepCandidateStatus.Built, second.Status);
        Assert.Empty(second.Messages);
        _evaluator.Verify(x => x.Validate(input, "good", true, _definitions.Object), Times.Once);
    }

    private void Register(ValueDefinition input, string property, Type? stepType = null)
    {
        var type = stepType ?? typeof(AnnotatedStep);
        _definitions.Setup(x => x.Step(type)).Returns(Definition(input));
        _definitions.Setup(x => x.Input(type, input.Id)).Returns(type.GetProperty(property) ?? throw new InvalidOperationException());
    }

    private static StepDefinition Definition(params ValueDefinition[] inputs) => new()
    {
        Id = "published-step",
        Availability = new StepAvailabilityDefinition(),
        Behavior = new StepBehaviorDefinition { Purpose = "operation" },
        Inputs = inputs
    };

    private static ValueDefinition Input(string id, bool required, bool nullable, int? maxLength = null) => new()
    {
        Id = id,
        Presence = new PresenceDefinition { Required = required, Nullable = nullable },
        Schema = new ValueSchema { Type = "string", MaxLength = maxLength }
    };

    private static StepCandidate CreateCandidate(object step, Type? registrationType = null) => new()
    {
        StepName = "request-name",
        Status = StepCandidateStatus.Built,
        Registration = new ProcessStepRegistration(registrationType ?? step.GetType(), typeof(object), typeof(object)),
        Step = step
    };

    [ExplodingRule]
    private sealed class AnnotatedStep : IValidatableObject
    {
        [Required]
        [StringLength(2)]
        [ExplodingRule]
        public string? Name { get; init; }

        [Range(1, 100)]
        public int Quantity { get; init; }

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
            throw new InvalidOperationException("Object-level validation must not run at runtime.");
    }

    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Property)]
    private sealed class ExplodingRuleAttribute : ValidationAttribute
    {
        protected override ValidationResult? IsValid(object? value, ValidationContext validationContext) =>
            throw new InvalidOperationException("Custom attributes must not run at runtime.");
    }

    private class PlainStep
    {
        public string? Name { get; init; }

        public int Quantity { get; init; }
    }

    private sealed class DerivedStep : PlainStep
    {
    }
}
