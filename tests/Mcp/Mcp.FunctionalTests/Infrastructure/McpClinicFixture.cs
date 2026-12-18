using System.Diagnostics;
using Kaleido.Hosting.AspNet;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.AspNetCore.Authentication;
using ModelContextProtocol.Authentication;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Kaleido.Mcp.FunctionalTests.Infrastructure;

/// <summary>
/// One TestServer hosting the "clinic" Kaleido service with the MCP adapter on top: the tools come
/// from the host's registry, and tool calls go through the one gateway client to each version's
/// test host as the MCP caller. MCP clients are the SDK's own <see cref="McpClient"/>, so
/// the protocol is exercised end to end.
/// </summary>
public class McpClinicFixture : IAsyncLifetime
{
    // The identity provider and scope the sign-in mode publishes in its protected-resource metadata.
    public const string AuthorizationServer = "https://login.example.test/";
    public const string Scope = "kaleido.mcp";

    /// <summary>The service a clinic visit is handed off to, hosted only by <see cref="HandOffFixture"/>.</summary>
    public const string WardService = "ward";

    private static readonly string HandOffNamespace = typeof(HandOff.TransferToWardStep).Namespace
        ?? throw new InvalidOperationException("Hand-off steps need a namespace.");
    private static readonly string WardNamespace = typeof(HandOff.Ward.AdmitStep).Namespace
        ?? throw new InvalidOperationException("Ward steps need a namespace.");
    private static readonly string[] OutboundClientNames = ["kaleido-process", "kaleido-queryable"];

    private readonly bool withDownstreamThatIsDown;
    private readonly bool withWard;
    private readonly bool withSignIn;
    private readonly bool withFrontDoor;
    private readonly bool withConfirmation;
    private readonly bool withLookupStep;
    private readonly string? keyRing;
    private readonly string applicationName;

    private IHost? host;
    private IHost? wardHost;
    private TestControlRegistry? registry;

    /// <summary>The Authorization header of every request the clinic service received (path, header).</summary>
    public System.Collections.Concurrent.ConcurrentQueue<(string Path, string Authorization)> ServiceRequests { get; } = new();

    /// <summary>Every request the ward service received (method, path), when the fixture hosts it.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<(string Method, string Path)> WardRequests { get; } = new();

    /// <summary>The X-Kaleido-Process-Id header of every request the clinic service received (path, header).</summary>
    public System.Collections.Concurrent.ConcurrentQueue<(string Path, string ProcessId)> ServiceProcessIds { get; } = new();

    /// <summary>The origin headers (X-Kaleido-Origin, X-Kaleido-Origin-Tool) of every request the clinic service received.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<(string Path, string Authorization, string Origin, string OriginTool)> ServiceOrigins { get; } = new();

    /// <summary>Client timeout of the host's Kaleido clients (short, so a slow downstream test ends quickly).</summary>
    public static readonly TimeSpan ClientTimeout = TimeSpan.FromSeconds(3);

    /// <summary>Clinic service requests carrying one of these request ids are held for the given time (a slow downstream).</summary>
    public System.Collections.Concurrent.ConcurrentDictionary<string, TimeSpan> SlowRequests { get; } = new(StringComparer.Ordinal);

    /// <summary>Request ids of held clinic service requests that were aborted before they finished.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<string> AbortedServiceRequests { get; } = new();

    /// <summary>Every log entry of the host: level, formatted message and exception text.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<(LogLevel Level, string Text)> Logs { get; } = new();

    /// <summary>Every tag value of the host's Kaleido spans (sources named Kaleido*), with the span's request id.</summary>
    public System.Collections.Concurrent.ConcurrentQueue<(string? RequestId, string Key, string? Value)> SpanTags { get; } = new();

    private ActivityListener? spanListener;

    public McpClinicFixture()
        : this(withDownstreamThatIsDown: false)
    {
    }

    protected McpClinicFixture(bool withDownstreamThatIsDown, bool withSignIn = false, bool withFrontDoor = false, bool withConfirmation = false, bool withLookupStep = false, string? keyRing = null, string applicationName = "clinic", bool withWard = false)
    {
        this.withDownstreamThatIsDown = withDownstreamThatIsDown;
        this.withWard = withWard;
        this.withSignIn = withSignIn;
        this.withFrontDoor = withFrontDoor;
        this.withConfirmation = withConfirmation;
        this.withLookupStep = withLookupStep;
        this.keyRing = keyRing;
        this.applicationName = applicationName;
    }

    /// <summary>A raw HTTP client on the TestServer, for protocol-level assertions.</summary>
    public HttpClient CreateHttpClient()
    {
        var client = Server.CreateClient();
        client.BaseAddress = new Uri("https://localhost/");
        return client;
    }

