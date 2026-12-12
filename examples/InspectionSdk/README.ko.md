# Machine Studio 검사 모듈 만들기

[English](README.md)

저장한 Mono8 이미지 한 장을 별도 검사 프로그램에 보내고, 가상 카메라가 반영한 OK 또는 NG 판정을 JSON으로 확인합니다. 명령마다 새 카메라를 사용하므로 열어 둔 레시피와 실행 기록은 그대로 유지됩니다.

## 콘솔에서 확인하기

Windows에서 .NET 8 SDK와 PowerShell을 사용합니다. 저장소 루트에서 아래 명령을 차례로 실행하세요. 빌드가 실패하면 해당 오류부터 해결하세요.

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

[Check](Check/Program.cs)는 Studio의 모듈 로더로 빌드한 모듈을 불러옵니다. 픽셀 값이 0, 100, 100, 200이면 평균은 100입니다. 임계값이 100이면 OK, 101이면 NG가 나와야 합니다. 이미지 크기가 맞지 않거나 결과 경로가 원본과 같을 때 거부하는지도 확인하므로 관련 진단 문구가 두 번 표시됩니다. 마지막에 `PASS`가 나오면 출력된 폴더에서 `OK.json`과 `NG.json`을 열어 보세요.

## Studio에서 실행하기

Studio를 닫고 `$studio`에 `OpenVisionLab.MachineStudio.dll`과 같은 빌드의 SDK DLL이 있는 쓰기 가능한 폴더의 절대 경로를 지정하세요. 위 명령 중 `$module =`부터 세 줄을 다시 실행하세요. 새 모듈 폴더에 생성된 파일은 함께 둡니다. 모듈은 Studio 안에서 사용자 계정의 권한으로 실행되므로 신뢰하는 모듈만 설치하세요.

~~~powershell
$work = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid()))
$frame = Join-Path $work 'frame.raw'
$result = Join-Path $work 'result.json'
[IO.File]::WriteAllBytes($frame, [byte[]](0,100,100,200))
dotnet "$studio\OpenVisionLab.MachineStudio.dll" --inspect-mono8 $frame 2 2 100 $result
if ($LASTEXITCODE -ne 0) { throw "Inspection failed ($LASTEXITCODE)" }
Get-Content -Raw $result | ConvertFrom-Json
~~~

`Mean = 100`, `Decision = OK`, `State = FrameReady`를 확인하세요. 다른 이미지를 검사하려면 헤더와 행 끝 여백이 없는 Mono8 파일, 너비, 높이, 임계값(0~255), **새 결과 파일 경로**를 순서대로 지정합니다. 이미지 크기는 너비 × 높이 바이트와 정확히 같아야 하며 최대 16 MiB입니다. 종료 코드 0은 검사 완료(OK 또는 NG), 1은 처리 실패, 2는 인수 오류입니다. Studio 창이 열리면 모듈 위치와 [모듈 정보](Module/module.json), [연동 규격 버전](../../src/OpenVisionLab.Machine.Extensibility/MachineModuleContract.cs)을 확인하세요. 모듈을 바꾼 뒤에는 Studio를 다시 시작합니다.

## 직접 만드는 방법

1. [MeanInspectionModule](Module/MeanInspectionModule.cs)에서 모듈 ID와 명령 이름을 고유한 값으로 지정하세요. 모듈 정보 파일의 ID와 버전, 연동 규격은 코드와 맞춥니다. 한국어와 영어 이름은 [strings.tsv](Module/strings.tsv)의 같은 키에 둡니다. 모듈을 불러올 때는 등록만 하고 실제 처리는 [명령](Module/InspectCommand.cs)이 실행될 때 시작합니다.
2. [검사 프로그램](Inspector/Program.cs)을 바꾸려면 실행 파일 이름을 유지하거나 호출 코드를 수정하세요. 예제는 `transactionId requestId width height threshold` 순으로 인수를 넘기고 표준 입력으로 Mono8 바이트를 보낸 뒤 스트림을 닫습니다. 검사 프로그램은 표준 출력에 UTF-8 [JSON 응답](Inspector/InspectionReply.cs) 하나를 쓰고 코드 0으로 종료합니다. 진단 문구는 표준 오류에 씁니다.
3. 거래와 요청 ID, 너비, 높이, 임계값은 받은 대로 돌려줍니다. 수신 확인 ID와 결과 ID는 새로 만들고 원본 바이트의 SHA-256(대문자), 평균 밝기, 판정을 함께 보냅니다. 평균이 임계값 이상이면 `OK`, 작으면 `NG`입니다. 응답은 10초 이내, 최대 4,096바이트입니다. 명령은 응답을 검사한 뒤 `ApplyExternalResult`를 호출하고 카메라가 결과를 반영했을 때만 판정을 저장합니다.

검사 프로그램은 Studio 없이 빌드됩니다. 모듈만 빌드할 때는 `MachineStudioDir`에 [호스트 DLL 세 개](Module/MeanInspection.csproj)가 필요합니다. 콘솔 검증은 소스 프로젝트를 사용합니다. 이 예제의 연동 방식은 한 번에 이미지 한 장을 처리합니다.
