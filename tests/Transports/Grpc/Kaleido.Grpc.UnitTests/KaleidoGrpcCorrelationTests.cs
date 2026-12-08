using System.Security.Claims;
using Grpc.Core;
using Kaleido.Exceptions;
using Kaleido.Observability;

namespace Kaleido.Grpc.UnitTests;

public sealed class KaleidoGrpcCorrelationTests : SutFixture
{
    private readonly Mock<IKaleidoCorrelationContextAccessor> active = new();

    private KaleidoGrpcCorrelation CreateSut() => new(active.Object);

    [Fact]
    public void Read_TrustsOnlyAuthenticatedPrincipalForCallerAndBoundedMetadataForCorrelation()
    {
        active.Setup(x => x.Current).Returns(new KaleidoCorrelationContext());
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim("sub", "alice"), new Claim("act", "{\"sub\":\"gateway\"}"),
        ], "test"));
        var processId = Guid.NewGuid();
        var headers = new Metadata
        {
            { KaleidoGrpcMetadataNames.RequestId, "origin-request" },
            { KaleidoGrpcMetadataNames.ProcessId, processId.ToString("D") },
            { KaleidoGrpcMetadataNames.Origin, "mcp" },
            { KaleidoGrpcMetadataNames.CallingProcessor, "intake" },
        };

        var context = CreateSut().Read(headers, principal, "generated", trustIdentity: true, processId);
        var untrusted = CreateSut().Read(headers, new ClaimsPrincipal(), "generated", trustIdentity: false);

        Assert.Equal("origin-request", context.RequestId);
        Assert.Equal(processId, context.ProcessId);
        Assert.Equal("mcp", context.Origin);
        Assert.Equal("intake", context.CallingProcessorName);
        Assert.Equal("alice", context.CallerId);
        Assert.Equal("gateway", context.CallerActor);
        Assert.Equal("generated", untrusted.RequestId);
        Assert.Null(untrusted.CallerId);
        Assert.Null(untrusted.Origin);
    }

    [Fact]
    public void Stamp_DropsInboundHopIdentityAndBoundsForwardedMetadata()
    {
        var current = new KaleidoCorrelationContext
        {
            RequestId = "origin-request\nforged",
            ProcessId = Guid.NewGuid(),
            Origin = "mcp",
            CallingProcessorName = "old-hop",
            CallingStepName = "old-step",
            ExecutingStepName = "ReviewOrderStep",
        };
        var headers = CreateSut().Stamp(current, "clinic");

        Assert.Contains(headers, entry => entry.Key == KaleidoGrpcMetadataNames.RequestId && entry.Value == "origin-requestforged");
        Assert.Contains(headers, entry => entry.Key == KaleidoGrpcMetadataNames.ProcessId);
        Assert.Contains(headers, entry => entry.Key == KaleidoGrpcMetadataNames.CallingProcessor && entry.Value == "clinic");
        Assert.Contains(headers, entry => entry.Key == KaleidoGrpcMetadataNames.CallingStep && entry.Value == "ReviewOrderStep");
        Assert.DoesNotContain(headers, entry => entry.Value is "old-hop" or "old-step");
    }

    [Fact]
    public void Read_RejectsDuplicateProcessIdMetadataInsteadOfChoosingOne()
    {
        var id = Guid.NewGuid().ToString("D");
        var headers = new Metadata
        {
            { KaleidoGrpcMetadataNames.ProcessId, id },
            { KaleidoGrpcMetadataNames.ProcessId, id },
        };

        var failure = Assert.Throws<KaleidoValidationException>(() => CreateSut().Read(headers, new ClaimsPrincipal(),
            "generated", trustIdentity: false));

        Assert.Equal(GrpcCorrelationErrorCodes.InvalidMetadata, failure.Code);
    }

    [Fact]
    public void Read_RejectsMetadataForADifferentValidatedProcess()
    {
        var metadata = new Metadata { { KaleidoGrpcMetadataNames.ProcessId, Guid.NewGuid().ToString("D") } };

        var failure = Assert.Throws<KaleidoValidationException>(() => CreateSut().Read(metadata,
            new ClaimsPrincipal(), "generated", trustIdentity: false, explicitProcessId: Guid.NewGuid()));

        Assert.Equal(GrpcCorrelationErrorCodes.InvalidMetadata, failure.Code);
    }

    [Theory]
    [InlineData("gateway", "gateway")]
    [InlineData("{not-json", "{not-json")]
    public void Read_DerivesAnAuthenticatedActorEvenWhenTheActorClaimIsNotJson(string claim, string expected)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("act", claim)], "test"));
        active.Setup(x => x.Current).Returns(new KaleidoCorrelationContext());

        var context = CreateSut().Read([], principal, "generated", trustIdentity: true);

        Assert.Equal(expected, context.CallerActor);
    }

    [Fact]
    public void Read_RejectsConflictingProcessMetadataWithoutEchoingRawValues()
    {
        var headers = new Metadata { { KaleidoGrpcMetadataNames.ProcessId, "private-invalid" } };
        var failure = Assert.Throws<KaleidoValidationException>(() => CreateSut().Read(headers, new ClaimsPrincipal(),
            "generated", trustIdentity: false));

        Assert.Equal(GrpcCorrelationErrorCodes.InvalidMetadata, failure.Code);
        Assert.DoesNotContain("private", failure.Message, StringComparison.Ordinal);
    }
}
