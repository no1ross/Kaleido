using Grpc.Net.Client;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Grpc;
using Kaleido.Grpc.Client;
using Kaleido.Observability;
using ProtoQueryable = Kaleido.Queryable.Grpc.V1.KaleidoQueryable;

namespace Kaleido.Queryable.Grpc.Client.UnitTests;

public sealed class KaleidoGrpcQueryableClientTests : SutFixture
{
    private readonly Mock<IKaleidoRegistryTargetResolver> targets = new();
    private readonly Mock<IKaleidoGrpcCredentialStamper> credentials = new();
    private readonly Mock<IQueryableGrpcWireMapper> mapper = new();
    private readonly Mock<IKaleidoGrpcChannelPool> pool = new();
    private readonly Mock<IKaleidoGrpcResilience> resilience = new();
    private readonly Mock<IKaleidoGrpcCorrelation> grpcCorrelation = new();
    private static readonly Uri DirectOrigin = new("https://clinic.internal/");
    private static readonly Uri Gateway = new("https://gateway.internal/");
    private static readonly string Service = ProtoQueryable.Descriptor.FullName;

    private KaleidoGrpcQueryableClient CreateSut(Uri? gateway = null) => new("clinic", "1", targets.Object,
        new QueryableGrpcChannelFactory(gateway), pool.Object, resilience.Object, credentials.Object, mapper.Object,
        Mock.Of<IKaleidoCorrelationContextAccessor>(), grpcCorrelation.Object,
        new KaleidoServiceOptions { ServiceName = "consumer", ServiceVersion = "1" });

    [Fact]
    public async Task QuerySourceAsync_RejectsHttpOnlyPublicationBeforeSendingGrpcCredentials()
    {
        SetupTarget(sources: [Source(bindings: [new BindingDefinition
        {
            Transport = "http", Operation = "query",
            Http = new HttpBindingDefinition { Method = "POST", Path = "/queryable/catalog/query" },
        }])]);

        await AssertRouteUnavailableAsync(() => CreateSut().QuerySourceAsync<Row>("catalog", new QueryRequest(),
            TestContext.Current.CancellationToken));
        VerifyNoOutboundCalls();
    }

    [Theory]
    [InlineData("", false)]
    [InlineData(" ", false)]
    [InlineData("", true)]
    [InlineData(" ", true)]
    public async Task QueryAsync_RejectsBlankSourceOrViewBeforeTargetResolution(string value, bool view)
    {
        if (view)
        {
            await Assert.ThrowsAsync<ArgumentException>(() => CreateSut().QueryViewAsync<object, Row>("catalog", value,
                new QueryRequest<object>(null), TestContext.Current.CancellationToken));
        }
        else
        {
            await Assert.ThrowsAsync<ArgumentException>(() => CreateSut().QuerySourceAsync<Row>(value, new QueryRequest(),
                TestContext.Current.CancellationToken));
        }
        targets.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("http", false)]
    [InlineData("grpc", true)]
    public async Task QuerySourceAsync_RejectsNonGrpcOrHttpShapedRoute(string transport, bool httpDetails)
    {
        SetupTarget(transport: new TransportRouteDefinition
        {
            Transport = transport,
            Http = httpDetails ? new HttpRouteDefinition { BasePath = "/" } : null,
        });

        await AssertRouteUnavailableAsync(() => CreateSut().QuerySourceAsync<Row>("catalog", new QueryRequest(),
            TestContext.Current.CancellationToken));
        VerifyNoOutboundCalls();
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("wrong-version")]
    public async Task QuerySourceAsync_RejectsMissingAmbiguousOrUnpinnedService(string variant)
    {
        var service = PublishedService();
        SetupTarget(services: variant switch
        {
            "missing" => [],
            "duplicate" => [service, service],
            _ => [service],
        }, resolvedVersion: variant == "wrong-version" ? "2" : "1");

        await AssertRouteUnavailableAsync(() => CreateSut().QuerySourceAsync<Row>("catalog", new QueryRequest(),
            TestContext.Current.CancellationToken));
        VerifyNoOutboundCalls();
    }

