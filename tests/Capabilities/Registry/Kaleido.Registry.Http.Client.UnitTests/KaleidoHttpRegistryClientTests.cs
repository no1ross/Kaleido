using System.Net.Http.Headers;
using System.Security.Claims;
using Kaleido.Contracts.Registry.V1;

namespace Kaleido.Registry.Http.Client.UnitTests;

public sealed class KaleidoHttpRegistryClientTests : Kaleido.UnitTests.SutFixture, IDisposable
{
    private static readonly Guid InstanceId = Guid.Parse("693c0aa9-48c5-44c3-978a-aa7aa681d0a1");
    private readonly Mock<HttpMessageHandler> handler = new(MockBehavior.Strict);
    private readonly Mock<IKaleidoInboundCallerAccessor> inbound = new();
    private readonly Mock<IKaleidoCorrelationContextAccessor> correlation = new();
    private readonly List<HttpRequestMessage> requests = [];
    private readonly List<string?> requestBodies = [];
    private readonly List<HttpClient> clients = [];
    private Func<HttpRequestMessage, HttpResponseMessage> answer = _ => new HttpResponseMessage(HttpStatusCode.NoContent);

    public KaleidoHttpRegistryClientTests()
    {
        correlation.Setup(x => x.Current).Returns(new KaleidoCorrelationContext());
    }

    private KaleidoHttpRegistryClient CreateSut()
    {
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Returns(async (HttpRequestMessage request, CancellationToken cancellationToken) =>
            {
                requests.Add(request);
                requestBodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
                return answer(request);
            });
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(x => x.CreateClient(KaleidoHttpRegistryClient.ClientName)).Returns(() =>
        {
            var client = new HttpClient(handler.Object, disposeHandler: false) { BaseAddress = new Uri("https://gateway.test/") };
            clients.Add(client);
            return client;
        });
        return new KaleidoHttpRegistryClient(factory.Object, inbound.Object, correlation.Object, new KaleidoServiceOptions { ServiceName = "reader-service" });
    }

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static RegistryContractDescriptor V1 => new() { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version };

    private static RegistrySnapshot Snapshot => new() { GeneratedAt = DateTimeOffset.UtcNow };

    private static RegistryDocument Registry => new() { Contract = V1, Snapshot = Snapshot, Diagnostics = new RegistryDiagnostics() };

    private static RegistryAvailabilityDocument Availability => new() { Contract = V1, Snapshot = Snapshot, AvailabilityIntervalMilliseconds = 1000 };

    private static RegistryLease Lease => new() { Contract = V1, InstanceId = InstanceId, HeartbeatIntervalMilliseconds = 10000, LeaseUntilUtc = new DateTimeOffset(2026, 11, 2, 12, 0, 0, TimeSpan.Zero) };

    private static RegistryRegistration Registration => new()
    {
        Contract = V1,
        Service = new ServiceReference { Name = "intake", Version = "1" },
        BuildVersion = "1.0.0-preview.616",
        InstanceId = InstanceId,
    };

