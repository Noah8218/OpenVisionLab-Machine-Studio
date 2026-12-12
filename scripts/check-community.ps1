# Inspect a standalone source tree or its published application. Never approve or change assets.
[CmdletBinding()]
param([string]$SourceRoot,[string]$AppDirectory)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if (!$SourceRoot) { $SourceRoot = Split-Path -Parent $PSScriptRoot }
$root=[IO.Path]::GetFullPath($SourceRoot).TrimEnd('\')
$expected=Get-Content -LiteralPath "$root/modules/catalog.json" -Raw -Encoding UTF8 | ConvertFrom-Json
$assemblyNames=@($expected.modules | ForEach-Object { $_.assembly })
$shared=@($expected.shared)
if (($assemblyNames | Sort-Object -Unique).Count -ne $assemblyNames.Count -or
    ($expected.modules.id | Sort-Object -Unique).Count -ne $assemblyNames.Count) { throw 'Duplicate extension in the catalog.' }
$projects=@(Get-ChildItem "$root/src","$root/modules/src" -Recurse -File -Filter '*.csproj' |
    Where-Object { $_.FullName -notmatch '\\(obj|bin)\\|_wpftmp\.csproj$' })
$names=@($projects.BaseName)
$solution=[IO.File]::ReadAllText("$root/OpenVisionLab.MachineStudio.sln")
if (Test-Path -LiteralPath "$root/private") { throw 'Unexpected non-distribution directory.' }
$known=Get-Content "$root/modules/projects.txt" -Encoding UTF8
foreach($declared in $known) {
    if (!$solution.Contains('"' + $declared.Replace('/','\') + '"') -or !(Test-Path -LiteralPath "$root/$declared")) {
        throw "Missing project: $declared"
    }
}
if($projects.Count -ne $known.Count){throw 'Unexpected project count.'}
$solutionProjects=@([regex]::Matches($solution,'(?mi)^Project\(.*?"([^"]+\.csproj)"') | ForEach-Object { $_.Groups[1].Value.Replace('\','/') })
if(Compare-Object $known $solutionProjects){throw 'Solution project set differs from catalog.'}
foreach($project in $projects) {
    $name=$project.BaseName
    $xml=[xml][IO.File]::ReadAllText($project.FullName)
    foreach($ref in $xml.SelectNodes('//ProjectReference')) {
        $resolved=[IO.Path]::GetFullPath((Join-Path $project.DirectoryName $ref.Include))
        if($resolved -notin $projects.FullName){throw "Reference outside community solution: $name => $resolved"}
    }
    foreach($friend in $xml.SelectNodes('//InternalsVisibleTo')){
        if($friend.Include -notin $names){throw "Unknown friend assembly in $name"}
    }
    if($name -in $assemblyNames) {
        $entry=Get-Content -LiteralPath "$($project.DirectoryName)/module.json" -Raw -Encoding UTF8 | ConvertFrom-Json
        if($entry.assembly -ne "$name.dll" -or $entry.id -notin $expected.modules.id){throw "Unexpected module: $name"}
    }
}
if(@($assemblyNames|Where-Object {$_ -notin $names}).Count){throw 'Missing module project.'}
if($AppDirectory){
    $app=(Resolve-Path -LiteralPath $AppDirectory).Path
    $manifests=@(Get-ChildItem -LiteralPath "$app/Modules" -Filter 'module.json' -Recurse -File)
    $loaded=@()
    $allowedFiles=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach($manifest in $manifests){
        $data=Get-Content $manifest.FullName -Encoding UTF8 -Raw|ConvertFrom-Json
        $row=@($expected.modules|Where-Object { $_.id -eq $data.id })
        if($row.Count -ne 1 -or $row[0].folder -ne $manifest.Directory.Name -or $row[0].assembly+'.dll' -ne $data.assembly -or
            !(Test-Path -LiteralPath "$($manifest.DirectoryName)/$($data.assembly)")){throw "Invalid module: $($data.id)"}
        $module=$row[0]
        foreach($name in @('module.json',$data.assembly,"$($module.assembly).deps.json") + @($module.libraries)){
            [void]$allowedFiles.Add((Join-Path $manifest.DirectoryName $name))
        }
        if($data.PSObject.Properties['requires']){
            foreach($id in $data.requires){if($id -notin $expected.modules.id){throw "Missing dependency: $id"}}
        }
        $authoritative = Join-Path $root "modules/src/$($row[0].assembly)/module.json"
        if((Get-FileHash -LiteralPath $authoritative).Hash -ne (Get-FileHash -LiteralPath $manifest.FullName).Hash){
            throw "Module manifest differs from source: $($data.id)"
        }
        if ($data.PSObject.Properties['localization']){
            if ($data.localization -ne 'module-text.tsv') {throw "Unknown resource name for $($data.id)"}
            $resource=Join-Path $manifest.DirectoryName $data.localization
            [void]$allowedFiles.Add($resource)
            if ((Get-FileHash -LiteralPath $resource).Hash -ne (Get-FileHash -LiteralPath (Join-Path (Split-Path $authoritative) $data.localization)).Hash){
                throw "Text catalog differs from source: $($data.id)"
            }
        }
        if ($data.PSObject.Properties['examples']){
            if ($data.examples -ne 'Examples'){throw "Unknown example folder for $($data.id)"}
            $folder=Join-Path $manifest.DirectoryName $data.examples
            $index=Import-Csv -LiteralPath (Join-Path $folder 'example-list.tsv') -Delimiter "`t" -Encoding UTF8
            foreach($entry in $index) {
                if($entry.File -notmatch '^[a-zA-Z0-9_-]+\.ovmachine$' -or !(Test-Path -LiteralPath (Join-Path $folder $entry.File) -PathType Leaf)){
                    throw "Missing or invalid template: $($entry.File)"
                }
            }
            foreach($name in @('example-list.tsv','example-cards.json') + @($index.File)){
                $example = Join-Path $folder $name
                [void]$allowedFiles.Add($example)
                if ((Get-FileHash -LiteralPath $example).Hash -ne (Get-FileHash -LiteralPath (Join-Path (Split-Path $authoritative) "Examples/$name")).Hash) {
                    throw "Template differs from source: $name"
                }
            }
        }
        $loaded+=$data.id
    }
    if(Compare-Object $expected.modules.id $loaded){throw 'Application modules differ from catalog.'}
    foreach($name in $shared){
        [void]$allowedFiles.Add((Join-Path $app "Modules\Shared\$name.dll"))
    }
    $actualFiles=@(Get-ChildItem -LiteralPath "$app/Modules" -Recurse -Force -File | ForEach-Object { $_.FullName })
    if (Compare-Object @($allowedFiles) $actualFiles){throw 'Unexpected or missing extension payload files.'}
    foreach($dll in Get-ChildItem -LiteralPath $app -Filter 'OpenVisionLab.*.dll' -File -Recurse){
        if($dll.BaseName -notin $names){throw "Unexpected assembly: $($dll.Name)"}
    }
    Write-Host "Verified $($loaded.Count) module manifests in $app"
}
Write-Host "Verified $($projects.Count) projects with $($assemblyNames.Count) extension assemblies."
