using Kaleido.Contracts.Registry.V1;
using Kaleido.Grpc;
using Kaleido.Grpc.Client;
using Kaleido.Observability;

namespace Kaleido.Queryable.Grpc.Client.UnitTests;

public sealed class KaleidoGrpcQueryableClientTests : SutFixture
{
    private readonly Mock<IKaleidoRegistryTargetResolver> targets = new();
    private readonly Mock<IKaleidoGrpcCredentialStamper> credentials = new();
    private readonly Mock<IQueryableGrpcWireMapper> mapper = new();
    private readonly Mock<IKaleidoGrpcChannelPool> pool = new();
    private readonly Mock<IKaleidoGrpcResilience> resilience = new();

    private KaleidoGrpcQueryableClient CreateSut() => new("clinic", "1", targets.Object,
        new QueryableGrpcChannelFactory(Gateway: null), pool.Object, resilience.Object, credentials.Object, mapper.Object, Mock.Of<IKaleidoCorrelationContextAccessor>(),
        Mock.Of<IKaleidoGrpcCorrelation>(), new KaleidoServiceOptions { ServiceName = "consumer", ServiceVersion = "1" });

    [Fact]
    public async Task QuerySourceAsync_RejectsHttpOnlyPublicationBeforeSendingGrpcCredentials()
    {
        var service = new ServiceReference { Name = "clinic", Version = "1" };
        var document = new RegistryDocument
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
            Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.UnixEpoch },
            Diagnostics = new RegistryDiagnostics(),
            Services = [new ServiceDefinition
            {
                Id = service,
                Availability = new AvailabilityDefinition { Status = "available" },
                Queryables = [new QueryableDefinition { Id = "catalog", Bindings = [new BindingDefinition
                {
                    Transport = "http", Operation = "query",
                    Http = new HttpBindingDefinition { Method = "POST", Path = "/queryable/catalog/query" },
                }] }],
            }],
        };
        var target = new KaleidoRegistryTarget(document, new RegistryServiceAvailability
        {
            Service = service,
            Availability = new AvailabilityDefinition { Status = "available" },
        }, new TransportRouteDefinition { Transport = "grpc" }, new Uri("https://clinic.internal/"));
        targets.Setup(x => x.ResolveAsync("clinic", "1", It.IsAny<IReadOnlyCollection<string>>(),
            It.IsAny<CancellationToken>())).ReturnsAsync(target);

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() =>
            CreateSut().QuerySourceAsync<Row>("catalog", new QueryRequest(), TestContext.Current.CancellationToken));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, failure.Code);
        credentials.VerifyNoOtherCalls();
        pool.VerifyNoOtherCalls();
        resilience.VerifyNoOtherCalls();
    }

    private sealed record Row(string Name);
}
