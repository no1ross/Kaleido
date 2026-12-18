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
    "Kaleido.Transport.Contracts",
    "Kaleido.Transport.Client",
    "Kaleido.Transport.AspNet",
    "Kaleido.Process",
    "Kaleido.Process.Server",
    "Kaleido.Process.Client",
    "Kaleido.Process.Hosting",
    "Kaleido.Queryable",
    "Kaleido.Queryable.Json",
    "Kaleido.Queryable.Client",
    "Kaleido.Queryable.Hosting",
    "Kaleido.Registry",
    "Kaleido.Registry.Server",
    "Kaleido.Registry.Client",
    "Kaleido.Registry.Hosting",
    "Kaleido.Registry.Router",
    "Kaleido.Hosting",
    "Kaleido.Hosting.AspNet",
    "Kaleido.Clients",
    "Kaleido.Mcp",
    "Kaleido.Observability.OpenTelemetry",
    "Kaleido.Provider",
    "Kaleido.Provider.InMemory",
    "Kaleido.Provider.MongoDB",
    "Kaleido.Provider.Redis",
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
using Kaleido.Clients;
using Kaleido.Contracts.Registry.V1;
using Kaleido.Eventing;
using Kaleido.Hosting.AspNet;
using Kaleido.Transport.Contracts;
using Kaleido.Transport.Client.Registration;
using Kaleido.Transport.AspNet;
using Kaleido.Mcp;
using Kaleido.Observability.OpenTelemetry;
using Kaleido.Process;
using Kaleido.Process.Client;
using Kaleido.Process.Execution;
using Kaleido.Transport.Contracts.Process;
using Kaleido.Process.Hosting;
using Kaleido.Provider.SQLite;
using Kaleido.Queryable.Client;
using Kaleido.Registry;
using Kaleido.Registry.Client;
using Kaleido.Registry.Hosting;
using Kaleido.Registry.Router;
using Kaleido.Registry.Server;
using Kaleido.Server;
using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Yarp.ReverseProxy.Configuration;

// Every runtime package in a clean consumer: a standalone registry and a service with HTTP, MCP and SQLite.
var database = Path.Combine(Path.GetTempPath(), "kaleido-consumer-" + Guid.NewGuid().ToString("N") + ".db");
var connection = "Data Source=" + database;

var registryBuilder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, EnvironmentName = "Development" });
var registryTime = new ManualTimeProvider();
registryBuilder.Services.AddSingleton<TimeProvider>(registryTime);
registryBuilder.Services.Configure<Microsoft.Extensions.Caching.Memory.MemoryCacheOptions>(options => options.Clock = registryTime);
registryBuilder.WebHost.UseUrls("http://127.0.0.1:0");
registryBuilder.Configuration["Kaleido:Http:Transport"] = "SecuredByPlatform";
registryBuilder.Services.AddKaleido(registryBuilder.Configuration, new()
{
    ServiceName = "registry",
    ServiceVersion = "1",
    Assemblies = [typeof(StartStep).Assembly],
    TypeFilter = _ => false,
})
    .AddCentralRegistry(serverOptions: new() { AuthorizationMode = KaleidoAuthorizationMode.None })
    .AddInMemoryRegistryStore();
var registryApp = registryBuilder.Build();
registryApp.MapKaleido();
await registryApp.StartAsync();

var registered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var availabilityRead = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
var gatewayTarget = new TaskCompletionSource<Uri>(TaskCreationOptions.RunContinuationsAsynchronously);
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, EnvironmentName = "Development" });
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
{
    ["Kaleido:Http:Transport"] = "SecuredByPlatform",
    ["Kaleido:Client:BaseUrl"] = registryApp.Urls.First(),
    // AddMcp() requires it: the agent's token is exchanged, never passed through (#574).
    ["Kaleido:Client:OnBehalfOfCalls"] = "Exchange",
});

