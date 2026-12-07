[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$python = if ([System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([System.Runtime.InteropServices.OSPlatform]::Windows)) { 'python' } else { 'python3' }
$packages = Join-Path $repo 'artifacts/grpc-proto-python'
$processProto = Join-Path $repo 'src/Capabilities/Process/Kaleido.Process.Grpc/Protos/process.proto'
$registryProto = Join-Path $repo 'src/Capabilities/Registry/Kaleido.Registry.Grpc/Protos/registry.proto'
$queryableProto = Join-Path $repo 'src/Capabilities/Queryable/Kaleido.Queryable.Grpc/Protos/queryable.proto'
$assembly = Join-Path $repo "tests/Composed/Hosts/Kaleido.Hosting.DualTransport.FunctionalTests/bin/$Configuration/net10.0/Kaleido.Hosting.DualTransport.FunctionalTests.dll"

& $python -m pip install --disable-pip-version-check --no-input --upgrade --target $packages -r (Join-Path $PSScriptRoot 'python-requirements.txt')
if ($LASTEXITCODE -ne 0) { throw 'Python gRPC packages could not be installed.' }

$env:PYTHONPATH = $packages
& $python -m grpc_tools.protoc "--proto_path=$(Split-Path $processProto -Parent)" "--python_out=$packages" "--grpc_python_out=$packages" $processProto
if ($LASTEXITCODE -ne 0) { throw 'The capability proto could not generate a Python client.' }
& $python -m grpc_tools.protoc "--proto_path=$(Split-Path $registryProto -Parent)" "--python_out=$packages" "--grpc_python_out=$packages" $registryProto
if ($LASTEXITCODE -ne 0) { throw 'The Registry proto could not generate a Python client.' }
& $python -m grpc_tools.protoc "--proto_path=$(Split-Path $queryableProto -Parent)" "--python_out=$packages" "--grpc_python_out=$packages" $queryableProto
if ($LASTEXITCODE -ne 0) { throw 'The Queryable proto could not generate a Python client.' }

if (-not (Test-Path $assembly)) { throw "Build the gRPC functional tests in $Configuration before running proto interop." }
$env:KALEIDO_GRPC_PYTHON = (Get-Command $python -ErrorAction Stop).Source
$env:KALEIDO_GRPC_PYTHON_PACKAGES = $packages
$env:KALEIDO_GRPC_PYTHON_SCRIPT = Join-Path $PSScriptRoot 'proto-client.py'
& dotnet $assembly --filter-method '*ProductionTlsAlpn_IndependentPythonUsesRealAdapters'
if ($LASTEXITCODE -ne 0) { throw 'The independent Python gRPC client did not complete the test journey.' }
