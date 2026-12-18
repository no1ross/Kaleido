namespace Kaleido.Transport.Client.Pipeline.UnitTests;

public sealed class KaleidoHttpCorrelationStamperTests : Kaleido.UnitTests.SutFixture
{
    [Fact]
    public void Stamp_ForwardsEndToEndHeadersWithoutRepeatingInboundCallingStep()
    {
        var processId = Guid.NewGuid();
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://gateway.test/registry");
        var context = new KaleidoCorrelationContext
        {
            RequestId = "request-1",
            Origin = "mcp\r\ninjected",
            OriginTool = "search",
            ProcessId = processId,
            CallingProcessorName = "other-service",
            CallingStepName = "other-step",
        };

        request.StampKaleidoCorrelation(context);

        Assert.Equal("request-1", Assert.Single(request.Headers.GetValues(KaleidoCorrelationHeaders.RequestId)));
        Assert.Equal("mcpinjected", Assert.Single(request.Headers.GetValues(KaleidoCorrelationHeaders.Origin)));
        Assert.Equal("search", Assert.Single(request.Headers.GetValues(KaleidoCorrelationHeaders.OriginTool)));
        Assert.Equal(processId.ToString("D"), Assert.Single(request.Headers.GetValues(KaleidoCorrelationHeaders.ProcessId)));
        Assert.False(request.Headers.Contains(KaleidoCorrelationHeaders.CallingProcessor));
        Assert.False(request.Headers.Contains(KaleidoCorrelationHeaders.CallingStep));
    }

    [Fact]
    public void Stamp_AppendsLocalServiceToCallerChainWithoutMutatingInboundContext()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://gateway.test/registry");
        var context = new KaleidoCorrelationContext { CallerChain = ["ui-app", "intake"] };

        request.StampKaleidoCorrelation(context, localServiceName: "radiology");

        Assert.Equal("[\"ui-app\",\"intake\",\"radiology\"]", Assert.Single(request.Headers.GetValues(KaleidoCorrelationHeaders.CallerChain)));
        Assert.Equal(["ui-app", "intake"], context.CallerChain);
    }

    [Fact]
    public void Stamp_LongChainRetainsRecentHopsAndAlwaysAppendsThisService()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://gateway.test/registry");
        request.StampKaleidoCorrelation(
            new KaleidoCorrelationContext { CallerChain = Enumerable.Range(0, 16).Select(i => $"hop-{i}").ToArray() },
            localServiceName: "radiology");

        var chain = System.Text.Json.JsonSerializer.Deserialize<string[]>(Assert.Single(request.Headers.GetValues(KaleidoCorrelationHeaders.CallerChain)));
        Assert.Equal(16, chain?.Length);
        Assert.Equal("hop-1", chain?[0]);
        Assert.Equal("radiology", chain?[^1]);
    }

    [Fact]
    public void Stamp_BoundsTheSerializedCallerChainEvenWithLongValidNames()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://gateway.test/registry");
        var hops = Enumerable.Range(0, 16).Select(index => new string((char)('a' + index), 120)).ToArray();

        request.StampKaleidoCorrelation(new KaleidoCorrelationContext { CallerChain = hops }, localServiceName: "radiology");

        var header = Assert.Single(request.Headers.GetValues(KaleidoCorrelationHeaders.CallerChain));
        var chain = Assert.IsType<string[]>(System.Text.Json.JsonSerializer.Deserialize<string[]>(header));
        Assert.True(header.Length <= 1024);
        Assert.True(chain.Length < 16);
        Assert.Equal("radiology", chain[^1]);
    }

    [Fact]
    public void Stamp_DropsMalformedCallerChainPartsBeforeSending()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://gateway.test/registry");
        var context = new KaleidoCorrelationContext
        {
            CallerChain = ["", "bad name", "bad\ncontrol", new string('x', 129), "valid"],
        };

        request.StampKaleidoCorrelation(context, localServiceName: "relay");

        Assert.Equal("[\"valid\",\"relay\"]", Assert.Single(request.Headers.GetValues(KaleidoCorrelationHeaders.CallerChain)));
    }

    [Fact]
    public void Stamp_ExecutingStepUsesThisServicesPerHopIdentity_NotTheInboundCallers()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://gateway.test/member/1/queryable/my-context/query");
        var context = new KaleidoCorrelationContext
        {
            RequestId = "request-1",
            CallingProcessorName = "inbound-service",
            CallingStepName = "inbound-step",
            ExecutingStepName = "current-step\r\ninjected",
        };

        request.StampKaleidoCorrelation(context, localServiceName: "reader-service\r\ninjected");

        Assert.Equal("reader-serviceinjected", Assert.Single(request.Headers.GetValues(KaleidoCorrelationHeaders.CallingProcessor)));
        Assert.Equal("current-stepinjected", Assert.Single(request.Headers.GetValues(KaleidoCorrelationHeaders.CallingStep)));
    }

    [Fact]
    public void Stamp_ExplicitProcessIdWinsOverTheInboundContext()
    {
        var inbound = Guid.NewGuid();
        var explicitId = Guid.NewGuid();
        var context = new KaleidoCorrelationContext { RequestId = "request-1", ProcessId = inbound };
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://gateway.test/clinic/1/processes");

        request.StampKaleidoCorrelation(context, explicitId);

        Assert.Equal(explicitId.ToString("D"), Assert.Single(request.Headers.GetValues(KaleidoCorrelationHeaders.ProcessId)));
        Assert.Equal("request-1", Assert.Single(request.Headers.GetValues(KaleidoCorrelationHeaders.RequestId)));
    }

    [Fact]
    public void Stamp_SanitizesARequestIdWithControlCharactersBeforeSending()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://gateway.test/registry");
        request.StampKaleidoCorrelation(new KaleidoCorrelationContext { RequestId = "req\r\ninjected" });
        Assert.Equal("reqinjected", Assert.Single(request.Headers.GetValues(KaleidoCorrelationHeaders.RequestId)));
    }

    [Fact]
    public void Stamp_ExecutingStepWithoutLocalService_DoesNotReuseInboundCallingIdentity()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://gateway.test/registry");
        var context = new KaleidoCorrelationContext
        {
            ExecutingStepName = "local-step",
            CallingProcessorName = "inbound-service",
            CallingStepName = "inbound-step",
        };

        request.StampKaleidoCorrelation(context);

        Assert.False(request.Headers.Contains(KaleidoCorrelationHeaders.CallingProcessor));
        Assert.False(request.Headers.Contains(KaleidoCorrelationHeaders.CallingStep));
    }

    [Fact]
    public void Stamp_OmitsMissingOrSanitizedEmptyValues()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://gateway.test/registry");
        var context = new KaleidoCorrelationContext { RequestId = "\r\n", Origin = "\r\n", OriginTool = " " };

        request.StampKaleidoCorrelation(context);

        Assert.Empty(request.Headers);
    }
}
