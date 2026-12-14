#Requires -Version 5.1
<#
.SYNOPSIS
    Checks that the packed Kaleido packages are the complete release set, and consumes every one of
    them from clean projects (#319, #436).

.DESCRIPTION
    1. The release set (manifest): exactly the shipped library packages and Kaleido.Analyzers, each once,
       all at one version, read from each package's .nuspec (not its file name); one symbols package
       (.snupkg) per library and no other. A missing, duplicate, unexpected or mixed-version package
       fails.
    2. Package contents and metadata: every package carries README, icon, LICENSE and NOTICE and
       declares the license, readme, icon, project and repository (url and commit); every library
       carries its assembly and XML docs; Kaleido.Analyzers carries only the analyzer, and Kaleido
       depends on it; every dependency on a sibling Kaleido package is exactly the packed version
       ([x.y.z], #431).
    3. Symbols: every library symbols package holds its PDB. With -RequireDeterministic (CI builds),
       every PDB maps its source paths to /_/ and carries a Source Link map to the repository (#322).
    Any failure so far stops the script before a consumer is restored.
    4. Analyzer isolation, from what NuGet resolves: the host consumer (below) is restored and its
       project.assets.json read. No Kaleido package but Kaleido.Analyzers contributes an analyzer,
       Kaleido.Analyzers contributes only Kaleido.Analyzers.dll, and no repository-only analyzer
       (Kaleido.Analyzers.Source/.Testing, Meziantou, Roslynator) reaches the consumer.
    5. A clean Process consumer (Kaleido and Kaleido.Process) builds a valid step and handler without any
       repository-only diagnostic (KAL0xxx, KAL1xxx, MA, RCS), and a deliberate violation (a
       [ProcessStep] with an empty Description) fails with KAL2001: the consumer analyzer flows through the
       package dependency.
    6. A clean host consumer of every runtime package builds a standalone central registry and a
       participating HTTP/MCP service, discovers the service through the central registry, runs a
       step and maps MCP, then stops both hosts. A separate clean consumer reads a service's local
       registry and runs a Process step using an explicit direct target, without central authority.
    The consumers live outside the repository and restore Kaleido packages from the local feed only,
    into their own package folder. Test-PackageConsumer.Tests.ps1 proves the gate fails for each
    broken release set.

.PARAMETER Packages
    The folder holding the packed .nupkg/.snupkg files (CI: artifacts).

.PARAMETER RequireDeterministic
    Check deterministic source paths and Source Link in the symbols packages (needs PowerShell 7:
    System.Reflection.Metadata). Packages built outside CI keep real paths, so leave it off locally
    unless you pack with GITHUB_ACTIONS=true.

.EXAMPLE
    dotnet pack ... -o artifacts; pwsh tools/packaging/Test-PackageConsumer.ps1 -Packages artifacts
#>
param(
    [string] $Packages = "artifacts",
    [switch] $RequireDeterministic
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression.FileSystem

# The release set (#436): every shipped package, by id. Adding a package means adding it here.
$libraries = @(
    "Kaleido",
    "Kaleido.Contracts",
    "Kaleido.Eventing",
    "Kaleido.Server",
    "Kaleido.DirectTargets",
    "Kaleido.Grpc",
    "Kaleido.Grpc.Client",
    "Kaleido.Grpc.Server",
    "Kaleido.Http",
    "Kaleido.Http.Server",
    "Kaleido.Http.Client",
    "Kaleido.Process",
    "Kaleido.Process.Server",
    "Kaleido.Process.Client",
    "Kaleido.Process.Grpc",
    "Kaleido.Process.Grpc.Wire",
    "Kaleido.Process.Grpc.Server",
    "Kaleido.Process.Grpc.Client",
    "Kaleido.Process.Http",
    "Kaleido.Process.Http.Server",
    "Kaleido.Process.Http.Client",
    "Kaleido.Queryable",
    "Kaleido.Queryable.Json",
    "Kaleido.Queryable.Client",
    "Kaleido.Queryable.Grpc",
    "Kaleido.Queryable.Grpc.Wire",
    "Kaleido.Queryable.Grpc.Server",
    "Kaleido.Queryable.Grpc.Client",
    "Kaleido.Queryable.Http",
    "Kaleido.Queryable.Http.Server",
    "Kaleido.Queryable.Http.Client",
    "Kaleido.Registry",
    "Kaleido.Registry.Server",
    "Kaleido.Registry.Client",
    "Kaleido.Registry.Grpc",
    "Kaleido.Registry.Grpc.Server",
    "Kaleido.Registry.Grpc.Client",
    "Kaleido.Registry.Control.Grpc.Server",
    "Kaleido.Registry.Http",
    "Kaleido.Registry.Http.Server",
    "Kaleido.Registry.Control.Http.Server",
    "Kaleido.Registry.Http.Client",
    "Kaleido.Hosting",
    "Kaleido.Hosting.Http",
    "Kaleido.Hosting.Grpc",
    "Kaleido.Clients",
    "Kaleido.Clients.Hosting",
    "Kaleido.Clients.Http",
    "Kaleido.Clients.Grpc",
    "Kaleido.Mcp",
    "Kaleido.Observability.OpenTelemetry",
    "Kaleido.Provider",
    "Kaleido.Provider.InMemory",
    "Kaleido.Provider.SQLite"
)
$analyzer = "Kaleido.Analyzers"
$expected = $libraries + $analyzer
$repositoryUrl = "https://github.com/no1ross/Kaleido"

$feed = (Resolve-Path $Packages).Path
$failures = [System.Collections.Generic.List[string]]::new()

function Stop-IfFailed([string] $stage) {
    if ($failures.Count -gt 0) {
        $failures | ForEach-Object { Write-Host "::error::$_" }
        Write-Host "Package gate failed at: $stage."
        exit 1
    }
}

# The package's entries and its .nuspec (the one at the package root).
function Read-Package([string] $path) {
    $zip = [System.IO.Compression.ZipFile]::OpenRead($path)
    try {
        $entries = @($zip.Entries | ForEach-Object FullName)
        $nuspecEntry = @($zip.Entries | Where-Object { $_.FullName -notmatch '/' -and $_.FullName -like '*.nuspec' })
        if ($nuspecEntry.Count -ne 1) { throw "$([IO.Path]::GetFileName($path)) has $($nuspecEntry.Count) root .nuspec files." }
        $reader = [System.IO.StreamReader]::new($nuspecEntry[0].Open())
        try { [xml]$nuspec = $reader.ReadToEnd() } finally { $reader.Dispose() }
        $metadata = $nuspec.package.metadata
        [pscustomobject]@{
            File = [IO.Path]::GetFileName($path)
            Path = $path
            Id = "$($metadata.id)"
            Version = "$($metadata.version)"
            Metadata = $metadata
            Entries = $entries
        }
    }
    finally { $zip.Dispose() }
}

# --- 1. The release set ----------------------------------------------------------------------------
$packed = @(Get-ChildItem $feed -Filter *.nupkg | Where-Object { $_.Name -notlike "*.symbols.nupkg" } | ForEach-Object { Read-Package $_.FullName })
$symbols = @(Get-ChildItem $feed -Filter *.snupkg | ForEach-Object { Read-Package $_.FullName })

foreach ($group in $packed | Group-Object Id) {
    if ($expected -notcontains $group.Name) { $failures.Add("Unexpected package $($group.Name) ($($group.Group[0].File)): it is not in the release set") }
    if ($group.Count -gt 1) { $failures.Add("Package $($group.Name) appears $($group.Count) times: $(($group.Group | ForEach-Object File) -join ', ')") }
}
foreach ($id in $expected | Where-Object { ($packed | ForEach-Object Id) -notcontains $_ }) {
    $failures.Add("Package $id is missing from the release set")
}

$versions = @($packed + $symbols | ForEach-Object Version | Sort-Object -Unique)
if ($versions.Count -ne 1) {
    $failures.Add("The packages have more than one version ($($versions -join ', ')): the family moves together (#431)")
}
$version = $versions | Select-Object -First 1

foreach ($group in $symbols | Group-Object Id) {
    if ($libraries -notcontains $group.Name) { $failures.Add("Unexpected symbols package $($group.Group[0].File): only the libraries have symbols") }
    if ($group.Count -gt 1) { $failures.Add("Symbols package $($group.Name) appears $($group.Count) times") }
}
foreach ($id in $libraries | Where-Object { ($symbols | ForEach-Object Id) -notcontains $_ }) {
    $failures.Add("Package $id has no symbols package (.snupkg)")
}

Stop-IfFailed "the release set"

# --- 2. Contents and metadata ------------------------------------------------------------------------
foreach ($package in $packed) {
    $id = $package.Id
    $metadata = $package.Metadata

    foreach ($required in "README.md", "LICENSE", "NOTICE", "$($metadata.icon)") {
        if (-not $required -or $package.Entries -notcontains $required) { $failures.Add("$id has no $(if ($required) { $required } else { 'icon' })") }
    }

    if ("$($metadata.license.type)" -ne "expression" -or "$($metadata.license.'#text')" -ne "Apache-2.0") { $failures.Add("$id does not declare the Apache-2.0 license expression") }
    if ("$($metadata.readme)" -ne "README.md") { $failures.Add("$id does not declare README.md as its readme") }
    if ("$($metadata.projectUrl)" -ne $repositoryUrl) { $failures.Add("$id has project url '$($metadata.projectUrl)', not $repositoryUrl") }
    if ("$($metadata.repository.url)" -ne $repositoryUrl -or -not "$($metadata.repository.commit)") { $failures.Add("$id does not declare its repository ($repositoryUrl) and commit") }

    if ($id -eq "Kaleido.Contracts") {
        $consumerDependencies = @(@($metadata.dependencies.group.dependency) + @($metadata.dependencies.dependency) | Where-Object { $_ -and "$($_.id)" })
        if ($consumerDependencies.Count -gt 0) { $failures.Add("Kaleido.Contracts must have zero consumer dependencies") }
    }

    # The packages move together (#431): every dependency on a sibling is exactly this version.
    foreach ($dependency in @($metadata.dependencies.group.dependency) + @($metadata.dependencies.dependency) | Where-Object { $_ -and "$($_.id)" -like "Kaleido*" }) {
        if ("$($dependency.version)" -ne "[$version]") {
            $failures.Add("$id depends on $($dependency.id) $($dependency.version); sibling packages must depend on exactly [$version]")
        }
    }

    if ($id -eq $analyzer) {
        if ($package.Entries -notcontains "analyzers/dotnet/cs/Kaleido.Analyzers.dll") { $failures.Add("$id has no analyzers/dotnet/cs/Kaleido.Analyzers.dll") }
        if ($package.Entries | Where-Object { $_ -like "lib/*" }) { $failures.Add("$id ships a lib/ folder; it must be analyzer-only") }
        continue
    }

    foreach ($required in "lib/net10.0/$id.dll", "lib/net10.0/$id.xml") {
        if ($package.Entries -notcontains $required) { $failures.Add("$id has no $required") }
    }
    $proto = switch ($id) {
        'Kaleido.Process.Grpc' { 'proto/process.proto' }
        'Kaleido.Queryable.Grpc' { 'proto/queryable.proto' }
        'Kaleido.Registry.Grpc' { 'proto/registry.proto' }
        default { $null }
    }
    if ($proto -and $package.Entries -notcontains $proto) { $failures.Add("$id has no $proto") }
}

$core = $packed | Where-Object Id -eq "Kaleido"
if (-not (@($core.Metadata.dependencies.group.dependency) | Where-Object { "$($_.id)" -eq $analyzer })) { $failures.Add("Kaleido does not depend on $analyzer") }

# --- 3. Symbols ------------------------------------------------------------------------------------------
foreach ($package in $symbols) {
    if ($package.Entries -notcontains "lib/net10.0/$($package.Id).pdb") { $failures.Add("$($package.File) has no lib/net10.0/$($package.Id).pdb") }
}

if ($RequireDeterministic) {
    if ($PSVersionTable.PSEdition -ne 'Core') { throw "-RequireDeterministic needs PowerShell 7 (pwsh): it reads the PDBs with System.Reflection.Metadata." }

    $sourceLinkKind = [Guid]'CC110556-A091-4D38-9FEC-25AB9A351A6A'

    foreach ($package in $symbols) {
        $zip = [System.IO.Compression.ZipFile]::OpenRead($package.Path)
        try {
            foreach ($entry in $zip.Entries | Where-Object { $_.FullName -like '*.pdb' }) {
                $buffer = [System.IO.MemoryStream]::new()
                $stream = $entry.Open(); $stream.CopyTo($buffer); $stream.Dispose(); $buffer.Position = 0
                $provider = [System.Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream($buffer)
                try {
                    $reader = $provider.GetMetadataReader()
                    $paths = @($reader.Documents | ForEach-Object { $reader.GetString($reader.GetDocument($_).Name) })
                    $local = @($paths | Where-Object { -not $_.StartsWith('/_/') })
                    if ($local.Count -gt 0) { $failures.Add("$($package.File) $($entry.FullName) has build-machine source paths, e.g. $($local[0])") }

                    $sourceLink = @($reader.CustomDebugInformation | ForEach-Object { $reader.GetCustomDebugInformation($_) } |
                        Where-Object { $reader.GetGuid($_.Kind) -eq $sourceLinkKind } |
                        ForEach-Object { [System.Text.Encoding]::UTF8.GetString($reader.GetBlobBytes($_.Value)) })
                    if (-not ($sourceLink | Where-Object { $_ -match 'https://raw\.githubusercontent\.com/' })) { $failures.Add("$($package.File) $($entry.FullName) has no Source Link map to the repository") }
                }
                finally { $provider.Dispose(); $buffer.Dispose() }
            }
        }
        finally { $zip.Dispose() }
    }
}

Stop-IfFailed "the package contents"

# --- Consumers -------------------------------------------------------------------------------------------
$work = Join-Path ([System.IO.Path]::GetTempPath()) "kaleido-consumer-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $work | Out-Null

try {
    @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <config>
    <add key="globalPackagesFolder" value="packages" />
  </config>
  <packageSources>
    <clear />
    <add key="local" value="$feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="Kaleido" /><package pattern="Kaleido.*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content (Join-Path $work "nuget.config")

    # Nothing from a parent folder (a Directory.Build.props above the temp folder) reaches the consumers.
    "<Project />" | Set-Content (Join-Path $work "Directory.Build.props")
    "<Project />" | Set-Content (Join-Path $work "Directory.Build.targets")
    "<Project><PropertyGroup><ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally></PropertyGroup></Project>" | Set-Content (Join-Path $work "Directory.Packages.props")

    $hostDir = Join-Path $work "Host"
    $coreDir = Join-Path $work "Core"
    New-Item -ItemType Directory -Path $hostDir, $coreDir | Out-Null

    # --- 6. (project) The host consumer: every runtime package -----------------------------------------
    $runtimeReferences = ($libraries | Where-Object { $_ -ne "Kaleido" } |
        ForEach-Object { "    <PackageReference Include=""$_"" Version=""$version"" />" }) -join "`n"

    @"
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
$runtimeReferences
  </ItemGroup>
</Project>
"@ | Set-Content (Join-Path $hostDir "Host.csproj")

    @"
using Kaleido;
using Kaleido.Clients.Http;
using Kaleido.Eventing;
using Kaleido.Hosting.Http;
using Kaleido.Http;
using Kaleido.Http.Client.Registration;
using Kaleido.Http.Server;
using Kaleido.Mcp;
using Kaleido.Observability.OpenTelemetry;
using Kaleido.Process;
using Kaleido.Process.Client;
using Kaleido.Process.Execution;
using Kaleido.Process.Http;
using Kaleido.Process.Http.Client;
using Kaleido.Process.Http.Server;
using Kaleido.Provider.SQLite;
using Kaleido.Queryable.Http.Client;
using Kaleido.Registry;
using Kaleido.Registry.Control.Http.Server;
using Kaleido.Registry.Http.Client;
using Kaleido.Registry.Http.Server;
using Kaleido.Registry.Server;
using Kaleido.Server;
using Microsoft.Extensions.Diagnostics.HealthChecks;

// Every runtime package in a clean consumer: a standalone registry and a service with HTTP, MCP and SQLite.
var database = Path.Combine(Path.GetTempPath(), "kaleido-consumer-" + Guid.NewGuid().ToString("N") + ".db");
var connection = "Data Source=" + database;

var registryBuilder = WebApplication.CreateBuilder(args);
var registryTime = new ManualTimeProvider();
registryBuilder.Services.AddSingleton<TimeProvider>(registryTime);
registryBuilder.Services.Configure<Microsoft.Extensions.Caching.Memory.MemoryCacheOptions>(options => options.Clock = registryTime);
registryBuilder.WebHost.UseUrls("http://127.0.0.1:0");
registryBuilder.Services.AddKaleido(registryBuilder.Configuration, new()
{
    ServiceName = "registry",
    ServiceVersion = "1",
    Assemblies = [typeof(StartStep).Assembly],
    TypeFilter = _ => false,
})
    .AddCentralRegistryHttpHosting(serverOptions: new() { AuthorizationMode = KaleidoAuthorizationMode.None })
    .AddInMemoryRegistryStore();
var registryApp = registryBuilder.Build();
registryApp.MapKaleido().MapCentralRegistry();
await registryApp.StartAsync();

var registered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var availabilityRead = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
var gatewayTarget = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
{
    ["Kaleido:BaseUrl"] = registryApp.Urls.First(),
    // AddMcp() requires it: the agent's token is exchanged, never passed through (#574).
    ["Kaleido:OnBehalfOfCalls"] = "Exchange",
});

builder.Services
    .AddKaleido(builder.Configuration, new()
    {
        ServiceName = "host",
        ServiceVersion = "1",
        Assemblies = [typeof(StartStep).Assembly],
    })
    .AddHttpHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } })
    .AddRegistryHttpParticipation()
    .AddHttpClients()
    .AddMcp()
    .AddSqliteContextProvider(connection)
    .AddSqliteOutboxProvider(connection)
    .AddSqliteIdempotencyProvider(connection)
    .AddOpenTelemetry();

builder.Services.AddTransient<RegistryRegistrationSignal>();
builder.Services.AddHttpClient("kaleido-registry").AddHttpMessageHandler<RegistryRegistrationSignal>();
builder.Services.AddTransient<GatewayRouteToService>();
builder.Services.AddHttpClient("kaleido-process").AddHttpMessageHandler<GatewayRouteToService>();
builder.Services.AddSingleton(registered);
builder.Services.AddSingleton(availabilityRead);
builder.Services.AddSingleton(gatewayTarget);

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<SqliteKaleidoContextDbContext>().Database.EnsureCreatedAsync();
}

app.MapKaleido();
app.MapKaleidoMcp("/mcp");

await app.StartAsync();
gatewayTarget.TrySetResult(new Uri(app.Urls.First()));

try
{
    await registered.Task.WaitAsync(TimeSpan.FromSeconds(15));
    await availabilityRead.Task.WaitAsync(TimeSpan.FromSeconds(15));
    registryTime.Advance(TimeSpan.FromSeconds(1) + TimeSpan.FromTicks(1));
    var healthChecks = app.Services.GetRequiredService<HealthCheckService>();
    using var readyTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    while ((await healthChecks.CheckHealthAsync(check => check.Name == "kaleido-registration", readyTimeout.Token)).Status != HealthStatus.Healthy)
    {
        await Task.Delay(50, readyTimeout.Token);
    }

    using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
    using var registryHttp = new HttpClient { BaseAddress = new Uri(registryApp.Urls.First()) };

    using var localResponse = await http.GetAsync("/registry");
    if (!localResponse.IsSuccessStatusCode || !(await localResponse.Content.ReadAsStringAsync()).Contains("StartStep", StringComparison.Ordinal))
    {
        Console.Error.WriteLine("local registry did not publish this service's Process step");
        return 1;
    }

    using var legacyRegistry = await http.GetAsync("/host/1/registry");
    if (legacyRegistry.StatusCode != System.Net.HttpStatusCode.NotFound)
    {
        Console.Error.WriteLine("legacy versioned local registry unexpectedly mapped");
        return 1;
    }

    using var registryResponse = await registryHttp.GetAsync("/registry");
    var body = await registryResponse.Content.ReadAsStringAsync();
    if (!registryResponse.IsSuccessStatusCode || !body.Contains("StartStep", StringComparison.Ordinal))
    {
        Console.Error.WriteLine("registry: " + (int)registryResponse.StatusCode + " " + body);
        return 1;
    }

    using var started = await http.PostAsJsonAsync("/processes/steps/startstep", new { processStep = new { } });
    if (!started.IsSuccessStatusCode)
    {
        Console.Error.WriteLine("step: " + (int)started.StatusCode + " " + await started.Content.ReadAsStringAsync());
        return 1;
    }

    using var legacyStep = await http.PostAsJsonAsync("/host/1/processes/steps/startstep", new { processStep = new { } });
    if (legacyStep.StatusCode != System.Net.HttpStatusCode.NotFound)
    {
        Console.Error.WriteLine("legacy versioned step route unexpectedly mapped");
        return 1;
    }

    await using (var scope = app.Services.CreateAsyncScope())
    {
        var client = scope.ServiceProvider.GetRequiredService<IKaleidoProcessorClientFactory>().GetClient("host", "1");
        var called = await client.ExecuteStepAsync(new StartStep(), processId: null, idempotencyKey: "central-clean-consumer", cancellationToken: CancellationToken.None);
        if (called.Steps.Single(step => step.StepName == nameof(StartStep)).ExecutionStatus != StepExecutionStatus.Completed)
        {
            Console.Error.WriteLine("registry-published gateway route did not complete the step");
            return 1;
        }

        var gateway = scope.ServiceProvider.GetRequiredService<IHttpClientFactory>().CreateClient("kaleido-process");
        foreach (var (name, version) in new (string? Name, string? Version)[]
        {
            (null, null), ("host", null), (null, "1"), ("other", "1"), ("host", "2"),
        })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/processes/steps/startstep");
            if (name is not null) request.Headers.TryAddWithoutValidation(KaleidoTargetHeaders.ServiceName, name);
            if (version is not null) request.Headers.TryAddWithoutValidation(KaleidoTargetHeaders.ServiceVersion, version);
            using var rejected = await gateway.SendAsync(request);
            if (rejected.StatusCode != System.Net.HttpStatusCode.BadRequest)
            {
                Console.Error.WriteLine("gateway accepted missing or unapproved service selectors");
                return 1;
            }
        }
    }

    // Any answer but 404 means the MCP endpoint is mapped (a GET without a session is refused).
    var mcp = await http.GetAsync("/mcp");
    if (mcp.StatusCode == System.Net.HttpStatusCode.NotFound)
    {
        Console.Error.WriteLine("mcp: not mapped");
        return 1;
    }

    Console.WriteLine("consumer host: local and central registry, unprefixed step, selected gateway client and MCP endpoint answered");
    return 0;
}
finally
{
    await app.StopAsync();
    await app.DisposeAsync();
    await registryApp.StopAsync();
    await registryApp.DisposeAsync();
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    File.Delete(database);
}

