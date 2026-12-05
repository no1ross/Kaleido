using Kaleido.Contracts.Registry.V1;
using Kaleido.Exceptions;
using Kaleido.Registry.Server.UnitTests;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Kaleido.Provider.SQLite.UnitTests;

// The registry store contract (IKaleidoRegistryStoreTests, #553) on SQLite: each test has its own
// database file, and every store is its own connection to it, as each registry request (and each
// registry node) has - so the concurrent writes run as several writers on one file.
public sealed class SqliteKaleidoRegistryStoreTests
    : IKaleidoRegistryStoreTests, IDisposable
{
    private readonly string file = Path.Combine(Path.GetTempPath(), $"kaleido-registry-{Guid.NewGuid():N}.db");
    private readonly List<SqliteKaleidoRegistryDbContext> contexts = [];
    private readonly object gate = new();

    public SqliteKaleidoRegistryStoreTests()
    {
        using var context = Context();
        context.Database.EnsureCreated();
    }

    private SqliteKaleidoRegistryDbContext Context() =>
        new(new DbContextOptionsBuilder<SqliteKaleidoRegistryDbContext>().UseSqlite($"Data Source={file};Pooling=False").Options);

    private SqliteKaleidoRegistryStore CreateSut()
    {
        var context = Context();

        lock (gate)
        {
            contexts.Add(context);
        }

        return new SqliteKaleidoRegistryStore(context);
    }

    protected override IKaleidoRegistryStore CreateStore() => CreateSut();

    private static RegistryDocument Document(DateTimeOffset generatedAt) => new()
    {
        Contract = new RegistryContractDescriptor { Name = RegistryContractNames.Registry, Version = RegistryContractNames.Version },
        Snapshot = new RegistrySnapshot { GeneratedAt = generatedAt, Revision = "revision-1" },
        Diagnostics = new RegistryDiagnostics(),
    };

    // Times are kept as UTC ticks and ids as text: a time with an offset comes back as the same instant,
    // in UTC, and the instance id exactly.
    [Fact]
    public async Task TimesAndIds_SurviveTheRoundTrip()
    {
        var registered = new DateTimeOffset(2026, 11, 2, 14, 0, 0, TimeSpan.FromHours(2));
        var instance = new RegistryInstanceRecord
        {
            InstanceId = Guid.NewGuid(),
            ServiceName = "radiology",
            ServiceVersion = "2026-11",
            BuildVersion = "1.0.0",
            RegisteredUtc = registered,
            LastHeartbeatUtc = registered.AddTicks(1),
        };
        await CreateSut().AddRegistrationAsync(new RegistryRegistrationRecord { ServiceName = "radiology", ServiceVersion = "2026-11", BuildVersion = "1.0.0", RegisteredUtc = registered }, Document(registered), Cancel);
        await CreateSut().SaveInstanceAsync(instance, Cancel);

        var contents = await CreateSut().ReadAsync(Cancel);

        var read = Assert.Single(contents.Instances);
        Assert.Equal(instance, read);
        Assert.Equal(TimeSpan.Zero, read.RegisteredUtc.Offset);
        Assert.Equal(registered, Assert.Single(contents.Registrations).RegisteredUtc);
    }

    [Fact]
    public async Task RegistrationWrittenBySql_MaterializesThroughTheMappedEntity()
    {
        var registration = new RegistryRegistrationRecord
        {
            ServiceName = "radiology",
            ServiceVersion = "1",
            BuildVersion = "build-1",
            RegisteredUtc = new DateTimeOffset(2026, 11, 2, 14, 0, 0, TimeSpan.FromHours(2)),
        };
        await CreateSut().AddRegistrationAsync(registration, Document(registration.RegisteredUtc) with
        {
            Services = [new ServiceDefinition
            {
                Id = new ServiceReference { Name = "radiology", Version = "1" },
                Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
            }],
        }, Cancel);
        using var context = Context();

        var entity = await context.RegistryRegistrations.AsNoTracking().SingleAsync(Cancel);

        Assert.Equal((registration.ServiceName, registration.ServiceVersion, registration.BuildVersion),
            (entity.ServiceName, entity.ServiceVersion, entity.BuildVersion));
        Assert.Equal(registration.RegisteredUtc.ToUniversalTime().Ticks, entity.RegisteredUtc);
        Assert.Contains("radiology", entity.Capabilities, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetCapabilitiesAsync_RoundTripsV1DocumentAndHttpBindings()
    {
        var registration = new RegistryRegistrationRecord
        {
            ServiceName = "radiology",
            ServiceVersion = "1",
            BuildVersion = "build-query",
            RegisteredUtc = new DateTimeOffset(2026, 11, 18, 12, 0, 0, TimeSpan.Zero),
        };
        var capabilities = Document(registration.RegisteredUtc) with
        {
            Services = [new ServiceDefinition
            {
                Id = new ServiceReference { Name = "radiology", Version = "1" },
                Availability = new AvailabilityDefinition { Status = RegistryAvailabilityNames.NotReported },
                Queryables = [new QueryableDefinition
                {
                    Id = "directory",
                    DisplayName = "Directory",
                    Bindings = [new BindingDefinition
                    {
                        Transport = "http",
                        Operation = "query",
                        Http = new HttpBindingDefinition { Method = "POST", Path = "/queryable/directory/query" },
                    }],
                }],
            }],
            Routing = [new RouteDefinition
            {
                Service = new ServiceReference { Name = "radiology", Version = "1" },
                Transports = [new TransportRouteDefinition { Transport = "http", Http = new HttpRouteDefinition { BasePath = "/" } }],
            }],
        };
        await CreateSut().AddRegistrationAsync(registration, capabilities, Cancel);

        var versions = await CreateSut().GetCapabilitiesAsync("radiology", "1", [registration.BuildVersion], Cancel);

        var stored = Assert.Single(versions).Value;
        Assert.Equal(capabilities.Contract, stored.Contract);
        Assert.Equal(capabilities.Snapshot, stored.Snapshot);
        Assert.Equivalent(capabilities.Diagnostics, stored.Diagnostics, strict: true);
        Assert.Equal("/", Assert.Single(Assert.Single(stored.Routing).Transports).Http?.BasePath);
        var source = Assert.Single(Assert.Single(stored.Services).Queryables);
        Assert.Equal("directory", source.Id);
        Assert.Equal("Directory", source.DisplayName);
        var binding = Assert.Single(source.Bindings);
        Assert.Equal("http", binding.Transport);
        Assert.Equal("query", binding.Operation);
        Assert.Equal("POST", binding.Http?.Method);
        Assert.Equal("/queryable/directory/query", binding.Http?.Path);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{\"processes\":[],\"queryables\":[]}")]
    [InlineData("{\"snapshot\":{\"generatedAt\":\"2026-11-18T12:00:00Z\"},\"diagnostics\":{}}")]
    [InlineData("{\"contract\":{\"name\":\"other\",\"version\":\"1.0\"},\"snapshot\":{\"generatedAt\":\"2026-11-18T12:00:00Z\"},\"diagnostics\":{}}")]
    [InlineData("{\"contract\":{\"name\":\"kaleido-registry\",\"version\":\"2.0\"},\"snapshot\":{\"generatedAt\":\"2026-11-18T12:00:00Z\"},\"diagnostics\":{}}")]
    [InlineData("{invalid")]
    public async Task GetCapabilitiesAsync_InvalidStoredDocument_FailsClosedWithoutChangingTheRow(string payload)
    {
        using var context = Context();
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO RegistryRegistrations (ServiceName, ServiceVersion, BuildVersion, Capabilities, RegisteredUtc) VALUES ('radiology', '1', 'broken', {payload}, 0)",
            Cancel);

        var failure = await Assert.ThrowsAsync<KaleidoConfigurationException>(() =>
            CreateSut().GetCapabilitiesAsync("radiology", "1", ["broken"], Cancel));

        Assert.Equal(SqliteErrorCodes.InvalidStoredRecord, failure.Code);
        var row = await context.RegistryRegistrations.AsNoTracking().SingleAsync(Cancel);
        Assert.Equal(payload, row.Capabilities);
    }

    public void Dispose()
    {
        foreach (var context in contexts)
        {
            context.Dispose();
        }

        SqliteConnection.ClearAllPools();
        File.Delete(file);
    }
}
