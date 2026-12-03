using System.Text;
using System.Text.Json;
using Kaleido.Exceptions;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Registry;
using Kaleido.UnitTests;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Kaleido.Queryable.Http.Server.UnitTests;

public sealed class QueryableEndpointRouteBuilderExtensionsTests
    : SutFixture
{
    private static readonly AuthorizationMetadata Radiology = new(null, ["radiology"]);

    private static readonly IReadOnlyList<ValueDefinition> Fields =
    [
        new ValueDefinition
        {
            Id = "id",
            Presence = new PresenceDefinition { Required = false, Nullable = false },
            Schema = new ValueSchema { Type = "integer" },
        },
    ];

    private readonly Mock<IQueryableService> queryable = new();

    [Fact]
    public void MapQueryable_WhenEndpointsIsNull_Throws()
    {
        Assert.Throws<ArgumentNullException>(() =>
            QueryableEndpointRouteBuilderExtensions.MapQueryable(null!));
    }

    [Fact]
    public void MapQueryable_WhenTheQueryableRuntimeIsNotRegistered_ThrowsAConfigurationError()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddRouting();
        builder.Services.AddSingleton(new KaleidoServiceOptions { ServiceName = "kaleido" });
        var endpoints = builder.Build();

        var exception = Assert.Throws<KaleidoConfigurationException>(endpoints.MapQueryable);

        Assert.Equal(QueryableErrorCodes.InvalidRegistration, exception.Code);
    }

    [Fact]
    public void MapQueryable_ReturnsRouteGroupBuilder_SoConventionsCompose()
    {
        var endpoints = CreateEndpoints();

        var group =
            endpoints.MapQueryable();

        Assert.IsType<RouteGroupBuilder>(group);
    }

    [Fact]
    public void MapQueryable_RegistersSourceAndViewEndpoints()
    {
        var endpoints = CreateEndpoints();

        endpoints.MapQueryable();

        Assert.NotNull(FindEndpoint(endpoints, QueryableEndpointNames.QuerySourceEndpointName("test-context")));
        Assert.NotNull(FindEndpoint(endpoints, QueryableEndpointNames.QueryViewEndpointName("test-context", "test-view")));
    }

    [Fact]
    public void MapQueryable_DeclaresJsonRequestSchemas()
    {
        var endpoints = CreateEndpoints();
        endpoints.MapQueryable();

        var source = FindEndpoint(endpoints, QueryableEndpointNames.QuerySourceEndpointName("test-context"));
        var view = FindEndpoint(endpoints, QueryableEndpointNames.QueryViewEndpointName("test-context", "test-view"));
        Assert.Contains("application/json", Assert.IsAssignableFrom<IAcceptsMetadata>(source!.Metadata.GetMetadata<IAcceptsMetadata>()).ContentTypes);
        Assert.Contains("application/json", Assert.IsAssignableFrom<IAcceptsMetadata>(view!.Metadata.GetMetadata<IAcceptsMetadata>()).ContentTypes);
        Assert.Equal(typeof(QueryApiRequest), source.Metadata.GetMetadata<IAcceptsMetadata>()!.RequestType);
        Assert.Equal(typeof(QueryApiRequest), view.Metadata.GetMetadata<IAcceptsMetadata>()!.RequestType);
    }

    [Fact]
    public void MapQueryable_UsesExpectedRoutes()
    {
        var endpoints = CreateEndpoints("data");

        endpoints.MapQueryable();

        Assert.Null(FindEndpointByRoute(endpoints, "/queryable/test-context/metadata"));
        Assert.NotNull(FindEndpointByRoute(endpoints, "/queryable/test-context/query"));
        Assert.NotNull(FindEndpointByRoute(endpoints, "/queryable/test-context/test-view/query"));
        Assert.Null(FindEndpointByRoute(endpoints, "/data/1/queryable/test-context/query"));
        Assert.Null(FindEndpointByRoute(endpoints, "/data/1/queryable/test-context/test-view/query"));
    }

    [Fact]
    public void MapQueryable_UsesDisplayNameTags()
    {
        var endpoints = CreateEndpoints();

        endpoints.MapQueryable();

        var viewEndpoint = FindEndpoint(endpoints, QueryableEndpointNames.QueryViewEndpointName("test-context", "test-view"))!;

        var viewTags = viewEndpoint.Metadata.GetMetadata<ITagsMetadata>();

        Assert.Contains("Test Context - Test View", viewTags!.Tags);
    }

    [Fact]
    public void MapQueryable_WithoutADisplayName_DescribesTheSourceByName()
    {
        var endpoints = CreateEndpoints(sourceDisplayName: null);

        endpoints.MapQueryable();

        var endpoint = FindEndpoint(endpoints, QueryableEndpointNames.QuerySourceEndpointName("test-context"))!;
        Assert.Contains("Test-Context", endpoint.Metadata.GetMetadata<ITagsMetadata>()!.Tags);
        Assert.Equal("Query Test-Context.", endpoint.Metadata.GetMetadata<IEndpointSummaryMetadata>()!.Summary);
        Assert.Equal(
            "Executes a query against the 'Test-Context' query source.",
            endpoint.Metadata.GetMetadata<IEndpointDescriptionMetadata>()!.Description);
    }

    [Fact]
    public void MapQueryable_WithADisplayName_DescribesTheSourceByDisplayName()
    {
        var endpoints = CreateEndpoints();

        endpoints.MapQueryable();

        var endpoint = FindEndpoint(endpoints, QueryableEndpointNames.QuerySourceEndpointName("test-context"))!;
        Assert.Equal("Query Test Context.", endpoint.Metadata.GetMetadata<IEndpointSummaryMetadata>()!.Summary);
    }

    [Fact]
    public void MapQueryable_LogsTheMappedEndpointsOnceAtInformation()
    {
        var logger = new Mock<ILogger>();
        logger.Setup(x => x.IsEnabled(It.IsAny<LogLevel>())).Returns(true);
        var endpoints = CreateEndpoints("data", startupLogger: logger);

        endpoints.MapQueryable();

        var log = Assert.Single(logger.Invocations, x => string.Equals(x.Method.Name, nameof(ILogger.Log), StringComparison.Ordinal));
        Assert.Equal(LogLevel.Information, log.Arguments[0]);
        Assert.Equal(
            "Queryable mapped at route prefix /queryable with 1 query sources and 1 views.",
            log.Arguments[2]?.ToString());
    }

    [Fact]
    public void MapQueryable_ZeroTrust_MapsAnExplicitSourceAndSkipsItsUnspecifiedView()
    {
        var endpoints = CreateEndpoints(
            mode: KaleidoAuthorizationMode.ZeroTrust,
            sourceAuthorization: Radiology);

        endpoints.MapQueryable();

        Assert.NotNull(FindEndpoint(endpoints, QueryableEndpointNames.QuerySourceEndpointName("test-context")));
        Assert.Null(FindEndpoint(endpoints, QueryableEndpointNames.QueryViewEndpointName("test-context", "test-view")));
    }

    [Fact]
    public void MapQueryable_ZeroTrust_MapsAnExplicitViewOfAnUnspecifiedSource()
    {
        var endpoints = CreateEndpoints(
            mode: KaleidoAuthorizationMode.ZeroTrust,
            viewAuthorization: Radiology);

        endpoints.MapQueryable();

        Assert.Null(FindEndpoint(endpoints, QueryableEndpointNames.QuerySourceEndpointName("test-context")));
        Assert.NotNull(FindEndpoint(endpoints, QueryableEndpointNames.QueryViewEndpointName("test-context", "test-view")));
    }

    [Fact]
    public void MapQueryable_RestrictedV1Access_MapsRolesAndFirstPartyPolicyTogether()
    {
        var access = new AccessDefinition
        {
            Mode = "restricted",
            Requirements =
            [
                new AccessRequirement { Type = "role", Match = "any", Values = ["radiology", "admin"] },
                new AccessRequirement { Type = "policy-reference", Match = "all", Namespace = "kaleido", Values = ["can-query"] },
            ],
        };
        var endpoints = CreateEndpoints(mode: KaleidoAuthorizationMode.ZeroTrust, sourceAccess: access);

        endpoints.MapQueryable();

        var endpoint = FindEndpoint(endpoints, QueryableEndpointNames.QuerySourceEndpointName("test-context"))!;
        var metadata = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
        Assert.Contains(metadata, x => x.Policy == "can-query");
        Assert.Contains(endpoint.Metadata.GetOrderedMetadata<AuthorizationPolicy>(), x =>
            x.Requirements.OfType<Microsoft.AspNetCore.Authorization.Infrastructure.RolesAuthorizationRequirement>()
                .Any(role => role.AllowedRoles.SequenceEqual(["radiology", "admin"])));
    }

    [Theory]
    [InlineData("authenticated", "role", "any", "kaleido")]
    [InlineData("restricted", "role", "all", "kaleido")]
    [InlineData("restricted", "policy-reference", "all", "other-service")]
    [InlineData("restricted", "unknown", "any", "kaleido")]
    public void MapQueryable_UnsupportedV1Access_FailsClosed(string mode, string type, string match, string policyNamespace)
    {
        var access = new AccessDefinition
        {
            Mode = mode,
            Requirements = [new AccessRequirement { Type = type, Match = match, Namespace = policyNamespace, Values = ["a"] }],
        };
        var endpoints = CreateEndpoints(sourceAccess: access);

        var error = Assert.Throws<KaleidoConfigurationException>(endpoints.MapQueryable);

        Assert.Equal(QueryableErrorCodes.InvalidRegistration, error.Code);
    }

    [Fact]
    public void MapQueryable_UnsupportedViewAccess_FailsClosed()
    {
        var access = new AccessDefinition
        {
            Mode = "restricted",
            Requirements = [new AccessRequirement { Type = "policy-reference", Namespace = "kaleido", Match = "all", Values = ["a", "b"] }],
        };
        var endpoints = CreateEndpoints(viewAccess: access);

        Assert.Equal(QueryableErrorCodes.InvalidRegistration,
            Assert.Throws<KaleidoConfigurationException>(endpoints.MapQueryable).Code);
    }

    [Fact]
    public async Task SourceEndpoint_QueriesTheSourceWithTheResolvedBody_AndAnswersOk()
    {
        queryable
            .Setup(x => x.QueryAsync<TestSource, TestContext>(It.IsAny<IQueryRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QueryResult<TestContext>(3, 0, 10, [new TestContext()]));
        var endpoints = CreateEndpoints();
        endpoints.MapQueryable();

        var context = await InvokeAsync(
            endpoints,
            QueryableEndpointNames.QuerySourceEndpointName("test-context"),
            """{"query":{"filter":{"condition":{"field":"id","operator":"equals","values":[7]}}}}""");

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal(3, ReadJson(context).GetProperty("totalCount").GetInt32());
        queryable.Verify(
            x => x.QueryAsync<TestSource, TestContext>(
                It.Is<IQueryRequest>(r => Equals(r.Query!.Filter!.Condition!.Values[0], 7)),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ViewEndpoint_QueriesTheViewWithItsParameters_AndAnswersOk()
    {
        queryable
            .Setup(x => x.QueryAsync<TestView, TestViewContract>(It.IsAny<IQueryRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new QueryResult<TestViewContract>(1, 0, 10, [new TestViewContract()]));
        var endpoints = CreateEndpoints();
        endpoints.MapQueryable();

        var context = await InvokeAsync(
            endpoints,
            QueryableEndpointNames.QueryViewEndpointName("test-context", "test-view"),
            """{"parameters":{},"query":{"filter":{"condition":{"field":"id","operator":"equals","values":["8"]}}}}""");

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal(1, ReadJson(context).GetProperty("totalCount").GetInt32());
        queryable.Verify(
            x => x.QueryAsync<TestView, TestViewContract>(
                It.Is<IQueryRequest>(r => r.ViewParameters is EmptyQueryViewParameters && r.Query!.Filter!.Condition!.Field == "id"),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task SourceEndpoint_WithAnInvalidBody_IsAnsweredByTheExceptionHandler_WithoutQuerying()
    {
        var handler = new Mock<IKaleidoExceptionHandler>();
        var endpoints = CreateEndpoints(exceptionHandler: handler.Object);
        endpoints.MapQueryable();

        await InvokeAsync(
            endpoints,
            QueryableEndpointNames.QuerySourceEndpointName("test-context"),
            "{not json");

        handler.Verify(
            x => x.HandleAsync(It.IsAny<HttpContext>(), It.Is<BadHttpRequestException>(e => e.StatusCode == StatusCodes.Status400BadRequest), It.IsAny<CancellationToken>()),
            Times.Once);
        queryable.Verify(
            x => x.QueryAsync<TestSource, TestContext>(It.IsAny<IQueryRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    private static async Task<DefaultHttpContext> InvokeAsync(
        WebApplication endpoints,
        string endpointName,
        string body)
    {
        var endpoint = FindEndpoint(endpoints, endpointName)!;
        var context = new DefaultHttpContext
        {
            RequestServices = endpoints.Services.CreateScope().ServiceProvider,
        };
        context.Request.Method = HttpMethods.Post;
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
        context.Response.Body = new MemoryStream();

        await endpoint.RequestDelegate!(context);
        return context;
    }

    private static JsonElement ReadJson(DefaultHttpContext context)
    {
        context.Response.Body.Position = 0;
        return JsonDocument.Parse(context.Response.Body).RootElement.Clone();
    }

    private static RouteEndpoint? FindEndpoint(IEndpointRouteBuilder endpoints, string name) =>
        endpoints.DataSources
            .SelectMany(x => x.Endpoints)
            .OfType<RouteEndpoint>()
            .SingleOrDefault(x =>
                x.Metadata
                    .OfType<IEndpointNameMetadata>()
                    .Any(m => string.Equals(m.EndpointName, name, StringComparison.Ordinal)));

    private static RouteEndpoint? FindEndpointByRoute(IEndpointRouteBuilder endpoints, string route) =>
        endpoints.DataSources
            .SelectMany(x => x.Endpoints)
            .OfType<RouteEndpoint>()
            .SingleOrDefault(x => string.Equals(Normalize(x.RoutePattern.RawText), Normalize(route), StringComparison.OrdinalIgnoreCase));

    private static string Normalize(string? route) => (route ?? string.Empty).Trim().Trim('/');

    private WebApplication CreateEndpoints(
        string serviceName = "kaleido",
        KaleidoAuthorizationMode mode = KaleidoAuthorizationMode.None,
        AuthorizationMetadata? sourceAuthorization = null,
        AuthorizationMetadata? viewAuthorization = null,
        string? sourceDisplayName = "Test Context",
        Mock<ILogger>? startupLogger = null,
        IKaleidoExceptionHandler? exceptionHandler = null,
        AccessDefinition? sourceAccess = null,
        AccessDefinition? viewAccess = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddRouting();
        builder.Services.AddSingleton(new KaleidoHttpServerOptions());

        builder.Services.AddSingleton(queryable.Object);
        var (sources, views, definitions) = CreateQueryableRegistry(sourceAuthorization, viewAuthorization, sourceDisplayName, sourceAccess, viewAccess);
        builder.Services.AddSingleton(sources);
        builder.Services.AddSingleton(views);
        builder.Services.AddSingleton(definitions);
        builder.Services.AddSingleton(new KaleidoServiceOptions { ServiceName = serviceName, ServiceVersion = "1" });
        builder.Services.AddSingleton(new KaleidoServerOptions { AuthorizationMode = mode });

        if (exceptionHandler is not null)
        {
            builder.Services.AddSingleton(exceptionHandler);
        }

        if (startupLogger is not null)
        {
            var factory = new Mock<ILoggerFactory>();
            factory.Setup(x => x.CreateLogger(It.IsAny<string>())).Returns(startupLogger.Object);
            builder.Services.AddSingleton(factory.Object);
        }

        return builder.Build();
    }

    private static (IQuerySourceRegistry Sources, IQueryViewRegistry Views, IQueryableV1Definitions Definitions) CreateQueryableRegistry(
        AuthorizationMetadata? sourceAuthorization,
        AuthorizationMetadata? viewAuthorization,
        string? sourceDisplayName,
        AccessDefinition? sourceAccess,
        AccessDefinition? viewAccess)
    {
        var sources = new Mock<IQuerySourceRegistry>();
        sources.Setup(x => x.Registrations).Returns([
            new QuerySourceRegistration(typeof(TestSource), typeof(TestContext), typeof(TestContext),
                typeof(EmptyQueryViewParameters), QuerySourceKind.Local),
        ]);
        var views = new Mock<IQueryViewRegistry>();
        views.Setup(x => x.Registrations).Returns([
            new QueryViewRegistration(typeof(TestView), typeof(TestViewContract),
                typeof(EmptyQueryViewParameters), typeof(TestSource), typeof(TestContext)),
        ]);
        var definitions = new Mock<IQueryableV1Definitions>();
        definitions.Setup(x => x.Source(typeof(TestSource))).Returns(new QueryableDefinition
        {
            Id = "Test-Context",
            DisplayName = sourceDisplayName,
            Fields = Fields,
            Access = sourceAccess ?? Access(sourceAuthorization),
        });
        definitions.Setup(x => x.View(typeof(TestView))).Returns(new QueryableViewDefinition
        {
            Id = "Test-View",
            DisplayName = "Test View",
            Access = viewAccess ?? Access(viewAuthorization),
            Result = new QueryResultDefinition { Kind = "collection", ItemSchema = new ValueSchema { Type = "object" } },
        });
        definitions.Setup(x => x.Field(typeof(TestContext), "id")).Returns(typeof(TestContext).GetProperty(nameof(TestContext.Id))!);
        return (sources.Object, views.Object, definitions.Object);
    }

    private static AccessDefinition Access(AuthorizationMetadata? authorization) => new()
    {
        Mode = authorization is { AllowAnonymous: true } ? "anonymous" :
            authorization is { Roles.Count: > 0 } ? "restricted" : "unspecified",
        Requirements = authorization is { Roles.Count: > 0 } rule
            ? [new AccessRequirement { Type = "role", Match = "any", Values = rule.Roles }]
            : [],
    };

    public sealed class TestContext
    {
        public int Id { get; init; }
    }

    public sealed class TestView
    {
    }

    public sealed class TestViewContract
    {
    }

    public sealed class TestSource
    {
    }
}
