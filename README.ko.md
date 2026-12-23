# OpenVisionLab Machine Studio

**실제 장비를 연결하기 전에 가상 장비로 제어 시퀀스와 비전 검사 동작을 검증합니다.**

Machine Studio는 Windows용 장비 시뮬레이터입니다. 휠 베어링 검사 예제에서는 회전 테이블의 이송 순서와 카메라 촬영 시점을 확인하고, 입력 영상에 따라 판정이 어떻게 달라지는지 비교할 수 있습니다.

[![CI](https://github.com/Noah8218/OpenVisionLab-Machine-Studio/actions/workflows/release-candidate.yml/badge.svg?branch=main)](https://github.com/Noah8218/OpenVisionLab-Machine-Studio/actions/workflows/release-candidate.yml)
![Windows](https://img.shields.io/badge/platform-Windows%2010%2F11-0078D4) ![.NET](https://img.shields.io/badge/.NET-8-512BD4) [![License](https://img.shields.io/badge/license-MIT-green)](LICENSE)

[English](README.md) | 한국어

![회전 테이블이 휠 베어링을 카메라와 배출 위치까지 옮긴 뒤 한 바퀴를 마치는 모습](docs/images/simulation-cycle.gif)

회전 테이블이 90°씩 회전합니다. 90°에서 베어링을 촬영하고 180°에서 배출한 뒤 360°에서 정지합니다. 이 예제에서는 시퀀스가 정상적으로 끝났지만 베어링 1개는 **NG** 판정을 받았습니다.

*Machine Studio Community에서 촬영한 가상 운전 화면입니다. 주요 구간을 발췌해 장비 동작을 약 1.5배속으로 재생합니다.*

[장비 구성](#장비-구성) · [공정·동작](#공정동작) · [촬영·검사](#촬영검사) · [시뮬레이션](#시뮬레이션) · [실험·데이터](#실험데이터) · [결과 분석](#결과-분석)

## 3단계로 시작하기

1. `https://github.com/Noah8218/OpenVisionLab-Machine-Studio.git`을 복제한 뒤 저장소 폴더로 이동합니다.
2. [Machine Studio를 빌드하고 실행합니다](#소스에서-빌드).
3. **파일 → 레시피 예제 (5종)… → 자동차 · 휠 베어링 검사**를 선택해 사본을 저장합니다. **파일 → 따라 하기… → 회전 테이블 복귀**를 열고 **1사이클 실행**을 누릅니다. 실행 확인 창에서 **이번 1개를 NG 샘플로 투입 (NG 경로 테스트)** 항목은 선택하지 않습니다.

**기본 영상으로 검사**

첫 실행 결과는 **OK 1개, NG 0개**입니다. 양품을 배출하고 회전 축이 360°에서 정지하면 **회전 테이블 복귀** 과제를 통과합니다.

**입력 영상 교체 후 재검사**

위 GIF와 같은 조건으로 검사하려면 [베어링 검사 영상(PNG, AI 생성)](docs/images/bearing-input.png)을 저장합니다. **비전 설정**에서 베어링 카메라를 선택하고 `비전·연동 → 이미지 세트 가져오기… → 파일 선택…`에서 PNG를 불러옵니다. 판정 기준은 바꾸지 않고 레시피를 저장한 뒤 한 사이클 더 실행합니다.

**변경 적용**을 누르면 작업 중인 레시피가 바뀝니다. 파일에 반영하려면 **저장**을 누릅니다. 시뮬레이션은 별도로 실행합니다.

## 지원 작업

여러 축의 위치를 한 번에 티칭하고 적용 전에 각 스텝의 이동 목표를 확인하세요. 반복해서 쓰는 동작은 공정 블록으로 저장해 다른 레시피에서도 쓸 수 있습니다.

같은 레시피로 실행한 두 기록을 비교해 보세요. 유닛이 어떤 신호를 기다렸는지, 한 주기에 얼마나 걸렸는지, 제품이 어느 배출구로 나갔는지 확인할 수 있습니다.

예제를 열고 **파일 → 따라 하기…**를 선택하면 아래 항목을 실습할 수 있습니다.

| 예제 | 확인할 동작 |
|---|---|
| 택배 상자 | 센서 고장으로 이송이 멈추면 알람을 확인하고 고장을 해제한 뒤 상자가 정상 배출되는지 확인합니다. |
| 기판 분류 | 양품과 불량품이 각각 지정된 배출구로 나가는지 확인합니다. |
| IC 패키지 | 리드 검사에만 결함을 모의 입력하고 마킹 검사는 OK로 유지되는지 확인합니다. |
| 배터리 단자 | 3D 높이맵에서 정상 단자와 높이 불량 단자를 비교합니다. |
| 휠 베어링 | 테이블이 90°씩 돌며 검사·배출 후 360°에서 정지하는지 확인합니다. |

## 장비 구성

![장비 배치에서 본 휠 베어링 검사 장비](docs/images/equipment-setup.png)

**장비 배치**에서 회전 축과 카메라의 설치 위치를 확인합니다. 테이블이 회전하는 방향을 따라 투입 위치, 검사 위치, 배출 위치를 차례로 살펴보세요.

## 공정·동작

![회전 테이블이 한 바퀴 도는 동안 실행할 동작](docs/images/process-and-actions.png)

**시퀀스 편집**에서 90° 회전 스텝 네 개를 확인합니다. 첫 번째 회전 직후 카메라에 촬영 신호를 보내고 두 번째 회전 후 제품을 배출합니다. 두 번 더 회전하면 빈 지그가 투입 위치로 복귀합니다.

축 이동이 있는 레시피에서는 **장비·공정 → 다축 위치 티칭**을 엽니다. 목표 위치를 바꾼 뒤 **경로 검토**에서 변경 전후 값을 확인하세요. 기존 스텝의 이동 목표를 유지하려면 **연결된 이동 목표도 변경**을 해제한 뒤 다시 검토합니다.

## 촬영·검사

![검사 위치에서 촬영한 베어링 카메라 영상](docs/images/capture-and-inspection.png)

사이클이 끝나면 **비전 설정**에서 베어링 카메라를 선택해 검사에 사용한 영상을 확인합니다.

## 시뮬레이션

![휠 베어링 검사 사이클 실행 중인 회전 테이블](docs/images/simulation.png)

화면 상단의 **정상 완료**는 시퀀스 실행 상태입니다. 제품 판정은 별도로 표시됩니다. 두 번째 실행에서는 회전 축이 360°에 도달했지만 제품 판정이 NG여서 **회전 테이블 복귀** 과제를 통과하지 못합니다.

## 실험·데이터

![실행 조건에서 조절할 수 있는 카메라 편차](docs/images/experiments-and-data.png)

**실행 조건**에서 카메라 입력을 확인하세요. 이미지 세트를 쓰면 밝기와 노이즈 편차 조절은 비활성화됩니다. 시퀀스와 판정 기준은 그대로 두고 기본 입력과 불러온 이미지의 결과만 비교합니다.

## 결과 분석

![휠 베어링 한 개의 검사 기록](docs/images/result-analysis.png)

**결과 보기 → 제품**에서 NG 제품을 선택합니다. 화면 하단에 표시된 결함 면적은 **1,344.75 mm²**로 NG 기준 **2 mm²**를 초과했습니다. **촬영 이미지** 탭에서 판정에 사용한 영상을 확인할 수 있습니다.

이 예제의 검사 규칙은 영상에서 어두운 영역을 결함으로 집계합니다. 표시된 면적은 시뮬레이션 계산값이므로 실제 베어링의 결함 크기를 판단하는 데 사용할 수 없습니다.

[사용자 안내(영문)](docs/USER_GUIDE.md)에서 가상 검사와 시뮬레이션 카메라 데이터를 설명합니다.

## OpenVisionLab 연동

[검사 모듈 예제](examples/InspectionSdk/README.ko.md)에서 별도 프로그램으로 Mono8 영상의 평균 밝기를 계산하고 판정 결과를 가상 카메라에 반환합니다.

Machine Studio는 OpenVisionLab 머신비전 도구 모음에 속합니다.
내장 검사 예제는 Machine Studio에서 로컬로 실행합니다.

## 소스에서 빌드

Windows 10 이상, .NET 8 SDK와 Git이 필요합니다.
Visual Studio에서는 `OpenVisionLab.MachineStudio.sln`을 열고
`OpenVisionLab.MachineStudio`를 시작 프로젝트로 지정합니다.

저장소 루트에서 다음 명령을 실행합니다.

```powershell
dotnet build OpenVisionLab.MachineStudio.sln -c Release
dotnet run --project src/OpenVisionLab.MachineStudio/OpenVisionLab.MachineStudio.csproj -c Release --no-build
```

솔루션 전체를 빌드하면 실행 파일과 같은 경로의 `Modules` 폴더에 모듈 14개와 예제가 복사됩니다. 별도 실행 폴더는 `./scripts/build-community.ps1 -OutputRoot D:\Work\MachineStudio`로 만듭니다. 아직 없는 폴더를 지정하세요.

**컨베이어 타이밍 확인**

컨베이어 검사 셀 예제에서 **1사이클 실행 및 타이밍 기록**을 선택하세요. 실행 중인 스텝을 확인한 뒤 타이밍 차트에서 신호가 바뀐 시점을 비교하세요. 라이브 I/O 패널에서 가상 입력을 강제 ON으로 설정했다면 다음 실행 전에 해제하세요. 조그 운전은 가상 축을 원점으로 복귀시킨 후에 확인합니다. 조그 이동량을 입력하고 `JOG +`를 누르세요.

**레시피 공유**

`파일 → 레시피 파일 또는 공유 패키지로 저장…`에서 파일 형식을 **공유 패키지**로 바꾸세요. `.ovmachinepack` 파일에는 레시피와 개정 이력, 레시피에서 참조하는 프로젝트 이미지와 높이맵이 들어갑니다. 받는 쪽에서 `파일 → 레시피 파일 또는 공유 패키지 열기…`로 파일을 고르고 상위 폴더를 선택하세요. Machine Studio가 파일을 확인한 뒤 새 하위 폴더에 편집용 사본을 만들어 엽니다. 외부 시편 폴더는 다시 연결하고 필요한 검사 프로그램과 모듈은 별도로 설치하세요.

## 문서

[사용자 안내(영문)](docs/USER_GUIDE.md)

현재 버전: `v0.5.0` · [변경 이력](CHANGELOG.md)

[GitHub Releases](https://github.com/Noah8218/OpenVisionLab-Machine-Studio/releases)에서 0.5.0용 Windows x64 ZIP을 받아 압축을 풀고 `OpenVisionLab.MachineStudio.exe`를 실행하세요.

## 개발 상태

산업용 시편 라이브러리는 별도로 준비해 연결합니다. 직접 배포할 수 있는 자료만 공유하세요. 사용자가 추가하는 모듈은 앱과 같은 권한으로 실행됩니다.

Machine Studio는 개발 중인 가상 시운전 도구입니다. 실제 생산 설비 제어, 설비 안전 기능, 실측값으로 보정한 물리 시뮬레이션과 양산 검사는 지원하지 않습니다.

## OpenVisionLab 프로젝트

| 프로젝트 | 용도 |
| --- | --- |
| [2D Workbench](https://github.com/Noah8218/OpenVisionLab) | 규칙 기반 2D 검사 레시피 |
| [3D Studio](https://github.com/Noah8218/OpenVisionLab-3D-Studio) | 3D 티칭, 두께와 휨 |
| [Labeling Studio](https://github.com/Noah8218/OpenVisionLab-Labeling-Studio) | 라벨링, 학습, 모델 비교 |
| [Machine Studio](https://github.com/Noah8218/OpenVisionLab-Machine-Studio) | 실제 장비 사용 전 시뮬레이션 |
| [Vision SDK](https://github.com/Noah8218/OpenVisionLab-Vision-SDK) | 공통 C# 검사 라이브러리 |

## 기여와 라이선스

[기여 안내](https://github.com/Noah8218/OpenVisionLab-Machine-Studio/blob/main/CONTRIBUTING.md)에서 변경 지침을 확인합니다.
UI 문제를 보고할 때 버전, 재현 순서, 레이아웃, 화면 배율을 적습니다.
공유할 프로젝트에서 고객 데이터와 자격 증명을 제거합니다.

[지원](https://github.com/Noah8218/OpenVisionLab-Machine-Studio/blob/main/SUPPORT.md) · [보안 제보](https://github.com/Noah8218/OpenVisionLab-Machine-Studio/blob/main/SECURITY.md) · [행동 강령](https://github.com/Noah8218/OpenVisionLab-Machine-Studio/blob/main/CODE_OF_CONDUCT.md)

Machine Studio에는 [MIT License](LICENSE)가 적용됩니다.
저작자 표시와 자산 출처는 [NOTICE](NOTICE), [서드파티 고지](THIRD-PARTY-NOTICES.md),
[자산 출처](ASSET-PROVENANCE.json)에 있습니다. 특정 공급업체에 종속되지
않으며 장비 제조사와 제휴하지 않습니다. 앱에 포함된 화면 글꼴 Pretendard는
SIL Open Font License 1.1을 따릅니다.
