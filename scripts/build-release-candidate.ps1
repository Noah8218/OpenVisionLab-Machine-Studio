[CmdletBinding()]
param(
    [string] $ArtifactDirectory = 'artifacts\release-candidate',
    [switch] $SelfContained,
    [switch] $Community
)

$ErrorActionPreference = 'Stop'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$repoRoot = Split-Path -Parent $PSScriptRoot
$solutionPath = Join-Path $repoRoot 'OpenVisionLab.MachineStudio.sln'
$projectPath = Join-Path $repoRoot 'src\OpenVisionLab.MachineStudio\OpenVisionLab.MachineStudio.csproj'
$artifactRoot = if ([System.IO.Path]::IsPathRooted($ArtifactDirectory)) {
    [System.IO.Path]::GetFullPath($ArtifactDirectory)
}
else {
    [System.IO.Path]::GetFullPath((Join-Path $repoRoot $ArtifactDirectory))
}

if (Test-Path -LiteralPath $artifactRoot) {
    throw "Release artifact directory already exists: $artifactRoot"
}

$sourceStatus = @(& git -C $repoRoot status --porcelain=v1)
if ($LASTEXITCODE -ne 0) {
    throw 'Could not read Git working-tree state.'
}
if ($sourceStatus.Count -ne 0) {
    throw 'Release candidate requires a clean Git working tree.'
}

& (Join-Path $PSScriptRoot 'verify-asset-provenance.ps1') -RequireDistributionApproved
if ($Community) {
    & (Join-Path $PSScriptRoot 'check-community.ps1') -SourceRoot $repoRoot
}

$sourceCommit = (& git -C $repoRoot rev-parse HEAD).Trim()
$sourceBranch = & git -C $repoRoot branch --show-current
$sourceBranch = if ($null -eq $sourceBranch) { '' } else { $sourceBranch.Trim() }
$releaseTag = if ($env:GITHUB_REF_TYPE -eq 'tag') { $env:GITHUB_REF_NAME } else { $null }
[xml] $buildProperties = Get-Content -Raw -LiteralPath (Join-Path $repoRoot 'Directory.Build.props')
$productVersion = [string] $buildProperties.Project.PropertyGroup.Version
if ($productVersion -notmatch '^\d+\.\d+\.\d+(?:-dev\.\d+)?$') {
    throw "Unsupported product version: $productVersion"
}
if ($releaseTag -and ($releaseTag -cne "v$productVersion" -or $productVersion.Contains('-'))) {
    throw "The release tag must match the stable product version."
}

$publishKind = if ($SelfContained) { 'self-contained' } else { 'framework-dependent' }
$packageName = if ($SelfContained) {
    "OpenVisionLab.MachineStudio-$productVersion-windows-x64-self-contained"
}
else {
    "OpenVisionLab.MachineStudio-$productVersion-windows-framework-dependent"
}
$scratchRoot = [System.IO.Path]::GetFullPath("$artifactRoot.scratch")
if (Test-Path -LiteralPath $scratchRoot) {
    throw "Release scratch directory already exists: $scratchRoot"
}
$publishRoot = Join-Path $scratchRoot 'publish'
$stagingRoot = Join-Path $scratchRoot 'staging'
$packageRoot = Join-Path $stagingRoot $packageName
$extractRoot = Join-Path $scratchRoot 'extracted'
$archivePath = Join-Path $artifactRoot "$packageName.zip"
$vulnerablePath = Join-Path $artifactRoot 'nuget-vulnerable.json'
$deprecatedPath = Join-Path $artifactRoot 'nuget-deprecated.json'

New-Item -ItemType Directory -Force -Path $artifactRoot | Out-Null
$tempRoot = Join-Path $scratchRoot 'temp'
New-Item -ItemType Directory -Force -Path $tempRoot | Out-Null
$env:TEMP = $tempRoot
$env:TMP = $tempRoot

$restoreArguments = @($solutionPath)
if ($SelfContained) {
    $restoreArguments += @('--runtime', 'win-x64')
}
& dotnet restore @restoreArguments
if ($LASTEXITCODE -ne 0) {
    throw "Restore failed with exit code $LASTEXITCODE."
}

