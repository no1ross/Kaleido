namespace Kaleido.Transport.Client.Pipeline.UnitTests;

public sealed class KaleidoDependencyObservationHandlerTests : Kaleido.UnitTests.SutFixture
{
    private readonly KaleidoDependencyState state = new();
    private KaleidoDependencyObservationHandler CreateSut(HttpMessageHandler handler) => new(state) { InnerHandler = handler };

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, false)]
    public async Task FinalHttpResponse_UpdatesOnlyTheCalledAuthority(HttpStatusCode status, bool expected)
    {
        using var invoker = new HttpMessageInvoker(CreateSut(new ReplyHandler(status)));
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://secret.test/path?token=secret");
        using var response = await invoker.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(expected, state.Available(Assert.IsType<Uri>(request.RequestUri), resilienceEnabled: false));
        Assert.Null(state.Available(new Uri("https://other.test/"), resilienceEnabled: false));
    }

    [Fact]
    public async Task TransportFailure_UpdatesTheFinalOutcomeAndRethrows()
    {
        using var invoker = new HttpMessageInvoker(CreateSut(new FailingHandler()));
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://secret.test/");
        await Assert.ThrowsAsync<HttpRequestException>(() => invoker.SendAsync(request, TestContext.Current.CancellationToken));
        Assert.False(state.Available(Assert.IsType<Uri>(request.RequestUri), resilienceEnabled: false));
    }

    private sealed class ReplyHandler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status));
    }

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("secret"));
    }
}