builder.Services
    .AddKaleido(builder.Configuration, new()
    {
        ServiceName = "host",
        ServiceVersion = "1",
        Assemblies = [typeof(StartStep).Assembly],
    })
    .AddHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } })
    .AddRegistryHttpParticipation()
    .AddClients()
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

    var catalog = JsonSerializer.Deserialize<RegistryDocument>(await localResponse.Content.ReadAsStringAsync(), KaleidoJsonOptions.Options)
        ?? throw new Exception("local Registry catalog was missing");
    var combinedBuilder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, EnvironmentName = "Development" });
    combinedBuilder.WebHost.UseUrls("http://127.0.0.1:0");
    combinedBuilder.Configuration["Kaleido:Http:Transport"] = "SecuredByPlatform";
    combinedBuilder.Services.AddKaleido(combinedBuilder.Configuration, new()
    {
        ServiceName = "combined-registry", ServiceVersion = "1", Assemblies = [typeof(StartStep).Assembly], TypeFilter = _ => false,
    }).AddCentralRegistryRouter(new()
    {
        Targets = [new() { ServiceName = "host", ServiceVersion = "1", BaseUrl = app.Urls.First().TrimEnd('/') + "/" }],
    }, serverOptions: new() { AuthorizationMode = KaleidoAuthorizationMode.None }).AddInMemoryRegistryStore();
    await using var combined = combinedBuilder.Build();
    combined.MapKaleidoRegistryRouter();
    await combined.StartAsync();
    using var combinedHttp = new HttpClient { BaseAddress = new Uri(combined.Urls.First()) };
    using var combinedRegistration = await combinedHttp.PostAsJsonAsync("/registry/instances", new RegistryRegistration
    {
        Contract = catalog.Contract,
        Service = catalog.Services.Single().Id,
        BuildVersion = "1.0.0",
        InstanceId = Guid.NewGuid(),
        Processes = catalog.Services.Single().Processes,
        Queryables = catalog.Services.Single().Queryables,
    }, KaleidoJsonOptions.Options);
    if (!combinedRegistration.IsSuccessStatusCode)
    {
        Console.Error.WriteLine("combined Registry rejected its clean consumer publication");
        return 1;
    }

    var proxy = combined.Services.GetRequiredService<IProxyConfigProvider>();
    using var routeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    while (!proxy.GetConfig().Routes.Any(route => route.Match.Path == "/processes/steps/startstep"))
    {
        await Task.Delay(50, routeTimeout.Token);
    }

    var routeId = proxy.GetConfig().Routes.Single(route => route.Match.Path == "/processes/steps/startstep").RouteId;
    while (!((Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)combined).DataSources
        .SelectMany(source => source.Endpoints).Any(endpoint => endpoint.DisplayName == routeId))
    {
        await Task.Delay(50, routeTimeout.Token);
    }

    var routedSuccessfully = false;
    while (!routedSuccessfully && !routeTimeout.IsCancellationRequested)
    {
        using var routed = new HttpRequestMessage(HttpMethod.Post, "/processes/steps/startstep")
        {
            Content = JsonContent.Create(new { processStep = new { } }),
        };
        routed.Headers.TryAddWithoutValidation(KaleidoTargetHeaders.ServiceName, "host");
        routed.Headers.TryAddWithoutValidation(KaleidoTargetHeaders.ServiceVersion, "1");
        using var viaRouter = await combinedHttp.SendAsync(routed);
        routedSuccessfully = viaRouter.IsSuccessStatusCode;
        if (!routedSuccessfully)
        {
            if (viaRouter.StatusCode != System.Net.HttpStatusCode.BadRequest)
            {
                break;
            }

            await Task.Delay(50, routeTimeout.Token);
        }
    }

    if (!routedSuccessfully)
    {
        Console.Error.WriteLine("combined Registry/YARP route did not run a published Process step");
        return 1;
    }

    await combined.StopAsync();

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
    <PackageReference Include="Kaleido.Hosting.AspNet" Version="$version" />
    <PackageReference Include="Kaleido.Clients" Version="$version" />
    <PackageReference Include="Kaleido.Provider.SQLite" Version="$version" />
  </ItemGroup>
</Project>
"@ | Set-Content (Join-Path $directDir "Direct.csproj")

    @"
using Kaleido;
using Kaleido.Clients;
using Kaleido.Hosting.AspNet;
using Kaleido.Process;
using Kaleido.Process.Client;
using Kaleido.Process.Execution;
using Kaleido.Provider.SQLite;
using Kaleido.Server;

// No central Registry host or participation is created in this process.
var database = Path.Combine(Path.GetTempPath(), "kaleido-direct-" + Guid.NewGuid().ToString("N") + ".db");
var connection = "Data Source=" + database;
var targetBuilder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, EnvironmentName = "Development" });
targetBuilder.WebHost.UseUrls("http://127.0.0.1:0");
targetBuilder.Configuration["Kaleido:Http:Transport"] = "SecuredByPlatform";
targetBuilder.Services.AddKaleido(targetBuilder.Configuration, new()
{
    ServiceName = "host",
    ServiceVersion = "1",
    Assemblies = [typeof(StartStep).Assembly],
})
    .AddHosting(new() { Server = new() { AuthorizationMode = KaleidoAuthorizationMode.None } })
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

    var consumerBuilder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, EnvironmentName = "Development" });
    consumerBuilder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Kaleido:Http:Transport"] = "SecuredByPlatform",
        ["Kaleido:Client:Targets:0:ServiceName"] = "host",
        ["Kaleido:Client:Targets:0:ServiceVersion"] = "1",
        ["Kaleido:Client:Targets:0:BaseUrl"] = targetApp.Urls.First(),
    });
    consumerBuilder.Services.AddKaleido(consumerBuilder.Configuration, new()
    {
        ServiceName = "consumer",
        ServiceVersion = "1",
        Assemblies = [typeof(StartStep).Assembly],
        TypeFilter = _ => false,
    }).AddClients();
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

}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}

Stop-IfFailed "the consumers"

Write-Host "Packages $version`: complete HTTP release set; contents, metadata, symbols and analyzer isolation pass; KAL2001 fails as expected; central/MCP and direct HTTP package consumers start and answer."

# The last native command was the violation build, which fails by design; a pwsh step in GitHub
# Actions ends with that $LASTEXITCODE unless the script sets its own.
exit 0