public sealed class RegistryRegistrationSignal(TaskCompletionSource registered, TaskCompletionSource<bool> availabilityRead) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        if (request.Method == HttpMethod.Post && request.RequestUri?.AbsolutePath == "/registry/instances" && response.IsSuccessStatusCode)
        {
            registered.TrySetResult();
        }

        if (request.Method == HttpMethod.Get && request.RequestUri?.AbsolutePath == "/registry/availability" && response.IsSuccessStatusCode)
        {
            availabilityRead.TrySetResult(true);
        }

        return response;
    }
}

public sealed class GatewayRouteToService(TaskCompletionSource<Uri> target) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is null
            || !request.Headers.TryGetValues(KaleidoTargetHeaders.ServiceName, out var names)
            || !request.Headers.TryGetValues(KaleidoTargetHeaders.ServiceVersion, out var versions)
            || names.Count() != 1 || versions.Count() != 1
            || !string.Equals(names.Single(), "host", StringComparison.Ordinal)
            || !string.Equals(versions.Single(), "1", StringComparison.Ordinal))
        {
            return new HttpResponseMessage(System.Net.HttpStatusCode.BadRequest);
        }

        request.RequestUri = new Uri(await target.Task.WaitAsync(cancellationToken), request.RequestUri.PathAndQuery);
        return await base.SendAsync(request, cancellationToken);
    }
}

