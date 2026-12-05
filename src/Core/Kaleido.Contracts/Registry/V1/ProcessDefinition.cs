namespace Kaleido.Contracts.Registry.V1;

/// <summary>Describes the steps a service publishes for a process, without representing an executing instance.</summary>
public sealed record ProcessDefinition
{
    /// <summary>The stable process identifier within its owning service version.</summary>
    /// <remarks>Consumers use this value to identify the published processor; changing <see cref="DisplayName"/> does not rename it.</remarks>
    public required string Id { get; init; }

    /// <summary>Optional name shown to a person instead of the process identifier.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Optional description of what this process offers and when to use it.</summary>
    public string? Description { get; init; }

    /// <summary>Whether this process is designated as a starting point for a new business journey.</summary>
    /// <remarks>It identifies a published entry processor, not a mandatory workflow or a decision to start one for the caller.</remarks>
    public bool EntryPoint { get; init; }

    /// <summary>IDs of steps that may begin a new process, each defined once in <see cref="Steps"/>.</summary>
    /// <remarks>These are static possible starting steps, not the steps currently available to an existing process instance. Information-answer steps are not initial steps.</remarks>
    public IReadOnlyList<string> InitialSteps { get; init; } = [];

    /// <summary>Definitions of the steps visible in this Registry view, each under one stable ID.</summary>
    /// <remarks>Relationships and initial-step references identify members of this collection rather than repeating their descriptions. Caller filtering may omit steps the caller may not discover.</remarks>
    public IReadOnlyList<StepDefinition> Steps { get; init; } = [];

    /// <summary>Published operations that address the process as a whole rather than one step.</summary>
    /// <remarks>For example, an installed transport may expose general execution or process-state reads. An empty list does not invent a route.</remarks>
    public IReadOnlyList<BindingDefinition> Bindings { get; init; } = [];
}

/// <summary>One possible step within a published process, not an execution result or next-step choice.</summary>
public sealed record StepDefinition
{
    /// <summary>The stable identifier by which this process and its relationships refer to the step.</summary>
    public required string Id { get; init; }

    /// <summary>The optional human-facing label for the step; never its machine identifier.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Optional explanation of what the step does and when it may apply.</summary>
    public string? Description { get; init; }

    /// <summary>The step's static prerequisites and relationships to other step IDs.</summary>
    /// <remarks>They describe when a step may become available in general. The process runtime determines availability for an actual instance.</remarks>
    public required StepAvailabilityDefinition Availability { get; init; }

    /// <summary>Declared repeatability, purpose and effect/confirmation hints.</summary>
    /// <remarks>These describe the step, not its outcome on an individual invocation or a substitute for authorization.</remarks>
    public required StepBehaviorDefinition Behavior { get; init; }

    /// <summary>Optional description of the effective access requirement for this published step.</summary>
    /// <remarks>Absence is not an anonymous-access grant; the destination service still authorizes every invocation.</remarks>
    public AccessDefinition? Access { get; init; }

    /// <summary>Values a caller can provide when invoking an ordinary step.</summary>
    /// <remarks>For an information step, the required questions and answers come from the instance's pending information request at runtime, not this static list.</remarks>
    public IReadOnlyList<ValueDefinition> Inputs { get; init; } = [];

    /// <summary>Optional description of a typed technical result this step may return.</summary>
    /// <remarks>This is a possible value shape, not an actual response or a declaration of business messages. An absent result means no typed result was described.</remarks>
    public ValueDefinition? Result { get; init; }

    /// <summary>Operations through which installed transports expose this step.</summary>
    /// <remarks>A consumer uses a published binding, not a path guessed from the step ID. Empty means no operation was published in this view.</remarks>
    public IReadOnlyList<BindingDefinition> Bindings { get; init; } = [];
}

/// <summary>Static conditions relating a step to other steps in its process.</summary>
public sealed record StepAvailabilityDefinition
{
    /// <summary>Step IDs that must all have completed before this step may execute.</summary>
    /// <remarks>Dependencies also constrain ordering when a caller submits several steps together.</remarks>
    public IReadOnlyList<string> DependsOn { get; init; } = [];

    /// <summary>Step IDs that must all have completed before this step becomes available.</summary>
    /// <remarks>These relationships govern availability without naming a fixed next step for every instance.</remarks>
    public IReadOnlyList<string> AvailableAfter { get; init; } = [];

    /// <summary>Step IDs whose completion closes this step's availability.</summary>
    /// <remarks>Completion of any one referenced step closes it; an empty list imposes no such closing condition.</remarks>
    public IReadOnlyList<string> AvailableUntil { get; init; } = [];
}

/// <summary>Declared facts about what a step does and how it may be offered to a caller.</summary>
public sealed record StepBehaviorDefinition
{
    /// <summary><c>operation</c> for an ordinary step or <c>information</c> for an answer to a pending runtime request.</summary>
    public required string Purpose { get; init; }

    /// <summary>Whether a completed step may run again on the same process instance.</summary>
    /// <remarks>The handler decides whether another run replaces earlier business data or adds to it. False does not describe a step's effect.</remarks>
    public bool Repeatable { get; init; }

    /// <summary>Whether the step may cause irreversible or loss-causing effects.</summary>
    /// <remarks>A declaration for consumers to handle carefully; only the implementer knows what its handler will do.</remarks>
    public bool Destructive { get; init; }

    /// <summary>Whether the step changes something outside the process state Kaleido owns.</summary>
    /// <remarks>The other system's location is irrelevant: a write, payment, order or sent message may count; a read or a process hand-off alone does not.</remarks>
    public bool External { get; init; }

    /// <summary>Whether a consumer should request confirmation before invoking the step.</summary>
    /// <remarks>This is a user-interaction hint, not an automatic execution or authorization check.</remarks>
    public bool RequiresConfirmation { get; init; }
}
