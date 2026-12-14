using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using Grpc.Net.Client;
using Kaleido.Clients.Grpc;
using Kaleido.Clients.Http;
using Kaleido.Grpc.Client;
using Kaleido.Http.Client.Calls;
using Kaleido.Http.Client.Registration;
using Kaleido.Observability;
using Kaleido.Process.Client;
using Kaleido.Queryable.Client;
using Kaleido.Registry.Client;
using Kaleido.Hosting.DualTransport.FunctionalTests.Scenarios;
using Kaleido.Testing.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace Kaleido.Hosting.DualTransport.FunctionalTests;

public sealed class MixedDirectClientsFunctionalTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OneCaller_PinsHttpAndGrpcTargetsWithSeparateRegistryAndCapabilityCredentials(bool grpcFirst)
    {
        var targets = new (string Name, string Version, string Transport)[]
        {
            ("http-one", "1", "http"), ("http-two", "2", "http"),
            ("grpc-one", "1", "grpc"), ("grpc-two", "2", "grpc"),
            ("grpc-three", "3", "grpc"), ("grpc-four", "4", "grpc"),
            ("dual", "5", "dual"), ("dual-grpc", "6", "dual-grpc"),
        };
        var publishers = new Dictionary<string, WebApplication>(StringComparer.Ordinal);
        var calls = new ConcurrentQueue<(string Origin, string Path, string? Authorization)>();
        try
        {
            foreach (var (name, version, transport) in targets)
            {
                var builder = WebApplication.CreateBuilder();
                builder.WebHost.UseTestServer();
                builder.Services.AddTestJwtBearer();
                builder.Services.AddAuthorization(options => options.AddPolicy("registry-reader", policy =>
                    policy.RequireAuthenticatedUser().RequireRole("registry-reader").RequireClaim("client_id")));
                var kaleido = builder.Services.AddKaleido(builder.Configuration, new()
                {
                    ServiceName = name,
                    ServiceVersion = version,
                    Assemblies = [typeof(CatalogSource).Assembly],
                    TypeFilter = type => type.Namespace == typeof(CatalogSource).Namespace,
                });
                if (transport is "http" or "dual" or "dual-grpc")
                {
                    kaleido.AddHttpHosting(new() { LocalReaderPolicy = "registry-reader" });
                }
                if (transport is "grpc" or "dual" or "dual-grpc")
                {
                    kaleido.AddGrpcHosting(new() { LocalReaderPolicy = "registry-reader" });
                }
                kaleido.AddInMemoryProviders();

                var publisher = builder.Build();
                publisher.UseAuthentication();
                publisher.UseAuthorization();
                if (transport is "http" or "dual" or "dual-grpc")
                {
                    publisher.MapKaleido();
                }
                if (transport is "grpc" or "dual" or "dual-grpc")
                {
                    publisher.MapKaleidoGrpc();
                }

                await publisher.StartAsync(TestContext.Current.CancellationToken);
                publishers.Add(name, publisher);
            }

            var caller = WebApplication.CreateBuilder();
            caller.WebHost.UseTestServer();
            caller.Services.AddTestJwtBearer();
            caller.Services.AddAuthorization();
            caller.Services.AddHttpContextAccessor();
            caller.Services.AddScoped<IKaleidoInboundCallerAccessor, HostInboundCaller>();
            var configuration = new Dictionary<string, string?> { ["Kaleido:Resilience:Enabled"] = "false" };
            for (var index = 0; index < targets.Length; index++)
            {
                var (name, version, transport) = targets[index];
                configuration[$"Kaleido:Targets:{index}:ServiceName"] = name;
                configuration[$"Kaleido:Targets:{index}:ServiceVersion"] = version;
                configuration[$"Kaleido:Targets:{index}:BaseUrl"] = $"https://{name}.test/";
                configuration[$"Kaleido:Targets:{index}:Transport"] = transport switch
                {
                    "dual" => "http",
                    "dual-grpc" => "grpc",
                    _ => transport,
                };
            }

            caller.Configuration.AddInMemoryCollection(configuration);
            caller.Services.AddSingleton<IKaleidoGrpcCredentials, CallerCredentials>();
            var clients = caller.Services.AddKaleido(caller.Configuration, new()
            {
                ServiceName = "consumer",
                ServiceVersion = "1",
                Assemblies = [typeof(MixedDirectClientsFunctionalTests).Assembly],
                TypeFilter = _ => false,
            });
            clients.AddKaleidoClientHandler<CallerHttpCredentials>();
            GrpcChannel AppChannel(Uri origin) => GrpcChannel.ForAddress(origin, new GrpcChannelOptions
            {
                HttpHandler = new DispatchHandler(publishers, calls, appReader: true),
            });
            GrpcChannel CallerChannel(Uri origin) => GrpcChannel.ForAddress(origin, new GrpcChannelOptions
            {
                HttpHandler = new DispatchHandler(publishers, calls, appReader: false),
            });
            if (grpcFirst)
            {
                clients.AddGrpcClients(AppChannel, CallerChannel).AddHttpClients();
            }
            else
            {
                clients.AddHttpClients().AddGrpcClients(AppChannel, CallerChannel);
            }

            foreach (var name in new[] { "kaleido-registry", "kaleido-process", "kaleido-queryable" })
            {
                caller.Services.Configure<HttpClientFactoryOptions>(name, options =>
                    options.HttpMessageHandlerBuilderActions.Add(handlers => handlers.PrimaryHandler =
                        new DispatchHandler(publishers, calls, appReader: false)));
            }

            await using var app = caller.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapPost("/invoke/{name}/{version}", async (string name, string version,
                IKaleidoProcessorClientFactory processes, IKaleidoQueryableClientFactory queries, CancellationToken cancellationToken) =>
            {
                var result = await processes.GetClient(name, version).ExecuteStepAsync(
                    new ReviewOrderStep { Code = name }, null, Guid.NewGuid().ToString("N"), cancellationToken);
                var state = await processes.GetClient(name, version).GetProcessStateAsync(result.ProcessId, cancellationToken);
                var query = await queries.GetClient(name, version).QuerySourceAsync<CatalogRecord>(
                    nameof(CatalogSource), new QueryRequest(), cancellationToken);
                return new { result.ServiceVersion, StateVersion = state?.ServiceVersion, query.Results.Single().Name };
            }).RequireAuthorization();
            app.MapPost("/unsupported/{name}/{version}", async (string name, string version,
                IKaleidoQueryableClientFactory queries, CancellationToken cancellationToken) =>
            {
                await Assert.ThrowsAsync<KaleidoRegistryClientException>(() => queries.GetClient(name, version)
                    .QuerySourceAsync<CatalogRecord>("UnpublishedSource", new QueryRequest(), cancellationToken));
                return Results.NoContent();
            }).RequireAuthorization();
            await app.StartAsync(TestContext.Current.CancellationToken);
            var startupReads = calls.Count(call => call.Path.Contains("registry", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(targets.Length, startupReads);
            using var http = app.GetTestClient();
            http.DefaultRequestHeaders.Authorization = AuthenticationHeaderValue.Parse(UserAuthorization);
            foreach (var (name, version, _) in targets)
            {
                using var response = await http.PostAsync($"/invoke/{name}/{version}", null, TestContext.Current.CancellationToken);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var body = await response.Content.ReadFromJsonAsync<Invocation>(cancellationToken: TestContext.Current.CancellationToken);
                Assert.Equal(version, body?.ServiceVersion);
                Assert.Equal(version, body?.StateVersion);
                Assert.Equal("one", body?.Name);
            }

            foreach (var (name, version, _) in targets)
            {
                var before = calls.Count(call => call.Origin == name && !call.Path.Contains("registry", StringComparison.OrdinalIgnoreCase));
                using var unsupported = await http.PostAsync($"/unsupported/{name}/{version}", null, TestContext.Current.CancellationToken);
                Assert.Equal(HttpStatusCode.NoContent, unsupported.StatusCode);
                Assert.Equal(before, calls.Count(call => call.Origin == name
                    && !call.Path.Contains("registry", StringComparison.OrdinalIgnoreCase)));
            }

            Assert.Equal(startupReads, calls.Count(call => call.Path.Contains("registry", StringComparison.OrdinalIgnoreCase)));
            foreach (var (name, _, transport) in targets)
            {
                var recorded = calls.Where(call => call.Origin == name).ToArray();
                Assert.NotEmpty(recorded);
                Assert.Contains(recorded, call => call.Path.Contains("registry", StringComparison.OrdinalIgnoreCase)
                    && call.Authorization == AppAuthorization);
                Assert.Contains(recorded, call => !call.Path.Contains("registry", StringComparison.OrdinalIgnoreCase)
                    && call.Authorization == UserAuthorization);
                Assert.All(recorded, call => Assert.Equal(transport is "grpc" or "dual-grpc",
                    call.Path.StartsWith("/kaleido.", StringComparison.Ordinal)));
            }
        }
        finally
        {
            foreach (var publisher in publishers.Values)
            {
                await publisher.DisposeAsync();
            }
        }
    }

    private static readonly string AppAuthorization = TestJwtAuthentication.Bearer(
        TestTokenIssuer.App("consumer", ["registry-reader"])).ToString();
    private static readonly string UserAuthorization = TestJwtAuthentication.Bearer(
        TestTokenIssuer.User("alice", ["reviewer", "reader"])).ToString();

    private sealed record Invocation(string ServiceVersion, string? StateVersion, string Name);

    private sealed class HostInboundCaller(IHttpContextAccessor inbound) : IKaleidoInboundCallerAccessor
    {
        public bool IsInboundRequest => inbound.HttpContext is not null;
        public ClaimsPrincipal? Principal => inbound.HttpContext?.User;
        public string? Credential => inbound.HttpContext?.Request.Headers.Authorization.ToString();
        public void Set(ClaimsPrincipal? principal, string? credential) => throw new NotSupportedException();
    }

    private sealed class CallerCredentials(IHttpContextAccessor inbound) : IKaleidoGrpcCredentials
    {
        public ValueTask<string?> ServiceAuthorizationAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<string?>(AppAuthorization);

        public ValueTask<string?> CallerAuthorizationAsync(ClaimsPrincipal caller, string? inboundAuthorization,
            CancellationToken cancellationToken) => ValueTask.FromResult(inboundAuthorization
                ?? inbound.HttpContext?.Request.Headers.Authorization.ToString());
    }

    private sealed class CallerHttpCredentials(IHttpContextAccessor inbound) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var call = KaleidoCallContext.Of(request);
            request.Headers.Authorization = AuthenticationHeaderValue.Parse(request.RequestUri?.AbsolutePath.StartsWith("/registry", StringComparison.Ordinal) == true
                ? AppAuthorization : call.CallerAuthorization ?? inbound.HttpContext?.Request.Headers.Authorization.ToString()
                    ?? throw new InvalidOperationException("The caller's authorization is required."));
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class DispatchHandler(Dictionary<string, WebApplication> publishers,
        ConcurrentQueue<(string Origin, string Path, string? Authorization)> calls, bool appReader) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var origin = request.RequestUri?.Host.Split('.')[0] ?? throw new InvalidOperationException("Missing target origin.");
            if (appReader)
            {
                request.Headers.Authorization = AuthenticationHeaderValue.Parse(AppAuthorization);
            }

            calls.Enqueue((origin, request.RequestUri!.AbsolutePath, request.Headers.Authorization?.ToString()));
            var inner = publishers[origin].GetTestServer().CreateHandler();
            return new HttpMessageInvoker(inner).SendAsync(request, cancellationToken);
        }
    }
}
