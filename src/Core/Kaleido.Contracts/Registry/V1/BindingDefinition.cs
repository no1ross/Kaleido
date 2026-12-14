namespace Kaleido.Contracts.Registry.V1;

/// <summary>Describes one published HTTP capability operation.</summary>
/// <remarks>A binding supplies a method and service-relative path, not an address or proof that a caller is authorized.</remarks>
public sealed record BindingDefinition
{
    /// <summary>The capability operation being offered, such as <c>execute</c>, <c>query</c> or <c>state</c>.</summary>
    public required string Operation { get; init; }

    /// <summary>The HTTP method the consumer sends for this operation, such as <c>GET</c> or <c>POST</c>.</summary>
    public required string Method { get; init; }

    /// <summary>The service-local operation path or template, never a complete URL.</summary>
    /// <remarks>It has no physical origin or service/version prefix; an HTTP adapter validates path safety before a caller uses it.</remarks>
    public required string Path { get; init; }
}