    private TestServer Server =>
        host?.GetTestServer() ?? throw new InvalidOperationException("The host has not started.");

    public async ValueTask InitializeAsync()
    {
        spanListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name.StartsWith("Kaleido", StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                var requestId = activity.GetTagItem(KaleidoTelemetryTags.RequestId) as string;

                foreach (var tag in activity.TagObjects)
                {
                    SpanTags.Enqueue((requestId, tag.Key, tag.Value?.ToString()));
                }
            },
        };
        ActivitySource.AddActivityListener(spanListener);
        registry = await TestControlRegistry.StartAsync();

        if (withWard)
        {
            wardHost = await StartWardAsync();
        }

        host =
            await new HostBuilder()
                .ConfigureWebHost(web =>
                {
                    web.UseTestServer();
                    web.UseUrls("https://localhost");

                    web.ConfigureServices(services =>
                    {
                        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Debug).AddProvider(new CapturingLoggerProvider(Logs)));
                        services.AddRouting();
                        services.AddTestJwtBearer();
                        if (withSignIn)
                        {
                            // Sign-in discovery (#212): JWT validates tokens; MCP only answers the
                            // challenge with protected-resource metadata so clients find the IdP.
                            services.Configure<AuthenticationOptions>(o => o.DefaultChallengeScheme = McpAuthenticationDefaults.AuthenticationScheme);
                            services.AddAuthentication().AddMcp(o => o.ResourceMetadata = new ProtectedResourceMetadata
                            {
                                AuthorizationServers = [AuthorizationServer],
                                ScopesSupported = [Scope],
                            });
                        }
                        services.AddAuthorization();

                        var settings = new Dictionary<string, string?>
                        {
                            ["Kaleido:Client:BaseUrl"] = "https://localhost/",
                            ["Kaleido:Mcp:AdditionalInstructions"] = "A visit starts with a patient search.",
                            ["Kaleido:Client:OnBehalfOfCalls"] = "Exchange",
                            ["Kaleido:Client:Resilience:TotalTimeout"] = ClientTimeout.ToString("c", System.Globalization.CultureInfo.InvariantCulture),
                        };

                        if (withConfirmation)
                        {
                            settings["Kaleido:Mcp:RequireConfirmation"] = "true";
                        }

                        if (withFrontDoor)
                        {
                            settings["Kaleido:Mcp:ToolListing"] = "FrontDoor";
                            settings["Kaleido:Mcp:ListedTools:0"] = "clinic_patient";
                        }

                        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

                        // An instance of a multi-instance deployment: its Data Protection keys in a folder
                        // it may share with other instances (docs/guide/deployment.md, #452).
                        if (keyRing is not null)
                        {
                            services.AddDataProtection()
                                .SetApplicationName(applicationName)
                                .PersistKeysToFileSystem(new DirectoryInfo(keyRing));
                        }

                        services.AddKaleido(configuration, new()
                        {
                            ServiceName = "clinic",
                            ServiceVersion = "1",
                            DisplayName = "Clinic",
                            Assemblies = [typeof(McpClinicFixture).Assembly],

                            // The guided-lookup step only where its tests run: elsewhere it would change the
                            // tool list and what is next after a visit closes. Likewise the hand-off step;
                            // the ward's own steps belong to the ward host.
                            TypeFilter = type =>
                                (withLookupStep || (type != typeof(AssignBedStep) && type != typeof(AssignBedHandler)))
                                && type.Namespace != WardNamespace
                                && (withWard || type.Namespace != HandOffNamespace),
                        })
                            .AddCapabilities(serverOptions: new() { AuthorizationMode = KaleidoAuthorizationMode.Authenticated })
                            .AddInMemoryProviders()
                            .AddHttp()
                            .AddProcessHttpBindings()
                            .AddQueryableHttpBindings()
                            .AddProcessHttpServer()
                            // Tool calls carry exchanged user credentials; registration and hydration use the
                            // service's own credential (#574).
                            .AddKaleidoClientHandler<TestTokenExchangeHandler>()
                            .AddRegistryHttpParticipation(new KaleidoClientOptions { OnBehalfOfCalls = KaleidoOnBehalfOfCalls.Exchange })
                            .AddProcessHttpClient()
                            .AddQueryableHttpClient()
                            .AddMcp();
                        services.Configure<HttpClientFactoryOptions>("kaleido-registry", options =>
                            options.HttpMessageHandlerBuilderActions.Add(handlers => handlers.PrimaryHandler = registry?.CreateHandler()
                                ?? throw new InvalidOperationException("The Registry authority has not started.")));

                        // The shared gateway routes each published version through the real capability clients.
                        foreach (var clientName in OutboundClientNames)
                        {
                            services.Configure<HttpClientFactoryOptions>(clientName, options =>
                                options.HttpMessageHandlerBuilderActions.Add(handlers => handlers.PrimaryHandler = new GatewayTestRouter(
                                    ((TestServer)handlers.Services.GetRequiredService<IServer>()).CreateHandler(),
                                    wardHost?.GetTestServer().CreateHandler(), withDownstreamThatIsDown)));
                        }
                    });

