using Kaleido.Exceptions;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Process.Grpc.Server.UnitTests;

public sealed class ProcessGrpcServerServiceCollectionExtensionsTests : SutFixture
{
    [Fact]
    public void AddProcessGrpcServer_RequiresAnInstalledNeutralRuntimeAndServer()
    {
        var services = new ServiceCollection();
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);

        var failure = Assert.Throws<KaleidoConfigurationException>(() => builder.Object.AddProcessGrpcServer());

        Assert.Equal(ProcessorErrorCodes.InvalidRegistration, failure.Code);
        Assert.DoesNotContain(services, entry => entry.ServiceType == typeof(IProcessGrpcIdempotency));
    }
}
