using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Kaleido.Transport.Contracts;

/// <summary>
/// <para>
/// The canonical <see cref="JsonSerializerOptions"/> used by all Kaleido HTTP
/// transport code — server response serialization and client-side read/write.
/// Ensures a consistent wire format everywhere.
/// </para>
/// <para>
/// Foreign-language consumers (Java, Python, etc.) do not need these options —
/// they interact purely via the JSON wire contract documented in README.md.
/// </para>
/// </summary>
public static class KaleidoJsonOptions
{
    /// <summary>
    /// Shared options: camelCase property names, case-insensitive binding,
    /// enums serialized as camelCase strings (no integer values).
    /// </summary>
    /// <remarks>
    /// Read-only from the start: a shared options instance that is still mutable gets written to on
    /// first use (e.g. <c>Results.Json</c> sets its type-info resolver), which races with a concurrent
    /// serialization that locks it. To change a setting, copy it:
    /// <c>new JsonSerializerOptions(KaleidoJsonOptions.Options)</c>.
    /// </remarks>
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        options.Converters.Add(
            new JsonStringEnumConverter(
                JsonNamingPolicy.CamelCase,
                allowIntegerValues: false));

        options.TypeInfoResolver = new DefaultJsonTypeInfoResolver();
        options.MakeReadOnly();

        return options;
    }
}
