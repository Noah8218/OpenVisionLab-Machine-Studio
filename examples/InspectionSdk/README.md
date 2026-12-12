# Build a Machine Studio inspection module

[한국어](README.ko.md)

Inspect one saved Mono8 frame with a separate program, then read the virtual camera’s OK or NG decision from JSON. This example creates a new camera for each command. It leaves open recipes and their history untouched.

## Try it with the console host

Use Windows, PowerShell and the .NET 8 SDK. From the repository root, run these commands in order. Stop if any build fails.

~~~powershell
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
Set-Location .\examples\InspectionSdk
dotnet build .\Check -c Release
$studio = (Resolve-Path .\Check\bin\Release\net8.0).Path
$module = Join-Path $studio 'Modules\MeanInspection'
dotnet build .\Module -c Release "-p:MachineStudioDir=$studio" -o $module
dotnet publish .\Inspector -c Release -o $module
dotnet "$studio\Check.dll"
~~~

[Check](Check/Program.cs) loads the module from disk using the Studio loader. The four bytes 0, 100, 100 and 200 have a mean of 100. The check expects OK at threshold 100 and NG at 101. Two diagnostic messages confirm that an invalid frame size and an attempt to overwrite the input were rejected. Look for `PASS` and the printed folder containing `OK.json` and `NG.json`.

## Run it in Studio

Close Studio. Set `$studio` to the absolute path of a writable build folder containing `OpenVisionLab.MachineStudio.dll` and the matching SDK assemblies. Run the three lines starting with `$module =` above against that folder. Use a fresh module folder and keep all generated files together. Only install trusted modules. They run inside Studio with your account’s permissions.

~~~powershell
$work = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid()))
$frame = Join-Path $work 'frame.raw'
$result = Join-Path $work 'result.json'
[IO.File]::WriteAllBytes($frame, [byte[]](0,100,100,200))
dotnet "$studio\OpenVisionLab.MachineStudio.dll" --inspect-mono8 $frame 2 2 100 $result
if ($LASTEXITCODE -ne 0) { throw "Inspection failed ($LASTEXITCODE)" }
Get-Content -Raw $result | ConvertFrom-Json
~~~

Expect `Mean = 100`, `Decision = OK` and `State = FrameReady`. Supply your own headerless, tightly packed Mono8 file, width, height, threshold (0–255) and a **new** output filename. The frame must contain exactly width × height bytes, at most 16 MiB. Exit 0 includes both OK and NG. Exit 1 means processing failed and 2 means invalid arguments. If a window opens instead, check the module location, [manifest](Module/module.json) and [contract version](../../src/OpenVisionLab.Machine.Extensibility/MachineModuleContract.cs). Restart Studio after changing modules.

## Write your own module or inspector

1. Start with [MeanInspectionModule](Module/MeanInspectionModule.cs). Give the module a unique ID and command switch. Match the ID, version and contract in the manifest. Keep the Korean and English name under one key in [strings.tsv](Module/strings.tsv). Register contributions only. Start work when [the command](Module/InspectCommand.cs) runs.
2. To replace the [inspector](Inspector/Program.cs), keep its executable name or update the command. The example passes five arguments in order (`transactionId requestId width height threshold`), writes raw Mono8 bytes to standard input and closes the stream. The inspector exits 0 and writes one UTF-8 [JSON reply](Inspector/InspectionReply.cs) to standard output. Diagnostics go to standard error.
3. Echo both IDs, dimensions and threshold. Return fresh acknowledgement and result IDs, uppercase SHA-256 of the raw bytes, mean brightness and `OK` when the mean reaches the threshold, otherwise `NG`. The command limits the exchange to 10 seconds and 4,096 reply bytes. It validates the reply before calling `ApplyExternalResult` and saves the camera decision only after acceptance.

The inspector has no Studio dependencies. Building the module alone needs the [three host assemblies](Module/MeanInspection.csproj) in `MachineStudioDir`. The console check uses the source project. The exchange above is local to this example and processes one frame per invocation.
