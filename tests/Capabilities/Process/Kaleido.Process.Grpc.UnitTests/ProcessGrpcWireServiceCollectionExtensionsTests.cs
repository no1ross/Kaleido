using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Process.Grpc.UnitTests;

public sealed class ProcessGrpcWireServiceCollectionExtensionsTests : SutFixture
{
    [Fact]
    public void AddProcessGrpcWire_RegistersTheRealV1MapperExactlyOnce()
    {
        var services = new ServiceCollection();
        var builder = new Mock<IKaleidoBuilder>();
        builder.Setup(x => x.Services).Returns(services);

        Assert.Same(builder.Object, builder.Object.AddProcessGrpcWire());
        builder.Object.AddProcessGrpcWire();

        Assert.Single(services, entry => entry.ServiceType == typeof(IProcessV1ProtoMapper)
            && entry.ImplementationType == typeof(ProcessV1ProtoMapper));
    }
}