public sealed class ManualTimeProvider : TimeProvider, Microsoft.Extensions.Internal.ISystemClock
{
    private long ticks = DateTimeOffset.UtcNow.Ticks;

    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);

    public override long GetTimestamp() => Interlocked.Read(ref ticks);

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public DateTimeOffset UtcNow => GetUtcNow();

    public void Advance(TimeSpan amount) => Interlocked.Add(ref ticks, amount.Ticks);
}

[ProcessStep(DisplayName = "Start", Description = "Starts the case.")]
public sealed record StartStep : IProcessStep;

public sealed class StartHandler : IProcessStepHandler<StartStep>
{
    public Task<ProcessStepHandlerResult> ExecuteAsync(StartStep processStep, ProcessStepContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(ProcessStepHandlerResult.Success());
}
"@ | Set-Content (Join-Path $hostDir "Program.cs")

    # A separate packed-package project proves direct-target runtime independence from central authority.
    $directDir = Join-Path $work "Direct"
    New-Item -ItemType Directory -Path $directDir | Out-Null
    @"
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Kaleido.Hosting.Http" Version="$version" />
    <PackageReference Include="Kaleido.Clients.Http" Version="$version" />
    <PackageReference Include="Kaleido.Provider.SQLite" Version="$version" />
  </ItemGroup>
</Project>
"@ | Set-Content (Join-Path $directDir "Direct.csproj")

