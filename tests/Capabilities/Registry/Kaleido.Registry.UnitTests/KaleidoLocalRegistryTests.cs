using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;

namespace Kaleido.Registry.UnitTests;

public sealed class KaleidoLocalRegistryTests : Kaleido.UnitTests.SutFixture
{
    private static KaleidoLocalRegistry CreateSut(
        IEnumerable<IKaleidoV1LocalCapabilities>? capabilities = null,
        IRegistryV1DefinitionValidator? validator = null) =>
        new(capabilities ?? [], new KaleidoServiceOptions { ServiceName = "member", ServiceVersion = "2" },
            validator ?? Mock.Of<IRegistryV1DefinitionValidator>());

    [Fact]
    public void Service_WithNoCapabilities_HasConfiguredIdentityAndNoCapabilities()
    {
        var service = CreateSut().Service();

        Assert.Equal(("member", "2"), (service.Id.Name, service.Id.Version));
        Assert.Equal(RegistryAvailabilityNames.NotReported, service.Availability.Status);
        Assert.Empty(service.Processes);
        Assert.Empty(service.Queryables);
    }

    [Fact]
    public void Service_GroupsTheSameDefinitionsOnlyOnce()
    {
        var process = new ProcessDefinition { Id = "Review" };
        var queryable = new QueryableDefinition { Id = "Members" };
        var contributor = new Mock<IKaleidoV1LocalCapabilities>();
        contributor.Setup(x => x.Processes()).Returns([process]);
        contributor.Setup(x => x.Queryables()).Returns([queryable]);

        var validator = new Mock<IRegistryV1DefinitionValidator>();
        var local = CreateSut([contributor.Object], validator.Object);
        var service = local.Service();

        Assert.Same(service, local.Service());
        Assert.Same(process, Assert.Single(service.Processes));
        Assert.Same(queryable, Assert.Single(service.Queryables));
        contributor.Verify(x => x.Processes(), Times.Once);
        contributor.Verify(x => x.Queryables(), Times.Once);
        validator.Verify(x => x.Validate(service), Times.Once);
    }

    [Fact]
    public void Service_RejectsADefinitionTheValidatorCannotPublish()
    {
        var validator = new Mock<IRegistryV1DefinitionValidator>();
        validator.Setup(x => x.Validate(It.IsAny<ServiceDefinition>()))
            .Throws(new KaleidoConfigurationException(RegistryErrorCodes.InvalidRegistration, "Invalid V1 description."));

        Assert.Throws<KaleidoConfigurationException>(() => CreateSut(validator: validator.Object));
    }
}
