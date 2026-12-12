# Creates a local runnable folder from this source tree. Distribution approval is a separate gate.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputRoot, [string]$ArtifactsPath)
$ErrorActionPreference='Stop'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
$root=Split-Path -Parent $PSScriptRoot
$app=[IO.Path]::GetFullPath($OutputRoot)
if(Test-Path -LiteralPath $app){throw "Select a new destination: $app"}
if(!$ArtifactsPath){ $ArtifactsPath="$app.build" }
$artifacts=[IO.Path]::GetFullPath($ArtifactsPath)
if(($artifacts+'\').StartsWith(($app+'\'),[StringComparison]::OrdinalIgnoreCase)){throw 'Keep build intermediates outside the application folder.'}
& "$root/scripts/check-community.ps1" -SourceRoot $root
& "$root/scripts/verify-asset-provenance.ps1"
Push-Location -LiteralPath $root
try {
    $flags=@('-c','Release','--artifacts-path',$artifacts,'-nodeReuse:false','-p:DebugType=None','-p:DebugSymbols=false','-nologo','-v:minimal')
    & dotnet build OpenVisionLab.MachineStudio.sln @flags "-p:ModulesDeployRoot=$app\Modules"
    if($LASTEXITCODE){throw 'Community solution build failed.'}
    & dotnet publish src/OpenVisionLab.MachineStudio/OpenVisionLab.MachineStudio.csproj @flags -o $app
    if($LASTEXITCODE){throw 'Studio publish failed.'}
    & "$root/scripts/check-community.ps1" -SourceRoot $root -AppDirectory $app
    Write-Host "Run $app\OpenVisionLab.MachineStudio.exe"
}finally{Pop-Location}