    @"
using Kaleido;
using Kaleido.Clients.Http;
using Kaleido.Hosting.Http;
using Kaleido.Process;
using Kaleido.Process.Client;
using Kaleido.Process.Execution;
using Kaleido.Provider.SQLite;
using Kaleido.Server;

// No central Registry host or participation is created in this process.
var database = Path.Combine(Path.GetTempPath(), "kaleido-direct-" + Guid.NewGuid().ToString("N") + ".db");
var connection = "Data Source=" + database;
var targetBuilder = WebApplication.CreateBuilder(args);
targetBuilder.WebHost.UseUrls("http://127.0.0.1:0");
targetBuilder.Services.AddKaleido(targetBuilder.Configuration, new()
{
    ServiceName = "host",
    ServiceVersion = "1",
    Assemblies = [typeof(StartStep).Assembly],
})
    .AddHttpHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } })
    .AddSqliteContextProvider(connection)
    .AddSqliteOutboxProvider(connection)
    .AddSqliteIdempotencyProvider(connection);
var targetApp = targetBuilder.Build();
await using (var scope = targetApp.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<SqliteKaleidoContextDbContext>().Database.EnsureCreatedAsync();
}
targetApp.MapKaleido();
await targetApp.StartAsync();

try
{
    using var http = new HttpClient { BaseAddress = new Uri(targetApp.Urls.First()) };
    using var local = await http.GetAsync("/registry");
    if (!local.IsSuccessStatusCode || !(await local.Content.ReadAsStringAsync()).Contains("StartStep", StringComparison.Ordinal))
    {
        Console.Error.WriteLine("direct target did not publish its local Process step");
        return 1;
    }

    var consumerBuilder = WebApplication.CreateBuilder(args);
    consumerBuilder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Kaleido:Targets:0:ServiceName"] = "host",
        ["Kaleido:Targets:0:ServiceVersion"] = "1",
        ["Kaleido:Targets:0:BaseUrl"] = targetApp.Urls.First(),
    });
    consumerBuilder.Services.AddKaleido(consumerBuilder.Configuration, new()
    {
        ServiceName = "consumer",
        ServiceVersion = "1",
        Assemblies = [typeof(StartStep).Assembly],
        TypeFilter = _ => false,
    }).AddHttpClients();
    await using var consumer = consumerBuilder.Build();
    await using var scope = consumer.Services.CreateAsyncScope();
    var client = scope.ServiceProvider.GetRequiredService<IKaleidoProcessorClientFactory>().GetClient("host", "1");
    var result = await client.ExecuteStepAsync(new StartStep(), processId: null, idempotencyKey: "direct-clean-consumer", cancellationToken: CancellationToken.None);
    if (result.Steps.Single(step => step.StepName == nameof(StartStep)).ExecutionStatus != StepExecutionStatus.Completed)
    {
        Console.Error.WriteLine("direct-target Process client did not complete the step");
        return 1;
    }

    Console.WriteLine("direct consumer: target local registry and pinned Process client answered without central authority");
    return 0;
}
finally
{
    await targetApp.StopAsync();
    await targetApp.DisposeAsync();
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    File.Delete(database);
}

