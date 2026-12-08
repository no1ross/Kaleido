using Grpc.Net.Client;
using Kaleido.Grpc.Client;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Registry.Client;

namespace Kaleido.Registry.Grpc.Client.UnitTests;

public sealed class KaleidoGrpcRegistryClientTests : SutFixture
{
    private static KaleidoGrpcRegistryClient CreateSut(GrpcChannel channel) => new(channel,
        Mock.Of<IKaleidoGrpcCredentialStamper>(), Mock.Of<IKaleidoGrpcResilience>(),
        new RegistryGrpcGatewayOrigin(new Uri("https://localhost")));

    [Fact]
    public async Task GetCapabilitiesAsync_RejectsAnInvalidWeakRevisionBeforeSendingCredentials()
    {
        using var channel = GrpcChannel.ForAddress("https://localhost");

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => CreateSut(channel)
            .GetCapabilitiesAsync("\"strong-revision\"", TestContext.Current.CancellationToken));

        Assert.Equal(RegistryClientErrorCodes.InvalidResponse, failure.Code);
    }

    [Fact]
    public async Task RegisterAsync_RejectsAnUnsupportedContractBeforeTheNetwork()
    {
        using var channel = GrpcChannel.ForAddress("https://localhost");
        var sut = CreateSut(channel);
        var invalid = new RegistryRegistration
        {
            Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = "2.0" },
            Service = new ServiceReference { Name = "clinic", Version = "1" },
            BuildVersion = "1.0.0",
            InstanceId = Guid.NewGuid(),
        };

        var failure = await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => sut.RegisterAsync(invalid, TestContext.Current.CancellationToken));

        Assert.Equal(RegistryClientErrorCodes.InvalidResponse, failure.Code);
    }
}