                    web.Configure(app =>
                    {
                        app.Use(async (context, next) =>
                        {
                            if ((context.Request.Path.StartsWithSegments("/queryable") || context.Request.Path.StartsWithSegments("/processes"))
                                && context.Request.Headers[KaleidoTargetHeaders.ServiceName] == "clinic"
                                && context.Request.Headers[KaleidoTargetHeaders.ServiceVersion] == "1")
                            {
                                ServiceRequests.Enqueue((context.Request.Path, context.Request.Headers.Authorization.ToString()));
                                ServiceProcessIds.Enqueue((context.Request.Path, context.Request.Headers[KaleidoCorrelationHeaders.ProcessId].ToString()));
                                ServiceOrigins.Enqueue((context.Request.Path, context.Request.Headers.Authorization.ToString(), context.Request.Headers[KaleidoCorrelationHeaders.Origin].ToString(), context.Request.Headers[KaleidoCorrelationHeaders.OriginTool].ToString()));

                                var requestId = context.Request.Headers[KaleidoCorrelationHeaders.RequestId].ToString();

                                if (SlowRequests.TryGetValue(requestId, out var hold))
                                {
                                    try
                                    {
                                        await Task.Delay(hold, context.RequestAborted);
                                    }
                                    catch (OperationCanceledException)
                                    {
                                        AbortedServiceRequests.Enqueue(requestId);
                                        return;
                                    }
                                }
                            }

                            await next(context);
                        });
                        app.UseRouting();
                        app.UseAuthentication();
                        app.UseAuthorization();
                        app.UseEndpoints(endpoints =>
                        {
                            endpoints.MapKaleido().MapProcess().MapQueryable();
                            var mcp = endpoints.MapKaleidoMcp("/mcp");

                            if (withSignIn)
                            {
                                mcp.RequireAuthorization();
                            }
                        });
                    });
                })
                .StartAsync();
        await registry.WaitForRegistrationAsync(host);
    }

    // The ward: a second Kaleido service on its own TestServer, with only the ward's steps. It does not
    // authenticate (the clinic host and its tools do); it is reached through the clinic's ward client.
    private async Task<IHost> StartWardAsync()
    {
        var ward = await new HostBuilder()
            .UseEnvironment(Environments.Development)
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.UseUrls("https://localhost");
                web.ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddKaleido(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Kaleido:Client:BaseUrl"] = "https://localhost/",
                    }).Build(), new()
                    {
                        ServiceName = WardService,
                        ServiceVersion = "1",
                        Assemblies = [typeof(McpClinicFixture).Assembly],
                        TypeFilter = type => type.Namespace == WardNamespace,
                    })
                        .AddCapabilities(serverOptions: new() { AuthorizationMode = KaleidoAuthorizationMode.None })
                        .AddInMemoryProviders()
                        .AddHttp()
                        .AddProcessHttpBindings()
                        .AddProcessHttpServer()
                        .AddKaleidoClientHandler<TestTokenExchangeHandler>()
                        .AddRegistryHttpParticipation();
                    services.Configure<HttpClientFactoryOptions>("kaleido-registry", options =>
                        options.HttpMessageHandlerBuilderActions.Add(handlers => handlers.PrimaryHandler = registry?.CreateHandler()
                            ?? throw new InvalidOperationException("The Registry authority has not started.")));
                });
                web.Configure(app =>
                {
                    app.Use(async (context, next) =>
                    {
                        WardRequests.Enqueue((context.Request.Method, context.Request.Path));
                        await next(context);
                    });
                    app.UseRouting();
                    app.UseEndpoints(endpoints => endpoints.MapKaleido().MapProcess());
                });
            })
            .StartAsync();
        await (registry ?? throw new InvalidOperationException("The Registry authority has not started.")).WaitForRegistrationAsync(ward);
        return ward;
    }

    /// <summary>
    /// An MCP client connected as <paramref name="authorization"/> (null = anonymous). Pass an
    /// <paramref name="elicitation"/> handler to act as a client whose user answers forms, and an
    /// <paramref name="outgoing"/> handler to see or change what the client sends.
    /// </summary>
    public async Task<McpClient> ConnectAsync(
        string? authorization,
        Func<ElicitRequestParams?, CancellationToken, ValueTask<ElicitResult>>? elicitation = null,
        string? requestId = null,
        string? protocolVersion = null,
        DelegatingHandler? outgoing = null)
    {
        var headers = new Dictionary<string, string>(StringComparer.Ordinal);

        if (authorization is not null)
        {
            headers["Authorization"] = authorization;
        }

        if (requestId is not null)
        {
            headers[KaleidoCorrelationHeaders.RequestId] = requestId;
        }

        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri("https://localhost/mcp"),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = headers
            },
            outgoing is null
                ? Server.CreateClient()
                : new HttpClient(Wrap(outgoing)) { BaseAddress = Server.BaseAddress });

        // A pinned revision decides how forms travel: 2026-07-28 returns input_required results
        // (MRTR) that the SDK client answers and retries; 2025-11-25 elicits within the session.
        var options = new McpClientOptions { ProtocolVersion = protocolVersion };

        if (elicitation is not null)
        {
            // Like a real client that can show forms: advertise elicitation and handle it.
            options.Capabilities = new ClientCapabilities { Elicitation = new ElicitationCapability { Form = new() } };
            options.Handlers = new McpClientHandlers { ElicitationHandler = elicitation };
        }

        return await McpClient.CreateAsync(transport, options, cancellationToken: TestContext.Current.CancellationToken);
    }

    private DelegatingHandler Wrap(DelegatingHandler outgoing)
    {
        outgoing.InnerHandler = Server.CreateHandler();
        return outgoing;
    }

    private sealed class CapturingLoggerProvider(System.Collections.Concurrent.ConcurrentQueue<(LogLevel Level, string Text)> logs) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new CapturingLogger(logs);

        public void Dispose()
        {
        }
    }

    private sealed class CapturingLogger(System.Collections.Concurrent.ConcurrentQueue<(LogLevel Level, string Text)> logs) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            logs.Enqueue((logLevel, formatter(state, exception) + (exception is null ? string.Empty : " " + exception)));
    }

    private sealed class GatewayTestRouter(HttpMessageHandler clinicHandler, HttpMessageHandler? wardHandler, bool radiologyDown) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker clinic = new(clinicHandler);
        private readonly HttpMessageInvoker? ward = wardHandler is null ? null : new(wardHandler);
        private readonly HttpMessageInvoker? radiology = radiologyDown ? new(new UnreachableHandler()) : null;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath;
            if (path is null || !IsCapabilityPath(path)
                || !request.Headers.TryGetValues(KaleidoTargetHeaders.ServiceName, out var serviceNames)
                || !request.Headers.TryGetValues(KaleidoTargetHeaders.ServiceVersion, out var versions)
                || !versions.SequenceEqual(["1"]))
            {
                throw new HttpRequestException("Invalid test gateway capability route or target selectors.");
            }

            if (serviceNames.SequenceEqual(["clinic"]))
            {
                return clinic.SendAsync(request, cancellationToken);
            }

            if (serviceNames.SequenceEqual(["ward"]) && ward is not null)
            {
                return ward.SendAsync(request, cancellationToken);
            }

            if (serviceNames.SequenceEqual(["radiology"]) && radiology is not null)
            {
                return radiology.SendAsync(request, cancellationToken);
            }

            throw new HttpRequestException("Unknown test gateway target service.");
        }

        private static bool IsCapabilityPath(string path)
        {
            var segments = path.Split('/');
            if (segments.Length < 3 || segments[0].Length != 0 || segments.Skip(1).Any(segment => segment.Length == 0 || segment.Contains('%')))
            {
                return false;
            }

            return segments[1] switch
            {
                "processes" => (segments.Length == 4 && segments[2] == "steps")
                    || (segments.Length == 3 && (segments[2] == "execute" || Guid.TryParse(segments[2], out _))),
                "queryable" => (segments.Length == 4 || segments.Length == 5) && segments[^1] == "query",
                _ => false,
            };
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                clinic.Dispose();
                ward?.Dispose();
                radiology?.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class UnreachableHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("Connection refused (radiology.test).");
    }

    public async ValueTask DisposeAsync()
    {
        spanListener?.Dispose();

        if (host is not null)
        {
            await host.StopAsync();
            host.Dispose();
        }

        if (wardHost is not null)
        {
            await wardHost.StopAsync();
            wardHost.Dispose();
        }

        if (registry is not null)
        {
            await registry.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }
}