$editionArguments = @()
if ($Community) {
    $editionArguments = @("-p:ModulesDeployRoot=$publishRoot\Modules", '-p:DebugType=None', '-p:DebugSymbols=false')
}
& dotnet build $solutionPath -c Release --no-restore -p:ContinuousIntegrationBuild=true @editionArguments
if ($LASTEXITCODE -ne 0) {
    throw "Release build failed with exit code $LASTEXITCODE."
}

$hasTests = Select-String -LiteralPath $solutionPath -Pattern '\.Tests\.csproj"' -Quiet
if ($hasTests) {
    & dotnet test $solutionPath -c Release --no-build --no-restore --filter 'Category!=Evidence&Category!=IsolatedDesktop'
    if ($LASTEXITCODE -ne 0) { throw "Release tests failed with exit code $LASTEXITCODE." }
}

& dotnet list $projectPath package --vulnerable --include-transitive --format json > $vulnerablePath
if ($LASTEXITCODE -ne 0) {
    throw "NuGet vulnerability audit failed with exit code $LASTEXITCODE."
}
& dotnet list $projectPath package --deprecated --include-transitive --format json > $deprecatedPath
if ($LASTEXITCODE -ne 0) {
    throw "NuGet deprecation audit failed with exit code $LASTEXITCODE."
}

$vulnerableJson = Get-Content -Raw -LiteralPath $vulnerablePath
$deprecatedJson = Get-Content -Raw -LiteralPath $deprecatedPath
if ($vulnerableJson -match '"vulnerabilities"') {
    throw 'NuGet vulnerability audit reported one or more findings.'
}
if ($deprecatedJson -match '"deprecationReasons"') {
    throw 'NuGet deprecation audit reported one or more findings.'
}

# 게시는 복원을 다시 한다. 프로젝트가 게시 때만 win-x64 ReadyToRun을 켜므로(OpenVisionLab.MachineStudio.csproj),
# 앞의 RID 없는 복원에는 그 대상과 crossgen 꾸러미가 없다.
$publishArguments = @(
    $projectPath,
    '-c', 'Release',
    '-p:ContinuousIntegrationBuild=true',
    '-p:DebugType=None', '-p:DebugSymbols=false', '-p:EditionOverlay=',
    '--artifacts-path', (Join-Path $scratchRoot 'publish-artifacts'),
    '-o', $publishRoot
)
if ($SelfContained) {
    $publishArguments += @('-r', 'win-x64', '--self-contained', 'true')
}
& dotnet publish @publishArguments
if ($LASTEXITCODE -ne 0) {
    throw "Release publish failed with exit code $LASTEXITCODE."
}

$requiredFiles = @(
    'OpenVisionLab.MachineStudio.exe',
    'OpenVisionLab.MachineStudio.dll',
    'OpenVisionLab.MachineStudio.runtimeconfig.json',
    'Samples/AutomaticTransferCell.ovmachine',
    'LICENSE.txt',
    'NOTICE.txt',
    'THIRD-PARTY-NOTICES.md',
    'ASSET-PROVENANCE.json',
    'THIRD-PARTY-NOTICES/WPF-UI-LICENSE.md',
    'THIRD-PARTY-NOTICES/WPF-UI-THIRD-PARTY-NOTICES.txt'
)
$missingFiles = @($requiredFiles | Where-Object {
    -not (Test-Path -LiteralPath (Join-Path $publishRoot $_) -PathType Leaf)
})
if ($missingFiles.Count -ne 0) {
    throw "Published payload is incomplete: $($missingFiles -join ', ')"
}