[ProcessStep(DisplayName = "Start", Description = "Starts the case.")]
public sealed record StartStep : IProcessStep;

public sealed class StartHandler : IProcessStepHandler<StartStep>
{
    public Task<ProcessStepHandlerResult> ExecuteAsync(StartStep processStep, ProcessStepContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(ProcessStepHandlerResult.Success());
}
"@ | Set-Content (Join-Path $directDir "Program.cs")

    $grpcDir = Join-Path $work "Grpc"
    New-Item -ItemType Directory -Path $grpcDir | Out-Null
    @"
<Project Sdk="Microsoft.NET.Sdk.Web">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Kaleido.Hosting.Grpc" Version="$version" />
    <PackageReference Include="Kaleido.Clients.Grpc" Version="$version" />
    <PackageReference Include="Kaleido.Provider.InMemory" Version="$version" />
  </ItemGroup>
</Project>
"@ | Set-Content (Join-Path $grpcDir "Grpc.csproj")

    @'
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Grpc.Net.Client;
using Kaleido;
using Kaleido.Clients.Grpc;
using Kaleido.Grpc.Client;
using Kaleido.Hosting.Grpc;
using Kaleido.Process;
using Kaleido.Process.Client;
using Kaleido.Process.Execution;
using Kaleido.Provider.InMemory;
using Kaleido.Queryable;
using Kaleido.Queryable.Client;
using Kaleido.Queryable.Query;
using Kaleido.Registry;
using Kaleido.Server;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;

var targetBuilder = WebApplication.CreateBuilder(args);
targetBuilder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0,
    listener => listener.Protocols = HttpProtocols.Http2));
