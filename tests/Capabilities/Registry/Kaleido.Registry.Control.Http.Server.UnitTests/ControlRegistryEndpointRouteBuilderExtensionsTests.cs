using System.Reflection;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Hosting.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Kaleido.Registry.Control.Http.Server.UnitTests;

// Mapping the control registry; what each endpoint answers is the functional tests' (ControlRegistryTests).
public sealed class ControlRegistryEndpointRouteBuilderExtensionsTests
    : SutFixture
{
    private static WebApplication CreateEndpoints(bool options = true, bool store = true)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddRouting();
        builder.Services.AddSingleton(new KaleidoServiceOptions { ServiceName = "registry" });

        if (options)
        {
            builder.Services.AddSingleton(new KaleidoRegistryOptions { HeartbeatInterval = TimeSpan.FromSeconds(5) });
        }

        if (store)
        {
            builder.Services.AddScoped(_ => Mock.Of<IKaleidoRegistryStore>());
        }

        return builder.Build();
    }

    [Fact]
    public void MapCentralRegistry_WithoutAuthorityRegistration_FailsBeforeMapping()
    {
        using var app = WebApplication.CreateBuilder().Build();

        var error = Assert.Throws<KaleidoConfigurationException>(app.MapKaleido().MapCentralRegistry);

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, error.Code);
        Assert.Empty(((IEndpointRouteBuilder)app).DataSources.SelectMany(x => x.Endpoints));
    }

    [Fact]
    public void ComposedServiceRoot_CannotAlsoMapTheCentralAuthority()
    {
        var host = WebApplication.CreateBuilder();
        host.Services.AddKaleido(host.Configuration, new()
        {
            ServiceName = "member",
            ServiceVersion = "2",
            Assemblies = [typeof(ControlRegistryEndpointRouteBuilderExtensionsTests).Assembly],
            TypeFilter = _ => false,
        }).AddHttpHosting(new() { Server = new() { AuthorizationMode = Kaleido.Server.KaleidoAuthorizationMode.None } });
        using var app = host.Build();
        var local = app.MapKaleido();

        var failure = Assert.Throws<KaleidoConfigurationException>(local.MapCentralRegistry);

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, failure.Code);
    }

    [Fact]
    public void MapCentralRegistry_WhenBuilderIsNull_Throws()
    {
        var method = Assert.IsAssignableFrom<MethodInfo>(typeof(ControlRegistryEndpointRouteBuilderExtensions)
            .GetMethod(nameof(ControlRegistryEndpointRouteBuilderExtensions.MapCentralRegistry), [typeof(IKaleidoHttpEndpointBuilder)]));

        var error = Assert.Throws<TargetInvocationException>(() => method.Invoke(null, [null]));

        Assert.IsType<ArgumentNullException>(error.InnerException);
    }

    [Fact]
    public void Map_WithoutAddControlRegistry_IsAConfigurationError()
    {
        var exception = Assert.Throws<KaleidoConfigurationException>(() => CreateEndpoints(options: false).MapKaleidoControlRegistry());

        Assert.Equal(ConfigurationErrorCodes.InvalidOptions, exception.Code);
    }

    // The registry's state is chosen explicitly, as every Kaleido store (ADR 0028).
    [Fact]
    public void Map_WithoutAStore_IsAConfigurationError()
    {
        var exception = Assert.Throws<KaleidoConfigurationException>(() => CreateEndpoints(store: false).MapKaleidoControlRegistry());

        Assert.Equal(ConfigurationErrorCodes.StoresNotChosen, exception.Code);
        Assert.Contains("AddInMemoryRegistryStore()", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Map_MapsRegistration_Heartbeat_Deregistration_AndTheReads()
    {
        var app = CreateEndpoints();

        app.MapKaleidoControlRegistry();

        var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(x => x.Endpoints).OfType<RouteEndpoint>()
            .Select(x => (x.RoutePattern.RawText, x.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods.Single()))
            .ToList();
        Assert.Equal(
            [("/registry/instances", "POST"), ("/registry/instances/{instanceId:guid}/heartbeat", "PUT"), ("/registry/instances/{instanceId:guid}", "DELETE"), ("/registry/", "GET"), ("/registry/status", "GET"), ("/registry/availability", "GET"), ("/registry/capabilities", "GET")],
            routes);
    }

    [Fact]
    public void Map_WhenEndpointsIsNull_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => ControlRegistryEndpointRouteBuilderExtensions.MapKaleidoControlRegistry(null!));
    }

    [Fact]
    public void RegistryResult_UsesSnapshotRevisionForWeakPrivateEtagAndNotModified()
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.IfNoneMatch = "W/\"caller-revision\"";
        var document = CreateDocument();

        var result = context.RegistryResult(document, TimeSpan.FromSeconds(5));

        Assert.Equal(StatusCodes.Status304NotModified, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal("W/\"caller-revision\"", context.Response.Headers.ETag);
        Assert.Equal("private, max-age=5", context.Response.Headers.CacheControl);
    }

    [Fact]
    public void RegistryResult_StrictPartialReturnsDocumentEvenWhenEtagMatches()
    {
        var context = new DefaultHttpContext();
        context.Request.QueryString = new QueryString("?strict");
        context.Request.Headers.IfNoneMatch = "W/\"caller-revision\"";
        var original = CreateDocument();
        var document = original with { Snapshot = original.Snapshot with { Partial = true } };

        var result = context.RegistryResult(document, TimeSpan.FromSeconds(5));

        Assert.Equal(StatusCodes.Status502BadGateway, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Same(document, Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
    }

    [Fact]
    public void RegistryResult_CompleteStrictReadReturnsThePrivateUncachedDocument()
    {
        var context = new DefaultHttpContext();
        context.Request.QueryString = new QueryString("?strict");
        var document = CreateDocument();

        var result = context.RegistryResult(document, cacheTtl: null);

        Assert.Equal(StatusCodes.Status200OK, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Same(document, Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
        Assert.Equal("private, no-cache", context.Response.Headers.CacheControl);
        Assert.Equal("W/\"caller-revision\"", context.Response.Headers.ETag);
    }

    [Fact]
    public void RegistryResult_WildcardIfNoneMatch_AnswersNotModifiedForTheSameCallerView()
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.IfNoneMatch = "*";

        var result = context.RegistryResult(CreateDocument(), cacheTtl: null);

        Assert.Equal(StatusCodes.Status304NotModified, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal("private, no-cache", context.Response.Headers.CacheControl);
    }

    private static RegistryDocument CreateDocument() => new()
    {
        Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
        Snapshot = new RegistrySnapshot { GeneratedAt = DateTimeOffset.UnixEpoch, Revision = "caller-revision" },
        Diagnostics = new RegistryDiagnostics(),
    };

    public static TheoryData<string, Type?, string> Descriptions() => new()
    {
        { ControlRegistryEndpointNames.Register, typeof(RegistryRegistration), "200 RegistryLease, 400 RegistryErrorResponse, 403 RegistryErrorResponse, 415, 500" },
        { ControlRegistryEndpointNames.Heartbeat, typeof(RegistryHeartbeat), "200 RegistryLease, 400 RegistryErrorResponse, 403 RegistryErrorResponse, 404 RegistryErrorResponse, 415, 500" },
        { ControlRegistryEndpointNames.Deregister, null, "204, 403 RegistryErrorResponse, 404 RegistryErrorResponse, 500" },
        { ControlRegistryEndpointNames.Read, null, "200 RegistryDocument, 304, 406 RegistryErrorResponse, 500, 502 RegistryDocument" },
        { ControlRegistryEndpointNames.Status, null, "200 RegistryStatusDocument, 304, 403 RegistryErrorResponse, 406 RegistryErrorResponse, 500" },
        { ControlRegistryEndpointNames.Availability, null, "200 RegistryAvailabilityDocument, 304, 403 RegistryErrorResponse, 406 RegistryErrorResponse, 500" },
        { ControlRegistryEndpointNames.Capabilities, null, "200 RegistryDocument, 304, 403 RegistryErrorResponse, 406 RegistryErrorResponse, 500" },
    };

    // #553, #564: each endpoint is described for OpenAPI as the process endpoints are - tag, summary,
    // description, what it accepts, and every answer: V1 control failures and generic binding/exception errors.
    [Theory]
    [MemberData(nameof(Descriptions))]
    public void Map_DescribesEachEndpoint_WithEveryAnswer(string name, Type? accepts, string answers)
    {
        var app = CreateEndpoints();
        app.MapKaleidoControlRegistry();

        var endpoint = Assert.Single(((IEndpointRouteBuilder)app).DataSources.SelectMany(x => x.Endpoints), x => x.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == name);

        Assert.Equal(["Control registry"], endpoint.Metadata.GetMetadata<ITagsMetadata>()!.Tags);
        Assert.False(string.IsNullOrWhiteSpace(endpoint.Metadata.GetMetadata<IEndpointSummaryMetadata>()?.Summary));
        Assert.False(string.IsNullOrWhiteSpace(endpoint.Metadata.GetMetadata<IEndpointDescriptionMetadata>()?.Description));
        Assert.Equal(accepts, endpoint.Metadata.GetMetadata<IAcceptsMetadata>()?.RequestType);
        var produced = endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>()
            .Where(x => x.Type != typeof(void) || x.StatusCode != 200)
            .DistinctBy(x => x.StatusCode)
            .OrderBy(x => x.StatusCode)
            .Select(x => x.Type is null || x.Type == typeof(void) || x.Type == typeof(KaleidoErrorResponse) ? $"{x.StatusCode}" : $"{x.StatusCode} {x.Type.Name}");
        Assert.Equal(answers, string.Join(", ", produced));
        Assert.All(
            endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>().Where(x => x.StatusCode is 400 or 403 or 404),
            x => Assert.Equal(typeof(RegistryErrorResponse), x.Type));
        Assert.All(
            endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>().Where(x => x.StatusCode is 415 or 500),
            x => Assert.Equal(typeof(KaleidoErrorResponse), x.Type));
    }
}
