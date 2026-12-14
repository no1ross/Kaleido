using Kaleido.DirectTargets;

namespace Kaleido.Http.Client.Configuration;

/// <summary>
/// Direct-target or gateway HTTP client settings, bound from the <c>Kaleido</c> section by <c>AddKaleidoHttpClientPipeline()</c>.
/// </summary>
public sealed record KaleidoClientOptions : IKaleidoOptions
{
    string IKaleidoOptions.ConfigurationPath => "Kaleido";

    void IKaleidoOptions.Validate() => Validate(this);

    /// <summary>
    /// The optional central gateway base URL for Process, Queryable and control-registry calls; direct targets use <see cref="Targets"/> instead.
    /// </summary>
    public string? BaseUrl { get; init; }

    /// <summary>
    /// Resilience of the gateway client (<c>Kaleido:Resilience</c>): timeouts, retries of safe requests
    /// and a circuit breaker, on by default. See <see cref="KaleidoResilienceOptions"/>.
    /// </summary>
    public KaleidoResilienceOptions Resilience { get; init; } = new();

    /// <summary>
    /// How this service makes the calls it makes for a caller (<c>Kaleido:OnBehalfOfCalls</c>, #574): a
    /// setting read once at startup, not a token. <see cref="KaleidoOnBehalfOfCalls.Forward"/> (the default)
    /// sends the token the caller's request arrived with, unchanged; <see cref="KaleidoOnBehalfOfCalls.Exchange"/>
    /// sends the token the host's own handler gets for the caller at the time of the call
    /// (<c>AddKaleidoClientHandler&lt;THandler&gt;()</c>), never the inbound one. An MCP host requires
    /// <see cref="KaleidoOnBehalfOfCalls.Exchange"/>.
    /// </summary>
    public KaleidoOnBehalfOfCalls OnBehalfOfCalls { get; init; }

    /// <summary>Explicit direct-service addresses, keyed by their published service names and versions.</summary>
    public IReadOnlyCollection<KaleidoDirectTargetOptions> Targets { get; init; } = [];

    internal KaleidoClientOptions Snapshot() => this with
    {
        Resilience = Resilience with { },
        Targets = [.. Targets.Select(target => target with { })],
    };

    // Invalid shared resilience settings stop startup.
    internal static void Validate(KaleidoClientOptions options)
    {
        KaleidoResilienceOptions.Validate(options.Resilience, $"{((IKaleidoOptions)options).ConfigurationPath}:{nameof(Resilience)}");
        if (options.Targets is null || (options.BaseUrl is not null && options.Targets.Count > 0))
        {
            throw new KaleidoConfigurationException(HttpClientErrorCodes.InvalidClientOptions,
                "Kaleido:Targets must be a collection of direct service versions and cannot be combined with the central Kaleido:BaseUrl.");
        }

        if (options.Targets.Any(target => target is null))
        {
            throw InvalidTarget();
        }

        try
        {
            _ = new KaleidoDirectTargets(options.Targets.Select(target => new KaleidoDirectServiceTarget
            {
                ServiceName = target.ServiceName,
                ServiceVersion = target.ServiceVersion,
                BaseUrl = target.BaseUrl,
                Transport = target.Transport,
            }));
        }
        catch (KaleidoConfigurationException exception) when (string.Equals(exception.Code, ConfigurationErrorCodes.InvalidOptions, StringComparison.Ordinal))
        {
            throw InvalidTarget();
        }
    }

    private static KaleidoConfigurationException InvalidTarget() => new(HttpClientErrorCodes.InvalidClientOptions,
        "Each Kaleido:Targets entry must have a unique valid service name, version and http(s) origin-only BaseUrl without credentials.");
}

/// <summary>An explicitly permitted direct-service destination without a router or central Registry.</summary>
public sealed record KaleidoDirectTargetOptions
{
    /// <summary>The published service name.</summary>
    public required string ServiceName { get; init; }

    /// <summary>The published service version.</summary>
    public required string ServiceVersion { get; init; }

    /// <summary>The absolute http(s) origin without a path, query, fragment or embedded credentials.</summary>
    public required string BaseUrl { get; init; }

    /// <summary>The fixed transport for direct Registry and capability calls (<c>http</c> or <c>grpc</c>); required when both adapters are installed.</summary>
    public string? Transport { get; init; }
}
