using Microsoft.AspNetCore.Builder;

namespace Kaleido.Registry.Http.Server.UnitTests;

public sealed class KaleidoLocalRegistryEndpointRouteBuilderExtensionsTests : SutFixture
{
    [Fact]
    public async Task MappingWithoutLocalRegistration_RejectsTheHost()
    {
        await using var app = WebApplication.CreateBuilder().Build();

        var failure = Assert.Throws<KaleidoConfigurationException>(app.MapKaleidoLocalRegistry);

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
    }
}