    private static HttpResponseMessage Ok<T>(T body, string etag) =>
        new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(body, options: KaleidoJsonOptions.Options),
            Headers = { ETag = new EntityTagHeaderValue(etag) },
        };

    public void Dispose()
    {
        foreach (var client in clients)
        {
            client.Dispose();
        }

    }

    [Theory]
    [InlineData("registry", "/registry")]
    [InlineData("capabilities", "/registry/capabilities")]
    [InlineData("availability", "/registry/availability")]
    public async Task ARead_UsesTheFixedRegistryPath_AndConditionalETag(string document, string path)
    {
        answer = _ => document == "availability"
            ? Ok(Availability, "\"rev-2\"")
            : Ok(Registry, "\"rev-2\"");
        var sut = CreateSut();

        var result = document switch
        {
            "registry" => (object)await sut.GetRegistryAsync("\"rev-1\"", Cancel),
            "capabilities" => await sut.GetCapabilitiesAsync("\"rev-1\"", Cancel),
            _ => await sut.GetAvailabilityAsync("\"rev-1\"", Cancel),
        };

        Assert.Equal(path, Assert.Single(requests).RequestUri?.AbsolutePath);
        Assert.Equal(RegistryContractNames.Version, Assert.Single(Assert.Single(requests).Headers.GetValues("X-Kaleido-Registry-Contract-Version")));
        Assert.Equal("\"rev-1\"", Assert.Single(requests).Headers.IfNoneMatch.Single().ToString());
        Assert.NotNull(result);
    }

    [Fact]
    public async Task ARegistryRead_ForwardsEndToEndCorrelationButNotTheInboundCallingStep()
    {
        correlation.Setup(x => x.Current).Returns(new KaleidoCorrelationContext
        {
            RequestId = "request-123",
            Origin = "mcp",
            OriginTool = "search",
            ProcessId = InstanceId,
            CallingProcessorName = "previous-service",
            CallingStepName = "previous-step",
        });
        answer = _ => Ok(Registry, "\"rev\"");

        await CreateSut().GetCapabilitiesAsync(null, Cancel);

        var request = Assert.Single(requests);
        Assert.Equal("request-123", Assert.Single(request.Headers.GetValues(KaleidoCorrelationHeaders.RequestId)));
        Assert.Equal("mcp", Assert.Single(request.Headers.GetValues(KaleidoCorrelationHeaders.Origin)));
        Assert.Equal("search", Assert.Single(request.Headers.GetValues(KaleidoCorrelationHeaders.OriginTool)));
        Assert.Equal(InstanceId.ToString("D"), Assert.Single(request.Headers.GetValues(KaleidoCorrelationHeaders.ProcessId)));
        Assert.False(request.Headers.Contains(KaleidoCorrelationHeaders.CallingProcessor));
        Assert.False(request.Headers.Contains(KaleidoCorrelationHeaders.CallingStep));
    }

    [Fact]
    public async Task TheHostCopy_ReadsWithItsOwnCredential_AndKeepsAnUnchangedDocument()
    {
        inbound.Setup(x => x.IsInboundRequest).Returns(true);
        inbound.Setup(x => x.Credential).Returns("Bearer caller");
        correlation.Setup(x => x.Current).Returns(new KaleidoCorrelationContext
        {
            ExecutingStepName = "lookup-step",
            CallingProcessorName = "untrusted-inbound",
            CallingStepName = "old-step",
        });
        answer = _ => new HttpResponseMessage(HttpStatusCode.NotModified);
        var sut = CreateSut();

        var result = await sut.GetCapabilitiesAsync("\"rev-1\"", Cancel);

        Assert.True(result.NotModified);
        Assert.Null(result.Value);
        Assert.Equal("\"rev-1\"", result.ETag);
        var request = Assert.Single(requests);
        Assert.Equal(KaleidoCallPurpose.ServiceOwn, KaleidoCallContext.Of(request).Purpose);
        Assert.Equal("reader-service", Assert.Single(request.Headers.GetValues(KaleidoCorrelationHeaders.CallingProcessor)));
        Assert.Equal("lookup-step", Assert.Single(request.Headers.GetValues(KaleidoCorrelationHeaders.CallingStep)));
    }

    [Fact]
    public async Task ACallerFilteredRead_CarriesTheCaller_WithoutChangingTheHostCopy()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "bob")], "test"));
        inbound.Setup(x => x.IsInboundRequest).Returns(true);
        inbound.Setup(x => x.Principal).Returns(user);
        inbound.Setup(x => x.Credential).Returns("Bearer caller");
        answer = _ => Ok(Registry, "\"rev-1\"");
        var sut = CreateSut();

        var result = await sut.GetRegistryAsync(null, Cancel);

        Assert.NotNull(result.Value);
        Assert.False(result.NotModified);
        Assert.Equal("\"rev-1\"", result.ETag);
        var call = KaleidoCallContext.Of(Assert.Single(requests));
        Assert.Equal(KaleidoCallPurpose.OnBehalfOfCaller, call.Purpose);
        Assert.Same(user, call.Caller);
        Assert.Equal("Bearer caller", call.CallerAuthorization);
    }

    [Fact]
    public async Task Registration_Heartbeat_AndDeregistration_UseTheRegistryPaths_AsTheService()
    {
        correlation.Setup(x => x.Current).Returns(new KaleidoCorrelationContext { RequestId = "service-request" });
        answer = request => request.Method == HttpMethod.Delete
            ? new HttpResponseMessage(HttpStatusCode.NoContent)
            : Ok(Lease, "\"lease\"");
        var sut = CreateSut();

        var registered = await sut.RegisterAsync(Registration, Cancel);
        var renewed = await sut.HeartbeatAsync(InstanceId, new RegistryHeartbeat { Contract = V1, Healthy = true }, Cancel);
        await sut.DeregisterAsync(InstanceId, Cancel);

        Assert.Equal(InstanceId, registered.InstanceId);
        Assert.Equal(InstanceId, renewed?.InstanceId);
        Assert.Equal(RegistryContractNames.Version, registered.Contract.Version);
        var sentRegistration = System.Text.Json.JsonSerializer.Deserialize<RegistryRegistration>(Assert.IsType<string>(requestBodies[0]), KaleidoJsonOptions.Options);
        var sentHeartbeat = System.Text.Json.JsonSerializer.Deserialize<RegistryHeartbeat>(Assert.IsType<string>(requestBodies[1]), KaleidoJsonOptions.Options);
        Assert.Equal(V1, sentRegistration?.Contract);
        Assert.Equal(Registration.Service, sentRegistration?.Service);
        Assert.Equal(Registration.BuildVersion, sentRegistration?.BuildVersion);
        Assert.Equal(InstanceId, sentRegistration?.InstanceId);
        Assert.Equal(V1, sentHeartbeat?.Contract);
        Assert.True(sentHeartbeat?.Healthy);
        Assert.Equal([(HttpMethod.Post, "/registry/instances"), (HttpMethod.Put, $"/registry/instances/{InstanceId:D}/heartbeat"), (HttpMethod.Delete, $"/registry/instances/{InstanceId:D}")],
            requests.Select(r => (r.Method, r.RequestUri?.AbsolutePath)));
        Assert.All(requests, request =>
        {
            Assert.Equal(KaleidoCallPurpose.ServiceOwn, KaleidoCallContext.Of(request).Purpose);
            Assert.Equal("service-request", Assert.Single(request.Headers.GetValues(KaleidoCorrelationHeaders.RequestId)));
        });
    }

    [Fact]
    public async Task AHeartbeatForAnUnknownInstance_ReturnsNull()
    {
        answer = _ => new HttpResponseMessage(HttpStatusCode.NotFound);

        Assert.Null(await CreateSut().HeartbeatAsync(InstanceId, new RegistryHeartbeat { Contract = V1, Healthy = true }, Cancel));
    }

    [Fact]
    public async Task ARegistryReadWithoutADocument_IsARegistryClientFailure()
    {
        answer = _ => new HttpResponseMessage(HttpStatusCode.NoContent);

        var exception = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => CreateSut().GetCapabilitiesAsync(null, Cancel));

        Assert.Equal(RegistryClientErrorCodes.EmptyResponse, exception.Code);
        Assert.Equal("204", exception.Status);
    }

    [Fact]
    public async Task AnInvalidRegistryDocument_IsARegistryClientFailure()
    {
        answer = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{invalid") };

        var exception = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => CreateSut().GetRegistryAsync(null, Cancel));

        Assert.Equal(RegistryClientErrorCodes.InvalidResponse, exception.Code);
        Assert.Equal("200", exception.Status);
        Assert.IsType<System.Text.Json.JsonException>(exception.InnerException);
    }

    [Theory]
    [InlineData("registry", "other", "1.0")]
    [InlineData("capabilities", "kaleido-registry", "2.0")]
    [InlineData("availability", "kaleido-registry", "")]
    public async Task ARead_RejectsUnsupportedContracts(string read, string name, string version)
    {
        var contract = new RegistryContractDescriptor { Name = name, Version = version };
        answer = _ => read == "availability"
            ? Ok(Availability with { Contract = contract }, "\"revision\"")
            : Ok(Registry with { Contract = contract }, "\"revision\"");
        var sut = CreateSut();

        var exception = await Assert.ThrowsAsync<KaleidoRegistryClientException>(async () =>
        {
            switch (read)
            {
                case "registry":
                    await sut.GetRegistryAsync(null, Cancel);
                    break;
                case "capabilities":
                    await sut.GetCapabilitiesAsync(null, Cancel);
                    break;
                default:
                    await sut.GetAvailabilityAsync(null, Cancel);
                    break;
            }
        });

        Assert.Equal(RegistryClientErrorCodes.InvalidResponse, exception.Code);
        Assert.Equal("200", exception.Status);
    }

    [Theory]
    [InlineData("registry")]
    [InlineData("availability")]
    public async Task ARead_RejectsMissingContract(string read)
    {
        answer = _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(read == "registry" ? "{\"snapshot\":{},\"diagnostics\":{}}" : "{\"snapshot\":{},\"availabilityIntervalMilliseconds\":1000}"),
        };
        var sut = CreateSut();

        var exception = await Assert.ThrowsAsync<KaleidoRegistryClientException>(async () =>
        {
            if (read == "registry")
            {
                await sut.GetRegistryAsync(null, Cancel);
            }
            else
            {
                await sut.GetAvailabilityAsync(null, Cancel);
            }
        });

        Assert.Equal(RegistryClientErrorCodes.InvalidResponse, exception.Code);
    }

    [Theory]
    [InlineData("registration")]
    [InlineData("heartbeat")]
    public async Task AControlWrite_RejectsUnsupportedLeaseContract(string operation)
    {
        answer = _ => Ok(Lease with { Contract = V1 with { Version = "2.0" } }, "\"lease\"");
        var sut = CreateSut();

        var exception = await Assert.ThrowsAsync<KaleidoRegistryClientException>(async () =>
        {
            if (operation == "registration")
            {
                await sut.RegisterAsync(Registration, Cancel);
            }
            else
            {
                await sut.HeartbeatAsync(InstanceId, new RegistryHeartbeat { Contract = V1, Healthy = true }, Cancel);
            }
        });

        Assert.Equal(RegistryClientErrorCodes.InvalidResponse, exception.Code);
        Assert.Equal("200", exception.Status);
    }

    [Fact]
    public async Task ControlWrites_DoNotSendAnUnknownContract()
    {
        var sut = CreateSut();
        var unknown = V1 with { Version = "2.0" };

        await Assert.ThrowsAsync<ArgumentException>(() => sut.RegisterAsync(Registration with { Contract = unknown }, Cancel));
        await Assert.ThrowsAsync<ArgumentException>(() => sut.HeartbeatAsync(InstanceId, new RegistryHeartbeat { Contract = unknown, Healthy = true }, Cancel));

        Assert.Empty(requests);
    }

    [Fact]
    public async Task AnUnsolicited304_IsAnInvalidResponse()
    {
        answer = _ => new HttpResponseMessage(HttpStatusCode.NotModified);

        var exception = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => CreateSut().GetCapabilitiesAsync(null, Cancel));

        Assert.Equal(RegistryClientErrorCodes.InvalidResponse, exception.Code);
    }

    [Fact]
    public async Task A304_KeepsTheHeldETagEvenIfResponseAdvertisesAnother()
    {
        answer = _ => new HttpResponseMessage(HttpStatusCode.NotModified) { Headers = { ETag = new EntityTagHeaderValue("\"other\"") } };

        var result = await CreateSut().GetAvailabilityAsync("\"held\"", Cancel);

        Assert.True(result.NotModified);
        Assert.Null(result.Value);
        Assert.Equal("\"held\"", result.ETag);
    }

    [Fact]
    public async Task AnUnreachableRegistry_IsARegistryClientFailureWithoutATransportStatus()
    {
        answer = _ => throw new HttpRequestException("offline");

        var exception = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => CreateSut().GetAvailabilityAsync(null, Cancel));

        Assert.Equal(RegistryClientErrorCodes.RequestFailed, exception.Code);
        Assert.Null(exception.Status);
        Assert.IsType<HttpRequestException>(exception.InnerException);
    }

    [Fact]
    public async Task AFailedRegistryRead_ReportsItsStatus()
    {
        answer = _ => new HttpResponseMessage(HttpStatusCode.Forbidden);

        var exception = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => CreateSut().GetAvailabilityAsync(null, Cancel));

        Assert.Equal("403", exception.Status);
        Assert.Equal(RegistryClientErrorCodes.RequestFailed, exception.Code);
    }
}
