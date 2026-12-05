<#
.SYNOPSIS
    Builds OpenDeploy into artifacts\opendeploy: OpenDeployConsole.exe (the desktop
    console), opendeploy.exe (command line), opendeploy-server.exe (the Windows service),
    and the runners copied to target computers (runners\win-x64 and runners\win-x86).

.DESCRIPTION
    The runners are built with Native AOT, which makes small exes that need no .NET
    on the target. Native AOT needs the C++ build tools: in the Visual Studio
    Installer, the "Desktop development with C++" workload. Without them, use -NoAot
    to build the runners as larger self-contained .NET files instead.

.EXAMPLE
    .\build.ps1
    .\build.ps1 -NoAot
#>
[CmdletBinding()]
param(
    [switch] $NoAot,
    [string] $Configuration = 'Release',
    [string] $Output = (Join-Path $PSScriptRoot 'artifacts\opendeploy')
)
$ErrorActionPreference = 'Stop'

# Note: '-p:Name=Value' options must stay quoted. Unquoted, PowerShell takes
# -p: as one of its own parameters when they pass through this function.
function Invoke-Dotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) failed (exit code $LASTEXITCODE)." }
}

if (Test-Path $Output) { Remove-Item $Output -Recurse -Force }

Write-Host 'Building opendeploy.exe' -ForegroundColor Cyan
Invoke-Dotnet publish (Join-Path $PSScriptRoot 'src\OpenDeploy.Cli') -c $Configuration -r win-x64 --self-contained `
    '-p:PublishSingleFile=true' '-p:DebugType=none' -o $Output

Write-Host 'Building opendeploy-server.exe' -ForegroundColor Cyan
Invoke-Dotnet publish (Join-Path $PSScriptRoot 'src\OpenDeploy.Server') -c $Configuration -r win-x64 --self-contained `
    '-p:PublishSingleFile=true' '-p:EnableCompressionInSingleFile=true' '-p:DebugType=none' -o $Output

Write-Host 'Building OpenDeployConsole.exe' -ForegroundColor Cyan
Invoke-Dotnet publish (Join-Path $PSScriptRoot 'src\OpenDeploy.Desktop') -c $Configuration -r win-x64 --self-contained `
    '-p:PublishSingleFile=true' '-p:IncludeNativeLibrariesForSelfExtract=true' '-p:EnableCompressionInSingleFile=true' '-p:DebugType=none' -o $Output

foreach ($rid in 'win-x64', 'win-x86') {
    Write-Host "Building the $rid runner" -ForegroundColor Cyan
    $out = Join-Path $Output "runners\$rid"
    $runner = Join-Path $PSScriptRoot 'src\OpenDeploy.Runner'
    if ($NoAot) {
        Invoke-Dotnet publish $runner -c $Configuration -r $rid --self-contained '-p:PublishAot=false' '-p:PublishSingleFile=true' `
            '-p:PublishTrimmed=true' '-p:EnableCompressionInSingleFile=true' '-p:IncludeNativeLibrariesForSelfExtract=true' '-p:DebugType=none' -o $out
    } else {
        Invoke-Dotnet publish $runner -c $Configuration -r $rid '-p:DebugType=none' -o $out
    }
    Get-ChildItem $out -Exclude 'ODRunner.exe' | Remove-Item -Recurse -Force
}

$size = { param($p) '{0:N1} MB' -f ((Get-Item $p).Length / 1MB) }
Write-Host ''
Write-Host "Built into $Output" -ForegroundColor Green
Write-Host ("  opendeploy.exe               {0}" -f (& $size (Join-Path $Output 'opendeploy.exe')))
Write-Host ("  opendeploy-server.exe        {0}" -f (& $size (Join-Path $Output 'opendeploy-server.exe')))
Write-Host ("  OpenDeployConsole.exe        {0}" -f (& $size (Join-Path $Output 'OpenDeployConsole.exe')))
foreach ($rid in 'win-x64', 'win-x86') {
    Write-Host ("  runners\$rid\ODRunner.exe   {0}" -f (& $size (Join-Path $Output "runners\$rid\ODRunner.exe")))
}