targetBuilder.Services.AddAuthentication("smoke").AddScheme<AuthenticationSchemeOptions, SmokeAuthentication>("smoke", _ => { });
targetBuilder.Services.AddAuthorization(options => options.AddPolicy("registry-reader", policy =>
    policy.RequireAuthenticatedUser().RequireRole("registry-reader").RequireClaim("client_id")));
targetBuilder.Services.AddKaleido(targetBuilder.Configuration, new()
{
    ServiceName = "host",
    ServiceVersion = "1",
    Assemblies = [typeof(SmokeStep).Assembly],
    TypeFilter = type => type == typeof(SmokeStep) || type == typeof(SmokeHandler) || type == typeof(SmokeSource),
})
    .AddGrpcHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.Authenticated }, LocalReaderPolicy = "registry-reader" })
    .AddInMemoryProviders();
var target = targetBuilder.Build();
target.UseAuthentication();
target.UseAuthorization();
target.MapKaleidoGrpc();
await target.StartAsync();
try
{
    var origin = new Uri(target.Urls.Single());
    var consumerBuilder = WebApplication.CreateBuilder(args);
    consumerBuilder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Kaleido:Targets:0:ServiceName"] = "host",
        ["Kaleido:Targets:0:ServiceVersion"] = "1",
        ["Kaleido:Targets:0:BaseUrl"] = origin.AbsoluteUri,
    });
    consumerBuilder.Services.AddSingleton<IKaleidoGrpcCredentials>(new SmokeCredentials());
    consumerBuilder.Services.AddKaleido(consumerBuilder.Configuration, new()
    {
        ServiceName = "consumer",
        ServiceVersion = "1",
        Assemblies = [typeof(SmokeStep).Assembly],
        TypeFilter = _ => false,
    }).AddGrpcClients(address => GrpcChannel.ForAddress(address, new GrpcChannelOptions
    {
        HttpHandler = new AppReaderHandler(new SocketsHttpHandler { UseProxy = false }),
    }), address => GrpcChannel.ForAddress(address, new GrpcChannelOptions
    {
        HttpHandler = new SocketsHttpHandler { UseProxy = false },
    }));
    await using var consumer = consumerBuilder.Build();
    await using var scope = consumer.Services.CreateAsyncScope();
    var process = await scope.ServiceProvider.GetRequiredService<IKaleidoProcessorClientFactory>()
        .GetClient("host", "1").ExecuteStepAsync(new SmokeStep(), processId: null,
            idempotencyKey: "grpc-clean-consumer", cancellationToken: CancellationToken.None);
    var query = await scope.ServiceProvider.GetRequiredService<IKaleidoQueryableClientFactory>()
        .GetClient("host", "1").QuerySourceAsync<SmokeRecord>(nameof(SmokeSource), new QueryRequest(), CancellationToken.None);
    if (process.Steps.Single().ExecutionStatus != StepExecutionStatus.Completed || query.Results.Single().Name != "one")
    {
        Console.Error.WriteLine("gRPC package-only Process/Queryable client did not execute its published capability");
        return 1;
    }

    Console.WriteLine("gRPC consumer: pinned local Registry, Process and Queryable answered from packages without HTTP");
    return 0;
}
finally
{
    await target.StopAsync();
    await target.DisposeAsync();
}

