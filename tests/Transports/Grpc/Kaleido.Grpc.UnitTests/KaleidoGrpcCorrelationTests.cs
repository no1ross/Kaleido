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
    public void Read_UsesAmbientOrGeneratedRequestIdWhenForwardedMetadataIsUntrusted()
    {
        active.Setup(x => x.Current).Returns(new KaleidoCorrelationContext { RequestId = "ambient-id" });
        var sut = CreateSut();

        var ambient = sut.Read([], new ClaimsPrincipal(), fallbackRequestId: " ", trustIdentity: false);
        active.Setup(x => x.Current).Returns(new KaleidoCorrelationContext());
        var generated = sut.Read([], new ClaimsPrincipal(), fallbackRequestId: " ", trustIdentity: false);

        Assert.Equal("ambient-id", ambient.RequestId);
        Assert.True(Guid.TryParse(generated.RequestId, out _));
        Assert.Null(generated.CallerActor);
    }

    [Fact]
    public void Read_UsesAuthenticatedNameIdentifierAndAppidWithoutTrustingForgedActorMetadata()
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, "caller"),
            new Claim(ClaimTypes.Name, "Caller"),
            new Claim("appid", "approved-app"),
        ], "test"));
        var processId = Guid.NewGuid();
        var incoming = new Metadata
        {
            { KaleidoGrpcMetadataNames.ProcessId, processId.ToString("D") },
            { KaleidoGrpcMetadataNames.OriginTool, "form" },
            { KaleidoGrpcMetadataNames.CallingStep, "AnswerStep" },
        };

        var context = CreateSut().Read(incoming, principal, "generated", trustIdentity: true, processId);

        Assert.Equal("caller", context.CallerId);
        Assert.Equal("Caller", context.CallerName);
        Assert.Equal("approved-app", context.CallerActor);
        Assert.Equal("form", context.OriginTool);
        Assert.Equal("AnswerStep", context.CallingStepName);
        Assert.Equal(processId, context.ProcessId);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"sub\":42}")]
    public void Read_DoesNotTreatAnActorObjectWithoutAStringSubjectAsCallerIdentity(string actor)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("act", actor)], "test"));
        active.Setup(x => x.Current).Returns(new KaleidoCorrelationContext());

        var context = CreateSut().Read([], principal, "generated", trustIdentity: true);

        Assert.Equal(actor, context.CallerActor);
        Assert.Null(context.CallerId);
    }

    [Theory]
    [InlineData("azp")]
    [InlineData("appid")]
    [InlineData(null)]
    public void Read_UsesOnlyAuthenticatedApplicationClaimsForTheCallerActor(string? claim)
    {
        active.Setup(x => x.Current).Returns(new KaleidoCorrelationContext());
        var identity = new ClaimsIdentity(claim is null ? [] : [new Claim(claim, "approved-app")], "test");

        var context = CreateSut().Read([], new ClaimsPrincipal(identity), "generated", trustIdentity: true);

        Assert.Equal(claim is null ? null : "approved-app", context.CallerActor);
    }

    [Fact]
    public void Read_IgnoresAHostFallbackMadeOnlyOfStrippedCharacters()
    {
        active.Setup(x => x.Current).Returns(new KaleidoCorrelationContext { RequestId = "ambient-request" });

        var context = CreateSut().Read([], new ClaimsPrincipal(), "\u0001\u0080", trustIdentity: false);

        Assert.Equal("ambient-request", context.RequestId);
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
    public void Stamp_UsesExplicitProcessIdAndTruncatesLongValuesWithoutInventingHopIdentity()
    {
        var process = Guid.NewGuid();
        var explicitProcess = Guid.NewGuid();
        var current = new KaleidoCorrelationContext
        {
            RequestId = new string('r', 300),
            ProcessId = process,
            Origin = "\n",
            OriginTool = "form",
            CallingProcessorName = "forged-hop",
            CallingStepName = "forged-step",
        };

        var metadata = CreateSut().Stamp(current, localServiceName: "clinic", explicitProcess);

        Assert.Equal(new string('r', 256), Assert.Single(metadata, entry => entry.Key == KaleidoGrpcMetadataNames.RequestId).Value);
        Assert.Equal(explicitProcess.ToString("D"), Assert.Single(metadata, entry => entry.Key == KaleidoGrpcMetadataNames.ProcessId).Value);
        Assert.Contains(metadata, entry => entry.Key == KaleidoGrpcMetadataNames.OriginTool && entry.Value == "form");
        Assert.DoesNotContain(metadata, entry => entry.Key is KaleidoGrpcMetadataNames.Origin or KaleidoGrpcMetadataNames.CallingProcessor
            or KaleidoGrpcMetadataNames.CallingStep);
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
