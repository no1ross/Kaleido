using Polly;
using Polly.CircuitBreaker;

namespace Kaleido.Transport.Client.Resilience.UnitTests;

public sealed class KaleidoDependencyStateTests : Kaleido.UnitTests.SutFixture
{
    private static KaleidoDependencyState CreateSut() => new();

    [Fact]
    public void FinalHttpOutcome_IsScopedToAuthority_AndCallerErrorsDoNotBreakIt()
    {
        var sut = CreateSut();
        var first = new Uri("https://first.test/");
        var second = new Uri("https://second.test/");
        Assert.Null(sut.Available(first, resilienceEnabled: false));
        sut.Observe(first, HttpStatusCode.ServiceUnavailable);
        Assert.False(sut.Available(first, resilienceEnabled: false));
        Assert.Null(sut.Available(second, resilienceEnabled: false));
        sut.Observe(first, HttpStatusCode.BadRequest);
        Assert.True(sut.Available(first, resilienceEnabled: false));
        sut.Failed(first);
        Assert.False(sut.Available(first, resilienceEnabled: false));
    }

    [Fact]
    public void DifferentSchemes_DoNotShareObservedFailures()
    {
        var sut = CreateSut();
        var http = new Uri("http://member.test/");
        var https = new Uri("https://member.test/");
        sut.Observe(http, HttpStatusCode.ServiceUnavailable);
        sut.Observe(https, HttpStatusCode.OK);

        Assert.False(sut.Available(http, resilienceEnabled: false));
        Assert.True(sut.Available(https, resilienceEnabled: false));
    }

    [Fact]
    public async Task ActualCircuitState_OverridesTheLastSuccessfulCall_WithoutHealthProbes()
    {
        var sut = CreateSut();
        var uri = new Uri("https://first.test/");
        var provider = new CircuitBreakerStateProvider();
        sut.Track("kaleido-process-https://first.test", provider);
        sut.Observe(uri, HttpStatusCode.OK);
        var pipeline = new ResiliencePipelineBuilder<HttpResponseMessage>()
            .AddCircuitBreaker(new CircuitBreakerStrategyOptions<HttpResponseMessage>
            {
                StateProvider = provider,
                MinimumThroughput = 2,
                FailureRatio = 0.5,
                SamplingDuration = TimeSpan.FromSeconds(30),
                BreakDuration = TimeSpan.FromSeconds(15),
                ShouldHandle = args => ValueTask.FromResult(args.Outcome.Result?.StatusCode == HttpStatusCode.ServiceUnavailable),
            }).Build();
        Assert.True(sut.Available(uri, resilienceEnabled: true));
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var response = await pipeline.ExecuteAsync(static _ => ValueTask.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)), TestContext.Current.CancellationToken);
        }

        Assert.Equal(CircuitState.Open, provider.CircuitState);
        Assert.False(sut.Available(uri, resilienceEnabled: true));
        Assert.True(sut.Available(uri, resilienceEnabled: false));
        sut.Untrack("kaleido-process-https://first.test", provider);
        Assert.True(sut.Available(uri, resilienceEnabled: true));
    }

    [Fact]
    public void ResilienceDisabled_IgnoresCircuitState()
    {
        var sut = CreateSut();
        var uri = new Uri("https://first.test/");
        sut.Track("first.test", new CircuitBreakerStateProvider());
        Assert.Null(sut.Available(uri, resilienceEnabled: false));
    }
}