[ProcessStep(DisplayName = "Start", Description = "Starts the gRPC package-smoke process.")]
[KaleidoAuthorization(Roles = "reviewer")]
public sealed record SmokeStep : IProcessStep;

public sealed class SmokeHandler : IProcessStepHandler<SmokeStep>
{
    public Task<ProcessStepHandlerResult> ExecuteAsync(SmokeStep step, ProcessStepContext context,
        CancellationToken cancellationToken) => Task.FromResult(ProcessStepHandlerResult.Success());
}

public sealed record SmokeRecord : IQueryContext
{
    public string Name { get; init; } = string.Empty;
}

[QuerySource(DisplayName = "Source", Description = "Reads from a gRPC package-only host.")]
[KaleidoAuthorization(Roles = "reader")]
public sealed class SmokeSource : IQuerySource<SmokeRecord>
{
    public IQueryable<SmokeRecord> CreateQuery(QueryExecutionContext context) =>
        new[] { new SmokeRecord { Name = "one" } }.AsQueryable();
}

public sealed class SmokeCredentials : IKaleidoGrpcCredentials
{
    public ValueTask<string?> ServiceAuthorizationAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult<string?>("Bearer caller");

    public ValueTask<string?> CallerAuthorizationAsync(ClaimsPrincipal caller, string? inboundAuthorization,
        CancellationToken cancellationToken) => ValueTask.FromResult(inboundAuthorization);
}

public sealed class AppReaderHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "reader");
        return base.SendAsync(request, cancellationToken);
    }
}

public sealed class SmokeAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var claims = Request.Headers.Authorization.ToString() switch
        {
            "Bearer reader" => new[] { new Claim("client_id", "reader"), new Claim(ClaimTypes.Role, "registry-reader") },
            "Bearer caller" => new[] { new Claim("client_id", "consumer"), new Claim(ClaimTypes.Role, "reviewer"), new Claim(ClaimTypes.Role, "reader") },
            _ => [],
        };
        if (claims.Length == 0)
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
    }
}
'@ | Set-Content (Join-Path $grpcDir "Program.cs")

    # --- 4. Analyzer isolation, from the restored assets ----------------------------------------------
    $restore = & dotnet restore $hostDir -nologo 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) { $failures.Add("The host consumer does not restore:`n$restore") }
    Stop-IfFailed "restoring the host consumer"

    $assets = Get-Content (Join-Path $hostDir "obj/project.assets.json") -Raw | ConvertFrom-Json
    foreach ($library in $assets.libraries.PSObject.Properties | Where-Object { $_.Value.type -eq "package" }) {
        $packageId = $library.Name.Split('/')[0]
        $analyzerFiles = @($library.Value.files | Where-Object { $_ -like "analyzers/*" -and $_ -like "*.dll" })

        foreach ($file in $analyzerFiles) {
            $leaked =
                ($packageId -like "Kaleido*" -and $packageId -ne $analyzer) -or
                ($packageId -eq $analyzer -and $file -ne "analyzers/dotnet/cs/Kaleido.Analyzers.dll") -or
                ($file -match '(Kaleido\.Analyzers\.(Source|Testing)|Meziantou|Roslynator)[^/]*\.dll$')

            if ($leaked) { $failures.Add("Repository-only analyzer asset reaches consumers: $packageId $file") }
        }
    }
    if (-not ($assets.libraries.PSObject.Properties | Where-Object { $_.Name -like "$analyzer/*" })) { $failures.Add("$analyzer does not reach the consumer") }
    Stop-IfFailed "analyzer isolation"

    # --- 5. The Process consumer: analyzer diagnostics --------------------------------------------------
    @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Kaleido" Version="$version" />
    <PackageReference Include="Kaleido.Process" Version="$version" />
  </ItemGroup>
</Project>
"@ | Set-Content (Join-Path $coreDir "Core.csproj")

    @"
using Kaleido.Process;
using Kaleido.Process.Execution;

namespace Consumer;

[ProcessStep(DisplayName = "Start", Description = "Starts the case.")]
public sealed record StartStep : IProcessStep;

