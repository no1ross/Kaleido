using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Kaleido;

internal sealed class KaleidoHealthCheckPostConfigure(IKaleidoHealthTransitionRecorder recorder)
    : IPostConfigureOptions<HealthCheckServiceOptions>
{
    public void PostConfigure(string? name, HealthCheckServiceOptions options)
    {
        var registrations = options.Registrations.ToArray();
        options.Registrations.Clear();
        foreach (var registration in registrations)
        {
            if (!registration.Tags.Contains("kaleido", StringComparer.Ordinal))
            {
                options.Registrations.Add(registration);
                continue;
            }

            options.Registrations.Add(new HealthCheckRegistration(
                registration.Name,
                provider => new KaleidoHealthCheckDecorator(
                    registration.Factory(provider), registration.Name, registration.FailureStatus, recorder),
                registration.FailureStatus, registration.Tags, registration.Timeout));
        }
    }
}
