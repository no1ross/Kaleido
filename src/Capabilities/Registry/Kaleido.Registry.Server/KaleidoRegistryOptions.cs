namespace Kaleido.Registry.Server;

/// <summary>
/// The control registry's settings (#553), bound from <c>Kaleido:Registry:Authority</c>; every value has a default
/// except the two policies.
/// </summary>
/// <remarks>
/// <code>
/// "Kaleido": {
///   "Registry": {
///     "Authority": {
///       "RegistrantPolicy": "KaleidoServiceApplication",
///       "ReaderPolicy": "KaleidoRegistryReader",
///       "Expected": [ { "ServiceName": "radiology", "Versions": [ "2026-11" ] } ],
///       "HeartbeatInterval": "00:00:10", "MissedHeartbeats": 3, "Retention": "1.00:00:00"
///     }
///   }
/// }
/// </code>
/// </remarks>
public sealed record KaleidoRegistryOptions : IKaleidoOptions
{
    string IKaleidoOptions.ConfigurationPath => "Kaleido:Registry:Authority";

    void IKaleidoOptions.Validate() => Validate(this);

    /// <summary>
    /// The authorization policy every registration, heartbeat and deregistration must satisfy: the host's
    /// proof that the caller is a service application, not a user (typically an app-only token with an app
    /// role the IdP admin assigns to services). Required unless the host's <c>AuthorizationMode</c> is
    /// <c>None</c>.
    /// </summary>
    public string? RegistrantPolicy { get; init; }

    /// <summary>
    /// The prefix of the app roles naming the services a caller may register: a caller with the role
    /// <c>Kaleido.Registrant.code-sets</c> may register <c>code-sets</c>. The IdP admin assigns each service's
    /// app registration the role naming itself, so the registry needs no per-service configuration. Compared
    /// without case. Default <c>Kaleido.Registrant.</c>.
    /// </summary>
    public string RegistrantRolePrefix { get; init; } = "Kaleido.Registrant.";

    /// <summary>
    /// A fallback for IdPs without app roles: each service name maps to client ids allowed to register
    /// it, compared with the token-derived actor (<c>azp</c>, else nearest <c>act</c> subject), else
    /// the stable subject id. After the host's registrant policy admits the app, either a matching
    /// per-service role or this map grants its service scope. Not checked in <c>None</c> mode.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Registrants { get; init; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The authorization policy of the Kaleido hosts that read the control registry (services, MCP, the
    /// gateway): they get the full registry, unfiltered, and filter it for their own callers. No one else
    /// reads it. Required unless the host's <c>AuthorizationMode</c> is <c>None</c>.
    /// </summary>
    public string? ReaderPolicy { get; init; }

    /// <summary>
    /// The processor versions this environment expects: one that has not registered is reported as missing
    /// and makes the registry partial.
    /// </summary>
    public IReadOnlyList<KaleidoRegistryExpectedService> Expected { get; init; } = [];

    /// <summary>Cache settings for immutable build publications and the merged view.</summary>
    public KaleidoRegistryCacheOptions Cache { get; init; } = new();

    /// <summary>
    /// How often an instance heartbeats, handed out in every lease; also how often the Kaleido hosts check
    /// each version's availability (it cannot change faster than heartbeats arrive). Default 10 seconds.
    /// </summary>
    public TimeSpan HeartbeatInterval { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>The heartbeats an instance may miss before it is not ready. Default 3.</summary>
    public int MissedHeartbeats { get; init; } = 3;

    /// <summary>How long an instance with no heartbeat is kept (and shown) before it is removed. Default 24 hours.</summary>
    public TimeSpan Retention { get; init; } = TimeSpan.FromHours(24);

    /// <summary>How long an instance counts as alive after its last heartbeat.</summary>
    internal TimeSpan Lease => HeartbeatInterval * MissedHeartbeats;

    internal KaleidoRegistryOptions Snapshot() => this with
    {
        Registrants = Registrants.ToDictionary(x => x.Key, x => (IReadOnlyList<string>)x.Value.ToArray(), StringComparer.OrdinalIgnoreCase),
        Expected = [.. Expected.Select(x => x with { Versions = [.. x.Versions] })],
        Cache = Cache with { },
    };

    internal static void Validate(KaleidoRegistryOptions options)
    {
        Require(options.HeartbeatInterval > TimeSpan.Zero, nameof(HeartbeatInterval), "must be positive");
        Require(options.MissedHeartbeats > 0, nameof(MissedHeartbeats), "must be positive");
        Require(options.Retention > options.Lease, nameof(Retention), "must be longer than HeartbeatInterval x MissedHeartbeats");
        Require(!string.IsNullOrWhiteSpace(options.RegistrantRolePrefix), nameof(RegistrantRolePrefix), "must not be empty");
        KaleidoRegistryCacheOptions.Validate(options.Cache);

        foreach (var (service, clients) in options.Registrants)
        {
            Require(KaleidoServiceOptions.IsValidServiceName(service) && clients.Count > 0 && clients.All(x => !string.IsNullOrWhiteSpace(x)), $"{nameof(Registrants)}:{service}", "must name a service and at least one client id");
        }

        foreach (var expected in options.Expected)
        {
            Require(KaleidoServiceOptions.IsValidServiceName(expected.ServiceName) && expected.Versions.Count > 0 && expected.Versions.All(KaleidoServiceOptions.IsValidServiceVersion), $"{nameof(Expected)}:{expected.ServiceName}", "must name a service and at least one valid version");
        }
    }

    private static void Require(bool condition, string name, string rule)
    {
        if (!condition)
        {
            throw new KaleidoConfigurationException(
                ConfigurationErrorCodes.InvalidOptions,
                $"Kaleido:Registry:Authority:{name} {rule}.");
        }
    }
}

/// <summary>A processor this environment expects, with the versions that must be registered.</summary>
[ExcludeFromCodeCoverage]
public sealed record KaleidoRegistryExpectedService
{
    /// <summary>The service.</summary>
    public string ServiceName { get; init; } = string.Empty;

    /// <summary>The versions that must be registered.</summary>
    public IReadOnlyList<string> Versions { get; init; } = [];
}
