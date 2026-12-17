using Microsoft.AspNetCore.Builder;

namespace Kaleido.Registry.Router.UnitTests;

public sealed class KaleidoRegistryRouterEndpointRouteBuilderExtensionsTests : SutFixture
{
    [Fact]
    public async Task MapKaleidoRegistryRouter_RequiresExplicitCombinedRegistration()
    {
        var builder = WebApplication.CreateBuilder();
        await using var app = builder.Build();

        var error = Assert.Throws<KaleidoConfigurationException>(app.MapKaleidoRegistryRouter);

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, error.Code);
    }

}