    [Fact]
    public async Task QuerySourceAsync_RejectsUnexpectedVersionEvenWhenTheRegistryMatchesItsTarget()
    {
        var service = PublishedService() with { Id = new ServiceReference { Name = "clinic", Version = "2" } };
        SetupTarget(services: [service], resolvedVersion: "2");

        await AssertRouteUnavailableAsync(() => CreateSut().QuerySourceAsync<Row>("catalog", new QueryRequest(),
            TestContext.Current.CancellationToken));

        VerifyNoOutboundCalls();
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    public async Task QuerySourceAsync_RejectsMissingOrAmbiguousSource(string variant)
    {
        var source = Source();
        SetupTarget(sources: variant == "missing" ? [] : [source, source]);

        await AssertRouteUnavailableAsync(() => CreateSut().QuerySourceAsync<Row>("catalog", new QueryRequest(),
            TestContext.Current.CancellationToken));
        VerifyNoOutboundCalls();
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    public async Task QueryViewAsync_RejectsMissingOrAmbiguousView(string variant)
    {
        var view = View();
        SetupTarget(sources: [Source(views: variant == "missing" ? [] : [view, view])]);

        await AssertRouteUnavailableAsync(() => CreateSut().QueryViewAsync<object, Row>("catalog", "grid",
            new QueryRequest<object>(null), TestContext.Current.CancellationToken));
        VerifyNoOutboundCalls();
    }

    [Theory]
    [InlineData("missing", false)]
    [InlineData("duplicate", false)]
    [InlineData("http-details", false)]
    [InlineData("missing-grpc", false)]
    [InlineData("wrong-service", false)]
    [InlineData("wrong-method", false)]
    [InlineData("wrong-operation", false)]
    [InlineData("wrong-transport", false)]
    [InlineData("missing", true)]
    [InlineData("duplicate", true)]
    [InlineData("http-details", true)]
    [InlineData("missing-grpc", true)]
    [InlineData("wrong-service", true)]
    [InlineData("wrong-method", true)]
    [InlineData("wrong-operation", true)]
    [InlineData("wrong-transport", true)]
    public async Task QueryOperations_RejectMalformedOrAmbiguousBindingsBeforeCredentials(string variant, bool view)
    {
        var binding = GrpcBinding() with
        {
            Transport = variant == "wrong-transport" ? "http" : "grpc",
            Operation = variant == "wrong-operation" ? "execute" : "query",
            Http = variant == "http-details" ? new HttpBindingDefinition { Method = "POST", Path = "/invalid" } : null,
            Grpc = variant switch
            {
                "missing-grpc" => null,
                "wrong-service" => new GrpcBindingDefinition { Service = "wrong.Service", Method = "Query" },
                "wrong-method" => new GrpcBindingDefinition { Service = Service, Method = "Other" },
                _ => new GrpcBindingDefinition { Service = Service, Method = "Query" },
            },
        };
        IReadOnlyList<BindingDefinition> bindings = variant switch
        {
            "missing" => [],
            "duplicate" => [binding, binding],
            _ => [binding],
        };
        SetupTarget(sources: [view ? Source(views: [View(bindings)]) : Source(bindings: bindings)]);

        if (view)
        {
            await AssertRouteUnavailableAsync(() => CreateSut().QueryViewAsync<object, Row>("catalog", "grid",
                new QueryRequest<object>(null), TestContext.Current.CancellationToken));
        }
        else
        {
            await AssertRouteUnavailableAsync(() => CreateSut().QuerySourceAsync<Row>("catalog", new QueryRequest(),
                TestContext.Current.CancellationToken));
        }
        VerifyNoOutboundCalls();
    }

    [Fact]
    public async Task QuerySourceAsync_RejectsCentralTargetWithoutGatewayBeforeMappingOrCredentials()
    {
        SetupTarget(central: true);

        await AssertRouteUnavailableAsync(() => CreateSut().QuerySourceAsync<Row>("catalog", new QueryRequest(),
            TestContext.Current.CancellationToken));
        VerifyNoOutboundCalls();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task QueryAsync_UsesPublishedBindingAndApprovedDirectOrGatewayOrigin(bool central, bool view)
    {
        SetupTarget(central: central);
        var origin = central ? Gateway : DirectOrigin;
        var request = new QueryRequest<object>(new object());
        var viewId = view ? "grid" : null;
        var wire = new QueryRequestV1 { Source = "catalog", View = viewId ?? string.Empty };
        var reply = new QueryReplyV1();
        var result = new QueryResult<Row>(1, 0, 10, [new Row("record")]);
        var headers = new global::Grpc.Core.Metadata();
        mapper.Setup(x => x.ToWire("catalog", viewId, request)).Returns(wire);
        mapper.Setup(x => x.FromWire<Row>(reply)).Returns(result);
        credentials.Setup(x => x.ForCallerAsync(TestContext.Current.CancellationToken)).ReturnsAsync(headers);
        grpcCorrelation.Setup(x => x.Stamp(It.IsAny<KaleidoCorrelationContext>(), "consumer", null))
            .Returns(new global::Grpc.Core.Metadata { { KaleidoGrpcMetadataNames.RequestId, "request" } });
        using var channel = GrpcChannel.ForAddress(origin);
        pool.Setup(x => x.ForOrigin(origin)).Returns(channel);
        resilience.Setup(x => x.ExecuteAsync(It.IsAny<Func<CancellationToken, Task<QueryReplyV1>>>(), "clinic", "1",
            origin, false, null, TestContext.Current.CancellationToken)).ReturnsAsync(reply);

        var sut = CreateSut(central ? Gateway : null);
        var actual = view
            ? await sut.QueryViewAsync<object, Row>("catalog", "grid", request, TestContext.Current.CancellationToken)
            : await sut.QuerySourceAsync<object, Row>("catalog", request, TestContext.Current.CancellationToken);

        Assert.Same(result, actual);
        mapper.Verify(x => x.ToWire("catalog", viewId, request), Times.Once);
        credentials.Verify(x => x.ForCallerAsync(TestContext.Current.CancellationToken), Times.Once);
        pool.Verify(x => x.ForOrigin(origin), Times.Once);
        resilience.Verify(x => x.ExecuteAsync(It.IsAny<Func<CancellationToken, Task<QueryReplyV1>>>(), "clinic", "1",
            origin, false, null, TestContext.Current.CancellationToken), Times.Once);
        Assert.Equal(central ? "clinic" : null, headers.GetValue(KaleidoGrpcMetadataNames.TargetService));
        Assert.Equal(central ? "1" : null, headers.GetValue(KaleidoGrpcMetadataNames.TargetVersion));
        Assert.Equal("request", headers.GetValue(KaleidoGrpcMetadataNames.RequestId));
    }

    private void SetupTarget(IReadOnlyList<QueryableDefinition>? sources = null, IReadOnlyList<ServiceDefinition>? services = null,
        TransportRouteDefinition? transport = null, string resolvedVersion = "1", bool central = false)
    {
        var service = new ServiceReference { Name = "clinic", Version = resolvedVersion };
        var document = new RegistryDocument
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.UnixEpoch },
            Diagnostics = new RegistryDiagnostics(),
            Services = services ?? [PublishedService(sources)],
        };
        var target = new KaleidoRegistryTarget(document, new RegistryServiceAvailability
        {
            Service = service,
            Availability = new AvailabilityDefinition { Status = "available" },
        }, transport ?? new TransportRouteDefinition { Transport = "grpc" }, central ? null : DirectOrigin);
        targets.Setup(x => x.ResolveAsync("clinic", "1", It.Is<IReadOnlyCollection<string>>(t => t.Contains("grpc")),
            It.IsAny<CancellationToken>())).ReturnsAsync(target);
    }

    private static ServiceDefinition PublishedService(IReadOnlyList<QueryableDefinition>? sources = null) => new()
    {
        Id = new ServiceReference { Name = "clinic", Version = "1" },
        Availability = new AvailabilityDefinition { Status = "available" },
        Queryables = sources ?? [Source()],
    };

    private static QueryableDefinition Source(IReadOnlyList<BindingDefinition>? bindings = null, IReadOnlyList<QueryableViewDefinition>? views = null) => new()
    {
        Id = "catalog",
        Bindings = bindings ?? [GrpcBinding()],
        Views = views ?? [View()],
    };

    private static QueryableViewDefinition View(IReadOnlyList<BindingDefinition>? bindings = null) => new()
    {
        Id = "grid",
        Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "object" } },
        Bindings = bindings ?? [GrpcBinding()],
    };

    private static BindingDefinition GrpcBinding() => new()
    {
        Transport = "grpc",
        Operation = "query",
        Grpc = new GrpcBindingDefinition { Service = Service, Method = "Query" },
    };

    private static async Task AssertRouteUnavailableAsync(Func<Task> action)
    {
        var error = await Assert.ThrowsAsync<KaleidoRegistryClientException>(action);
        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, error.Code);
    }

    private void VerifyNoOutboundCalls()
    {
        mapper.VerifyNoOtherCalls();
        credentials.VerifyNoOtherCalls();
        grpcCorrelation.VerifyNoOtherCalls();
        pool.VerifyNoOtherCalls();
        resilience.VerifyNoOtherCalls();
    }

    private sealed record Row(string Name);
}
