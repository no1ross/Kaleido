namespace Kaleido.Registry.Client;

/// <summary>A central or version-pinned local registry call failed; the transport status is available when it answered.</summary>
/// <param name="code">A stable <see cref="RegistryClientErrorCodes"/> diagnostic code.</param>
/// <param name="message">What failed, without credentials.</param>
/// <param name="status">The transport's status, when available.</param>
/// <param name="innerException">The underlying transport failure.</param>
[ExcludeFromCodeCoverage]
public sealed class KaleidoRegistryClientException(string code, string message, string? status = null, Exception? innerException = null)
    : Exception(message, innerException)
{
    /// <summary>The stable diagnostic code.</summary>
    public string Code { get; } = code;

    /// <summary>The transport status of the response, if one was received.</summary>
    public string? Status { get; } = status;
}

/// <summary>Stable diagnostic codes for central and local registry client failures.</summary>
public static class RegistryClientErrorCodes
{
    /// <summary>The central registry rejected a request.</summary>
    public const string RequestFailed = "registryclient_request_failed";

    /// <summary>The selected registry answered successfully without a required document.</summary>
    public const string EmptyResponse = "registryclient_empty_response";

    /// <summary>The selected registry answered with an invalid document.</summary>
    public const string InvalidResponse = "registryclient_invalid_response";

    /// <summary>The requested service, version, transport or capability route is absent from the selected registry.</summary>
    public const string RouteUnavailable = "registryclient_route_unavailable";
}
