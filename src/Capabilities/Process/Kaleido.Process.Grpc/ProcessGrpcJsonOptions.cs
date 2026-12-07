using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kaleido.Process.Grpc;

internal static class ProcessGrpcJsonOptions
{
    internal static JsonSerializerOptions Options { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }
}
