using Kaleido.Contracts.Registry.V1;
using Kaleido.Testing.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace Kaleido.Provider.Redis.FunctionalTests;

internal static class RedisRegistryTestHost
{
    public static RegistryRegistration Registration(Guid instanceId, string service = "catalog", string version = "1") => new()
    {
        Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
        Service = new ServiceReference { Name = service, Version = version },
        BuildVersion = "build-1",
        InstanceId = instanceId,
        Queryables = [new QueryableDefinition
        {
            Id = "orders",
            Access = new AccessDefinition { Mode = "anonymous" },
            Bindings = [new BindingDefinition { Operation = "query", Method = "POST", Path = "/queryable/orders/query" }],
        }],
    };

    public static async Task<WebApplication> StartAsync(string path, FakeTimeProvider time, string prefix,
        string? redis = null, IKaleidoRegistryStore? overrideStore = null, bool enforceAuthorization = false)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = enforceAuthorization ? Environments.Production : Environments.Development,
        });
        builder.WebHost.UseTestServer().UseUrls("https://localhost");
        builder.Services.AddSingleton<TimeProvider>(time);
        builder.Services.Configure<MemoryCacheOptions>(options => options.Clock = new RedisRegistryClock(time));
        if (enforceAuthorization)
        {
            builder.Services.AddTestJwtBearer();
            builder.Services.AddAuthorization(policies =>
            {
                policies.AddPolicy("registry-registrant", policy => policy.RequireRole("registrant"));
                policies.AddPolicy("registry-reader", policy => policy.RequireRole("registry-reader"));
            });
        }

        if (redis is not null)
        {
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:redis"] = redis });
        }

        var registry = builder.Services.AddKaleido(builder.Configuration, new()
        {
            ServiceName = "registry",
            ServiceVersion = "1",
            Assemblies = [typeof(RedisRegistryTestHost).Assembly],
            TypeFilter = _ => false,
        })
            .AddServer(new() { AuthorizationMode = enforceAuthorization ? KaleidoAuthorizationMode.Authenticated : KaleidoAuthorizationMode.None })
            .AddHttp()
            .AddControlRegistry(new()
            {
                RegistrantPolicy = enforceAuthorization ? "registry-registrant" : null,
                ReaderPolicy = enforceAuthorization ? "registry-reader" : null,
                Cache = new KaleidoRegistryCacheOptions
                {
                    KeyPrefix = prefix,
                    ViewTtl = TimeSpan.FromMinutes(1),
                    ViewLocalTtl = TimeSpan.FromSeconds(2),
                    CapabilitiesTtl = TimeSpan.FromHours(1),
                    CapabilitiesLocalTtl = TimeSpan.FromMinutes(10),
                },
            })
            .AddSqliteRegistryProvider($"Data Source={path};Pooling=False")
            .AddRegistryHttpServer();
        if (redis is not null)
        {
            registry.AddRedisCache("redis");
        }

        if (overrideStore is not null)
        {
            builder.Services.Replace(ServiceDescriptor.Singleton(overrideStore));
        }

        var app = builder.Build();
        if (enforceAuthorization)
        {
            app.UseAuthentication();
            app.UseAuthorization();
        }

        app.MapKaleidoControlRegistry();
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<SqliteKaleidoRegistryDbContext>().Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }
}
