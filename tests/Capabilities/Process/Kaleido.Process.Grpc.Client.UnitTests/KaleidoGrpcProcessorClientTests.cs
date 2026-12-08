using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;
using Kaleido.Grpc;
using Kaleido.Grpc.Client;
using Kaleido.Observability;

namespace Kaleido.Process.Grpc.Client.UnitTests;

public sealed class KaleidoGrpcProcessorClientTests : SutFixture
{
    private readonly Mock<IKaleidoRegistryTargetResolver> targets = new();
    private readonly Mock<IKaleidoGrpcCredentialStamper> credentials = new();
    private readonly Mock<IKaleidoGrpcChannelPool> pool = new();
    private readonly Mock<IKaleidoGrpcResilience> resilience = new();

    private KaleidoGrpcProcessorClient CreateSut() => new("clinic", "1", targets.Object,
        new ProcessGrpcChannelFactory(Gateway: null), pool.Object, resilience.Object, credentials.Object, Mock.Of<IProcessV1ProtoMapper>(), Mock.Of<IKaleidoCorrelationContextAccessor>(),
        Mock.Of<IKaleidoGrpcCorrelation>(), new KaleidoServiceOptions { ServiceName = "consumer", ServiceVersion = "1" });

    [Fact]
    public async Task ExecuteAsync_RejectsAnHttpOnlyProcessBeforeSendingCallerCredentials()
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
                Processes = [new ProcessDefinition { Id = "clinic", Bindings = [new BindingDefinition
                {
                    Transport = "http", Operation = "execute",
                    Http = new HttpBindingDefinition { Method = "POST", Path = "/processes/execute" },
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

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => CreateSut().ExecuteAsync(new ProcessRequest
        {
            Processor = new ProcessorRequest { Steps = new Dictionary<string, object?>() },
        }, "one-call", TestContext.Current.CancellationToken));

        Assert.Equal(RegistryClientErrorCodes.RouteUnavailable, failure.Code);
        credentials.VerifyNoOtherCalls();
        pool.VerifyNoOtherCalls();
        resilience.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ExecuteAsync_RejectsInvalidKeysBeforeResolvingATarget()
    {
        await Assert.ThrowsAsync<KaleidoValidationException>(() => CreateSut().ExecuteAsync(new ProcessRequest
        {
            Processor = new ProcessorRequest { Steps = new Dictionary<string, object?>() },
        }, " ", TestContext.Current.CancellationToken));

        targets.VerifyNoOtherCalls();
    }
}
