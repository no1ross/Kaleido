using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Kaleido.Transport.Client.Registration;

// At host start, warns when a gateway or direct-service URL is neither https nor loopback: a call
// made for a caller carries a credential (forwarded or exchanged, #574) and must not use clear text (#434).
// A private network or a TLS-terminating sidecar can make such a URL deliberate.
internal sealed partial class KaleidoClientTransportCheck(
    KaleidoClientOptions options,
    ILogger<KaleidoClientTransportCheck> logger)
    : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var uri)
            && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            && !uri.IsLoopback)
        {
            LogCredentialOverPlainConnection(logger, uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped));
        }

        foreach (var origin in options.Targets
            .Select(target => Uri.TryCreate(target.BaseUrl, UriKind.Absolute, out var address) ? address : null)
            .OfType<Uri>()
            .Where(address => !string.Equals(address.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) && !address.IsLoopback)
            .Select(address => address.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped))
            .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            LogDirectCredentialOverPlainConnection(logger, origin);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Kaleido gateway calls {BaseUrl} without HTTPS: a caller's credential would be sent in clear text. Use an https Kaleido:Client:BaseUrl for the gateway.")]
    private static partial void LogCredentialOverPlainConnection(ILogger logger, string baseUrl);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Kaleido direct calls {BaseUrl} without HTTPS: a caller's credential would be sent in clear text. Use an https Kaleido:Client:Targets BaseUrl for that service.")]
    private static partial void LogDirectCredentialOverPlainConnection(ILogger logger, string baseUrl);
}
