namespace Kaleido.Transport.Client.Pipeline;

internal sealed class KaleidoDependencyObservationHandler(KaleidoDependencyState state) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            var response = await base.SendAsync(request, cancellationToken);
            state.Observe(request.RequestUri, response.StatusCode);
            return response;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or Polly.ExecutionRejectedException)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                state.Failed(request.RequestUri);
            }

            throw;
        }
    }
}