public sealed class StartHandler : IProcessStepHandler<StartStep>
{
    public Task<ProcessStepHandlerResult> ExecuteAsync(StartStep processStep, ProcessStepContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(ProcessStepHandlerResult.Success());
}
"@ | Set-Content (Join-Path $coreDir "Valid.cs")

    $valid = & dotnet build $coreDir -nologo 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) { $failures.Add("The clean Process consumer does not build:`n$valid") }

    $leakedDiagnostics = [regex]::Matches($valid, '\b(KAL[01]\d{3}|MA\d{4}|RCS\d{4})\b') | ForEach-Object Value | Sort-Object -Unique
    if ($leakedDiagnostics) { $failures.Add("Repository-only diagnostics reached the consumer: $($leakedDiagnostics -join ', ')") }

    @"
using Kaleido.Process;

namespace Consumer;

[ProcessStep(DisplayName = "Broken", Description = "")]
public sealed record BrokenStep : IProcessStep;
"@ | Set-Content (Join-Path $coreDir "Violation.cs")

    $broken = & dotnet build $coreDir -nologo 2>&1 | Out-String
    if ($LASTEXITCODE -eq 0 -or $broken -notmatch '\bKAL2001\b') { $failures.Add("A [ProcessStep] with an empty Description did not fail with KAL2001:`n$broken") }

    # --- 6. The host consumer: build, start, answer, stop ---------------------------------------------
    $built = & dotnet build $hostDir -nologo --no-restore 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) {
        $failures.Add("The host consumer does not build:`n$built")
    }
    else {
        $run = Start-Process dotnet -ArgumentList "run", "--project", "`"$hostDir`"", "--no-build" -NoNewWindow -PassThru `
            -RedirectStandardOutput (Join-Path $work "host.out") -RedirectStandardError (Join-Path $work "host.err")
        # Windows PowerShell reports no ExitCode for a process whose handle was never read.
        $null = $run.Handle
        if (-not $run.WaitForExit(120000)) {
            $run.Kill()
            $failures.Add("The host consumer did not stop within 120 s")
        }
        elseif ($run.ExitCode -ne 0) {
            $failures.Add("The host consumer failed (exit code $($run.ExitCode)):`n$(Get-Content (Join-Path $work 'host.out') -Raw)`n$(Get-Content (Join-Path $work 'host.err') -Raw)")
        }
    }

    $directBuild = & dotnet build $directDir -nologo 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) {
        $failures.Add("The direct consumer does not build:`n$directBuild")
    }
    else {
        $directRun = Start-Process dotnet -ArgumentList "run", "--project", "`"$directDir`"", "--no-build" -NoNewWindow -PassThru `
            -RedirectStandardOutput (Join-Path $work "direct.out") -RedirectStandardError (Join-Path $work "direct.err")
        $null = $directRun.Handle
        if (-not $directRun.WaitForExit(120000)) {
            $directRun.Kill()
            $failures.Add("The direct consumer did not stop within 120 s")
        }
        elseif ($directRun.ExitCode -ne 0) {
            $failures.Add("The direct consumer failed (exit code $($directRun.ExitCode)):`n$(Get-Content (Join-Path $work 'direct.out') -Raw)`n$(Get-Content (Join-Path $work 'direct.err') -Raw)")
        }
    }

    $grpcBuild = & dotnet build $grpcDir -nologo 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) {
        $failures.Add("The gRPC-only package consumer does not build:`n$grpcBuild")
    }
    else {
        $grpcAssets = Get-Content (Join-Path $grpcDir "obj/project.assets.json") -Raw | ConvertFrom-Json
        $httpPackages = @($grpcAssets.libraries.PSObject.Properties | Where-Object {
            $_.Name -match '^Kaleido\.(Http|Process\.Http|Queryable\.Http|Registry\.Http|Registry\.Control\.Http|Hosting\.Http|Clients\.Http)[./]'
        })
        if ($httpPackages.Count -gt 0) { $failures.Add("The gRPC-only package consumer pulled HTTP adapters: $(($httpPackages | ForEach-Object Name) -join ', ')") }
        if ($grpcAssets.libraries.PSObject.Properties.Name -like 'Kaleido.Registry.Control.Grpc.Server/*') {
            $failures.Add("The direct gRPC-only package consumer pulled the optional central Registry authority")
        }
        $grpcRun = Start-Process dotnet -ArgumentList "run", "--project", "`"$grpcDir`"", "--no-build" -NoNewWindow -PassThru `
            -RedirectStandardOutput (Join-Path $work "grpc.out") -RedirectStandardError (Join-Path $work "grpc.err")
        $null = $grpcRun.Handle
        if (-not $grpcRun.WaitForExit(120000)) {
            $grpcRun.Kill()
            $failures.Add("The gRPC-only package consumer did not stop within 120 s")
        }
        elseif ($grpcRun.ExitCode -ne 0) {
            $failures.Add("The gRPC-only package consumer failed (exit code $($grpcRun.ExitCode)):`n$(Get-Content (Join-Path $work 'grpc.out') -Raw)`n$(Get-Content (Join-Path $work 'grpc.err') -Raw)")
        }
    }
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}

Stop-IfFailed "the consumers"

Write-Host "Packages $version`: complete release set and capability protos; contents, metadata, symbols and analyzer isolation pass; KAL2001 fails as expected; central/MCP, direct HTTP and gRPC-only package consumers start and answer without cross-protocol fallback."

# The last native command was the violation build, which fails by design; a pwsh step in GitHub
# Actions ends with that $LASTEXITCODE unless the script sets its own.
exit 0
