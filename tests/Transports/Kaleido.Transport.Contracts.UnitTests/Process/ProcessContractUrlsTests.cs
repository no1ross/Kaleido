namespace Kaleido.Transport.Contracts.Process.UnitTests;

public sealed class ProcessContractUrlsTests : Kaleido.UnitTests.SutFixture
{
    [Fact]
    public void ProcessesPrefix_IsServiceLocal() =>
        Assert.Equal("/processes", ProcessContractUrls.ProcessesPrefix);

    [Fact]
    public void LocalRoutes_DoNotDependOnServiceIdentity()
    {
        var processId = Guid.NewGuid();

        Assert.Equal("/processes/steps/Approve", ProcessContractUrls.ExecuteStep("Approve"));
        Assert.Equal("/processes/execute", ProcessContractUrls.Execute());
        Assert.Equal($"/processes/{processId}", ProcessContractUrls.ProcessState(processId));
        Assert.Equal("/processes/{processId}", ProcessContractUrls.ProcessStateTemplate());
    }
}
