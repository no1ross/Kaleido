using System.Text.Json;

namespace Kaleido.Process.Grpc.UnitTests;

public sealed class ProcessGrpcJsonOptionsTests : SutFixture
{
    [Fact]
    public void Options_SerializeDynamicEnumValuesLikeTheExistingHttpAdapter()
    {
        var json = JsonSerializer.Serialize(new { State = ProcessExecutionState.Complete }, ProcessGrpcJsonOptions.Options);

        Assert.Equal("{\"state\":\"complete\"}", json);
    }
}
