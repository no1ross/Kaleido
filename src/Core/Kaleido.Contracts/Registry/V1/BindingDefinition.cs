namespace Kaleido.Contracts.Registry.V1;

/// <summary>Describes one published capability operation and the transport used to invoke it.</summary>
/// <remarks>A binding supplies invocation details, not an address or proof that a caller is authorized.</remarks>
public sealed record BindingDefinition
{
    /// <summary>The transport identifier; V1 defines <c>http</c> and <c>grpc</c>.</summary>
    /// <remarks>Consumers use only bindings for transports they support. Transport-specific members must correspond to this value.</remarks>
    public required string Transport { get; init; }

    /// <summary>The capability operation being offered, such as <c>execute</c>, <c>query</c> or <c>state</c>.</summary>
    /// <remarks>This describes the operation's purpose independently of the HTTP method used to call it.</remarks>
    public required string Operation { get; init; }

    /// <summary>HTTP invocation details when <see cref="Transport"/> is <c>http</c>.</summary>
    /// <remarks>The HTTP method and local path live here rather than in the transport-neutral operation fields.</remarks>
    public HttpBindingDefinition? Http { get; init; }

    /// <summary>gRPC invocation details when <see cref="Transport"/> is <c>grpc</c>.</summary>
    public GrpcBindingDefinition? Grpc { get; init; }
}

/// <summary>The HTTP method and service-relative path of a published operation.</summary>
public sealed record HttpBindingDefinition
{
    /// <summary>The method the consumer sends for this operation, such as <c>GET</c> or <c>POST</c>.</summary>
    public required string Method { get; init; }

    /// <summary>The service-local operation path or template, never a complete URL.</summary>
    /// <remarks>It has no physical origin or service/version prefix; an HTTP adapter validates path safety before a caller uses it.</remarks>
    public required string Path { get; init; }
}

/// <summary>The fully qualified protobuf service and RPC method of a published operation.</summary>
public sealed record GrpcBindingDefinition
{
    /// <summary>The protobuf package and service name, without a network origin.</summary>
    public required string Service { get; init; }

    /// <summary>The case-sensitive RPC method name on the service.</summary>
    public required string Method { get; init; }
}