$executable = Get-Item -LiteralPath (Join-Path $publishRoot 'OpenVisionLab.MachineStudio.exe')
if ($Community) {
    & (Join-Path $PSScriptRoot 'check-community.ps1') -SourceRoot $repoRoot -AppDirectory $publishRoot
} elseif (Test-Path -LiteralPath (Join-Path $publishRoot 'Modules')) { throw 'Unexpected module directory in public package.' }
foreach ($file in Get-ChildItem -LiteralPath $publishRoot -File -Recurse -Force) {
    $isExtension = $Community -and $file.FullName.StartsWith((Join-Path $publishRoot 'Modules\'), [StringComparison]::OrdinalIgnoreCase)
    if ($file.Name -match '\.(pdb|cs|csproj|suo|user|trx|key|pfx)$|^OpenVisionLab\..*\.Tests\.' -or
        (!$isExtension -and $file.Name -match '^OpenVisionLab\..*\.Modules\.|^module\.json$')) {
        throw "Unexpected file in public package: $($file.Name)"
    }
}

# A previous build may have left CodeView paths in a DLL even when no PDB is copied.
Add-Type -AssemblyName System.Reflection.Metadata
foreach ($assembly in Get-ChildItem -LiteralPath $publishRoot -Filter 'OpenVisionLab*.dll' -File -Recurse) {
    $stream = $assembly.OpenRead()
    try {
        $pe = [System.Reflection.PortableExecutable.PEReader]::new($stream)
        try {
            foreach ($entry in $pe.ReadDebugDirectory()) {
                if ($entry.Type -eq 'EmbeddedPortablePdb' -or
                    ($entry.Type -eq 'CodeView' -and [IO.Path]::IsPathRooted($pe.ReadCodeViewDebugDirectoryData($entry).Path))) {
                    throw "Unexpected debug data in $($assembly.Name)"
                }
            }
            $metadata = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
            foreach ($reference in $metadata.AssemblyReferences) {
                $name = $metadata.GetString($metadata.GetAssemblyReference($reference).Name)
                if ($name.StartsWith('OpenVisionLab.') -and !(Test-Path -LiteralPath (Join-Path $publishRoot "$name.dll") -PathType Leaf)) {
                    if ($Community -and $assembly.DirectoryName -ne $publishRoot -and
                        ((Test-Path -LiteralPath (Join-Path $assembly.DirectoryName "$name.dll") -PathType Leaf) -or
                         (Test-Path -LiteralPath (Join-Path $publishRoot "Modules\Shared\$name.dll") -PathType Leaf))) { continue }
                    throw "Unresolved product reference $name in $($assembly.Name)"
                }
            }
        } finally { $pe.Dispose() }
    } finally { $stream.Dispose() }
}
if ($executable.VersionInfo.ProductVersion -ne "$productVersion+g$sourceCommit.clean") {
    throw "Published product version is not the exact clean source commit: $($executable.VersionInfo.ProductVersion)."
}

$publishPrefixLength = $publishRoot.TrimEnd('\').Length + 1
$payloadFiles = @(
    Get-ChildItem -LiteralPath $publishRoot -Recurse -File |
        Sort-Object FullName |
        ForEach-Object {
            [pscustomobject] [ordered]@{
                path = $_.FullName.Substring($publishPrefixLength).Replace('\', '/')
                sizeBytes = $_.Length
                sha256 = (Get-FileHash -Algorithm SHA256 -LiteralPath $_.FullName).Hash
            }
        })

if (@(& git -C $repoRoot status --porcelain=v1).Count -ne 0) {
    throw 'Build or publish changed the tracked working tree.'
}

New-Item -ItemType Directory -Force -Path $packageRoot | Out-Null
Copy-Item -Path "$publishRoot\*" -Destination $packageRoot -Recurse

$manifest = [ordered]@{
    schemaVersion = '1.0'
    applicationName = 'OpenVisionLab Machine Studio'
    applicationVersion = $productVersion
    publicationState = if ($releaseTag) { 'tagged-release-candidate' } else { 'ci-release-candidate' }
    releaseTag = $releaseTag
    signed = $false
    installer = $false
    configuration = 'Release'
    targetFramework = 'net8.0-windows'
    publishKind = $publishKind
    runtimeIdentifier = 'win-x64'
    runtimePrerequisite = if ($SelfContained) {
        'None; the win-x64 self-contained payload carries the .NET runtime.'
    }
    else {
        'Microsoft.WindowsDesktop.App 8.0.0 or compatible roll-forward'
    }
    gitCommit = $sourceCommit
    gitBranch = $sourceBranch
    gitWorkingTree = 'clean'
    dotNetSdkVersion = (& dotnet --version).Trim()
    osArchitecture = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
    processArchitecture = [System.Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString()
    assemblyFileVersion = $executable.VersionInfo.FileVersion
    assemblyProductVersion = $executable.VersionInfo.ProductVersion
    vulnerablePackageFindings = 0
    deprecatedPackageFindings = 0
    requiredFiles = $requiredFiles
    payloadFileCount = $payloadFiles.Count
    payloadTotalBytes = [long] (($payloadFiles | Measure-Object sizeBytes -Sum).Sum)
    payloadFiles = $payloadFiles
}
$manifestPath = Join-Path $packageRoot 'release-manifest.json'
$manifest | ConvertTo-Json -Depth 8 | Set-Content -Encoding utf8 -LiteralPath $manifestPath
$manifestSha256 = (Get-FileHash -Algorithm SHA256 -LiteralPath $manifestPath).Hash

Compress-Archive -Path $packageRoot -DestinationPath $archivePath -CompressionLevel Optimal
$archiveSha256 = (Get-FileHash -Algorithm SHA256 -LiteralPath $archivePath).Hash
Expand-Archive -LiteralPath $archivePath -DestinationPath $extractRoot

$extractedPackageRoot = Join-Path $extractRoot $packageName
$extractedManifestPath = Join-Path $extractedPackageRoot 'release-manifest.json'
$extractedManifestSha256 = (Get-FileHash -Algorithm SHA256 -LiteralPath $extractedManifestPath).Hash
if ($extractedManifestSha256 -ne $manifestSha256) {
    throw 'Extracted release manifest hash does not match the packaged manifest.'
}

$extractedPrefixLength = $extractedPackageRoot.TrimEnd('\').Length + 1
$extractedFiles = @(
    Get-ChildItem -LiteralPath $extractedPackageRoot -Recurse -File |
        Where-Object { $_.FullName -ne $extractedManifestPath } |
        Sort-Object FullName |
        ForEach-Object {
            [pscustomobject] [ordered]@{
                path = $_.FullName.Substring($extractedPrefixLength).Replace('\', '/')
                sizeBytes = $_.Length
                sha256 = (Get-FileHash -Algorithm SHA256 -LiteralPath $_.FullName).Hash
            }
        })

$payloadByPath = @{}
foreach ($file in $payloadFiles) {
    $payloadByPath[$file.path] = $file
}
$extractedByPath = @{}
foreach ($file in $extractedFiles) {
    $extractedByPath[$file.path] = $file
}
$archiveDifferences = @()
foreach ($path in @($payloadByPath.Keys + $extractedByPath.Keys | Sort-Object -Unique)) {
    $sourceFile = $payloadByPath[$path]
    $extractedFile = $extractedByPath[$path]
    if ($null -eq $sourceFile -or
        $null -eq $extractedFile -or
        [long] $sourceFile.sizeBytes -ne [long] $extractedFile.sizeBytes -or
        $sourceFile.sha256 -ne $extractedFile.sha256) {
        $archiveDifferences += $path
    }
}
if ($archiveDifferences.Count -ne 0) {
    throw "Extracted archive payload differs: $($archiveDifferences -join ', ')"
}

$verification = [ordered]@{
    schemaVersion = '1.0'
    passed = $true
    applicationVersion = $productVersion
    releaseTag = $releaseTag
    gitCommit = $sourceCommit
    gitWorkingTree = 'clean'
    buildExitCode = 0
    testExitCode = if ($hasTests) { 0 } else { $null }
    vulnerablePackageFindings = 0
    deprecatedPackageFindings = 0
    payloadFileCount = $payloadFiles.Count
    archivePayloadDifferenceCount = 0
    archiveName = [System.IO.Path]::GetFileName($archivePath)
    archiveSha256 = $archiveSha256
    manifestSha256 = $manifestSha256
    extractedManifestSha256 = $extractedManifestSha256
}
$verificationPath = Join-Path $artifactRoot 'release-verification.json'
$verification | ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8 -LiteralPath $verificationPath
@(
    "SHA256 ($([System.IO.Path]::GetFileName($archivePath))) = $archiveSha256",
    "SHA256 (release-manifest.json) = $manifestSha256"
) | Set-Content -Encoding ascii -LiteralPath (Join-Path $artifactRoot 'SHA256SUMS.txt')

Write-Host "Release candidate archive: $archivePath"
Write-Host "Release candidate SHA-256: $archiveSha256"
Write-Host "Manifest SHA-256: $manifestSha256"
Write-Host "Payload files: $($payloadFiles.Count)"
Write-Host "Archive extraction differences: 0"
