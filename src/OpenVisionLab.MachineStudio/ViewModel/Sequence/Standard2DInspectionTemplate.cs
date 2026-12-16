using OpenVisionLab.Machine.Simulation.Workpieces;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: [파일 → 2D 비전 검사 템플릿]이 여는 "표준 2D 비전 검사 라인"(시안 예제 레시피에서 3D 높이 센서를 뺀 구성)의 장치 · 시퀀스를 프로젝트 문서에 채운다.
/// 호출 조건: 스테이션과 유닛은 호출부가 이미 문서에 넣었고, 편집 이력 한 건 안(TryApplyDefinitionChange)에서 부른다. 상태 없음(static).
/// </summary>
internal static class Standard2DInspectionTemplate
{
    // 시안 teach "검사 위치": 150 mm.
    private const double InspectionAxisPosition = 150;

    /// <summary>성공하면 null, 실패하면 오류 설명을 돌려준다.</summary>
    public static string? Build(MachineProjectDocument project, MachineUnitDefinition unit) => TryBuild(project, unit, inspectionExample: false);

    /// <summary>
    /// 시작 화면 · 파일 메뉴의 [검사 장비 예제 열기]가 여는 시안 예제(exampleRecipe "컨베이어 검사 셀")를 채운다.
    /// 2D 템플릿에 3D 높이 센서와 높이 스텝 2개(높이 측정 · 높이 검사)를 더해 장치 12개 · 스텝 26개가 되고,
    /// 판정은 내장 판정, 실행 설정은 시안 r.run(제품 5개 투입 · 3개마다 NG 샘플)과 같다.
    /// </summary>
    public static string? BuildInspectionExample(MachineProjectDocument project, MachineUnitDefinition unit) => TryBuild(project, unit, inspectionExample: true);

    private static string? TryBuild(MachineProjectDocument project, MachineUnitDefinition unit, bool inspectionExample)
    {
        try
        {
            BuildCore(project, unit, inspectionExample);
            return null;
        }
        catch (InvalidOperationException exception)
        {
            return exception.Message;
        }
    }

    private static void BuildCore(MachineProjectDocument project, MachineUnitDefinition unit, bool inspectionExample)
    {
        // 시안 예제는 컨베이어 왼쪽 끝이 x 0이다(투입 60 · 도착 센서 490 · 경광등 1060). 컨베이어 위치는 중심 좌표라 1000 mm 컨베이어는 500을 더해 맞춘다. 장치 사이 상대 관계는 그대로다.
        double shiftX = inspectionExample ? 500 : 0;
        LayoutComponentDefinition Add(LayoutComponentKind kind, double x, double y, string nameKey, string? presetId = null, NumericalCameraInputKind? cameraInput = null)
        {
            int deviceCount = project.Devices.Count;
            var added = new LayoutComponentAuthoringService().TryAdd(project, kind, worldX: x + shiftX, worldY: y, unitId: unit.Id, cameraInputKind: cameraInput, presetId: presetId);
            if (!added.IsSuccess) throw new InvalidOperationException(added.Failure?.ValidationError?.ToString() ?? added.Failure?.Kind.ToString() ?? "Component was not added.");
            string name = OpenVisionLanguageService.T(nameKey);
            added.Component!.Name = name;
            if (project.Devices.FirstOrDefault(device => device.Id == added.Component.BehaviorBindingId) is { } bound)
            {
                bound.Name = name;
                foreach (var channel in project.Channels.Where(channel => bound.ChannelIds.Contains(channel.Id)))
                {
                    if (channel.Id == bound.Sensor?.OutputChannelId) channel.Name = name;
                    else if (channel.Id == bound.Conveyor?.RunCommandChannelId)
                        channel.Name = string.Format(OpenVisionLanguageService.T("InspectionExample.ConveyorRunChannel"), name);
                    else if (channel.Id == bound.Conveyor?.ReverseCommandChannelId)
                        channel.Name = string.Format(OpenVisionLanguageService.T("InspectionExample.ConveyorReverseChannel"), name);
                }
                if (project.Devices.Count > deviceCount && bound.Camera?.NumericalInput is { } input)
                    bound.Camera.NumericalInput = input with { RecipeName = OpenVisionLanguageService.T("InspectionExample.CameraRecipe") };
            }
            if (project.Axes.FirstOrDefault(item => item.Id == added.Component.BehaviorBindingId) is { } boundAxis) boundAxis.Name = name;
            return added.Component;
        }

        var conveyor = Add(LayoutComponentKind.Conveyor, 0, 0, "InspectionExample.Conveyor");
        conveyor.Size = new Size2D { Width = 1000, Height = 120 };
        Add(LayoutComponentKind.FeedPosition, -440, conveyor.Transform.Y, "InspectionExample.FeedPosition").MaterialConveyorId = conveyor.Id;
        var arrivalSensor = Add(LayoutComponentKind.DigitalSensor, -10, 72, "InspectionExample.ArrivalSensor");
        var cameraStage = Add(LayoutComponentKind.LinearStage, -200, -200, "InspectionExample.CameraAxis");
        var topCamera = Add(LayoutComponentKind.Camera, -50, -20, "InspectionExample.TopCamera");
        // 시안 예제: 3D 높이 센서는 상면 카메라 옆(x 450 · z 34, 컨베이어 왼쪽 끝 기준)에 고정으로 놓인다.
        var heightCamera = inspectionExample
            ? Add(LayoutComponentKind.Camera, -50, 34, "InspectionExample.HeightSensor", "camera3d", NumericalCameraInputKind.HeightMap3D)
            : null;
        var ngPositionSensor = Add(LayoutComponentKind.DigitalSensor, 210, 72, "InspectionExample.NgPositionSensor");
        // 시안: NG 푸셔는 컨베이어 뒤에서 앞쪽 NG 박스(+Y)로 민다. 회전 0이면 컨베이어 진행 방향(+X)으로 밀어 NG 박스로 가는 화살표 · "푸셔 미는 방향" 이름표가 생기지 않았다.
        var ngPusher = Add(LayoutComponentKind.PneumaticCylinder, 180, -150, "InspectionExample.NgPusher", "pusher");
        ngPusher.Transform.RotationDegrees = 90;
        var ngBox = Add(LayoutComponentKind.ExitPosition, 180, 190, "InspectionExample.NgBox");
        (ngBox.MaterialConveyorId, ngBox.MaterialRoute) = (conveyor.Id, "NG");
        var exitPositionSensor = Add(LayoutComponentKind.DigitalSensor, 490, 72, "InspectionExample.ExitSensor");
        var exit = Add(LayoutComponentKind.ExitPosition, 485, 0, "InspectionExample.OkExit");
        (exit.MaterialConveyorId, exit.MaterialRoute) = (conveyor.Id, "OK");
        var towerLight = Add(LayoutComponentKind.DigitalIo, 560, -200, "InspectionExample.TowerLight", "tower");

        project.MaterialFlow.Enabled = true;
        var defaults = new MaterialFlowDefinition();
        if (project.MaterialFlow.WorkpieceName == defaults.WorkpieceName)
            project.MaterialFlow.WorkpieceName = OpenVisionLanguageService.T("InspectionExample.SampleProduct");
        if (project.MaterialFlow.OkRoute == defaults.OkRoute)
            project.MaterialFlow.OkRoute = OpenVisionLanguageService.T("InspectionExample.OkRoute");
        if (project.MaterialFlow.NgRoute == defaults.NgRoute)
            project.MaterialFlow.NgRoute = OpenVisionLanguageService.T("InspectionExample.NgRoute");
        if (inspectionExample)
        {
            // 예제의 머리 윗면은 상면 380 · 높이 센서 300 mm다. 저장한 사용자 카메라는 바꾸지 않는다(설치 높이는 렌즈 면).
            foreach (var cameraDevice in project.Devices.Where(device => device.Id == topCamera.BehaviorBindingId || device.Id == heightCamera?.BehaviorBindingId))
                cameraDevice.MountPosition = cameraDevice.MountPosition with { Z = cameraDevice.Id == heightCamera?.BehaviorBindingId ? 266 : 346 };
            // 시안 exampleRecipe: r.run = { feed: 5, defect: 'every3' }, 내장 판정으로 촬영 · 판정 · 배출을 시험한다.
            project.MaterialFlow.TotalFeedCount = 5;
            project.MaterialFlow.NgSampleRule = MaterialFlowRuntimeProviders.IsAvailable ? NgSampleRule.Every3 : NgSampleRule.None;
            foreach (var camera in project.Devices.Select(device => device.Camera).OfType<VirtualCameraDefinition>())
                camera.Inspection = new CameraInspectionDefinition { Provider = CameraInspectionProvider.BuiltIn };
        }
        else
        {
            // 첫 사용 값(OpenFirstUseRecipeAsync와 같다): 투입 1개 · NG 샘플 없음 · 2D 외부 판정 블록 모드 3초.
            project.FirstUse = true;
            project.MaterialFlow.TotalFeedCount = 1;
            project.MaterialFlow.NgSampleRule = NgSampleRule.None;
            foreach (var camera in project.Devices.Select(device => device.Camera).OfType<VirtualCameraDefinition>())
                camera.Inspection = new CameraInspectionDefinition { Provider = CameraInspectionProvider.External2D, Mode = CameraInspectionResultMode.Block, TimeoutSeconds = 3 };
        }
        unit.Goal = new UnitProcessGoalDefinition { Kind = "sort" };

        UnitSequenceGenerationWorkflow.Apply(project, unit.Id);
        var sequence = project.Sequences.FirstOrDefault(item => item.UnitId == unit.Id) ?? throw new InvalidOperationException("Sequence generation produced no sequence.");
        DeviceDefinition Device(LayoutComponentDefinition part) => project.Devices.First(device => device.Id == part.BehaviorBindingId);
        // 시안 기본 예제(140 dom): 검사 컨베이어 이송 속도 200mm/s · 길이 1000mm(길이는 위에서 설정).
        var belt = Device(conveyor).Conveyor!;
        belt.SpeedUnitsPerSecond = 200;
        string run = belt.RunCommandChannelId!;
        string arrive = Device(arrivalSensor).Sensor!.OutputChannelId!;
        string ngSensor = Device(ngPositionSensor).Sensor!.OutputChannelId!;
        string exitSensor = Device(exitPositionSensor).Sensor!.OutputChannelId!;
        var cylinder = Device(ngPusher).Cylinder!;
        string lamp = Device(towerLight).ChannelIds[0];
        string axis = cameraStage.BehaviorBindingId!;
        if (inspectionExample && project.Axes.FirstOrDefault(item => item.Id == axis) is { } cameraAxis)
        {
            // 시안 축 행정 0~200 mm(대기 위치 0 · 검사 위치 150). 2D 템플릿은 기본 행정을 쓴다.
            cameraAxis.SoftLimitMin = 0;
            cameraAxis.SoftLimitMax = 200;
            cameraAxis.HomePosition = 0;
            cameraAxis.TeachingPositions = new Dictionary<string, double>
            {
                [OpenVisionLanguageService.T("InspectionExample.StandbyPosition")] = 0,
                [OpenVisionLanguageService.T("InspectionExample.InspectionPosition")] = InspectionAxisPosition
            };
        }
        if (inspectionExample)
        {
            // 시안 exampleRecipe: NG 푸셔 행정 180 mm · 속도 360 mm/s(전진 · 후진 각 0.5초). 2D 템플릿은 실린더 기본값을 쓴다.
            cylinder.Stroke = 180;
            cylinder.ExtendDurationMilliseconds = 500;
            cylinder.RetractDurationMilliseconds = 500;
        }
        var top = Device(topCamera);
        // 촬영 가능 조건(HasUsableCameraImageSource)은 숫자 입력 설정이 있어야 참이다.
        top.Camera!.NumericalInput ??= new NumericalCameraSettings { AxisId = axis, InputKind = NumericalCameraInputKind.Image2D, RecipeName = "default", GenerationDelayMilliseconds = NumericalCameraSettings.DefaultGenerationDelayMilliseconds, ResponseDelayMilliseconds = NumericalCameraSettings.DefaultResponseDelayMilliseconds };

        // 시안: 상면 카메라는 카메라 이송 축에 붙는다(장착 셀렉트 "카메라 이송 축"). 기하 값이 있으면 거기에도 적는다.
        if (top.Camera.NumericalInput.AxisId != axis) top.Camera.NumericalInput = top.Camera.NumericalInput with { AxisId = axis };
        // 시안 exampleRecipe의 상면 카메라는 축에 오프셋 0으로 붙는다(offX 0). 시야 가운데 X = 축 부품 X + 오프셋 + 축 위치(시안 camFov · LayoutMountResolver)이고,
        // 실행 전 점검과 실행 중 장면 촬영이 이 식을 함께 쓴다. 검사 위치 150 mm에서 시야 가운데가 카메라 부품 X에 와, 도착 센서에 멈춘 제품이 시야 안에 든다.
        // 예전 -150은 장면에 시야 안 제품이 없을 때만 쓰는 설정 촬영 식(OffsetX + CameraOffsetX + 축 위치)에 맞춘 값이라, 점검은 시야 밖 경고를 내고 실행은 설정 촬영으로 넘어갔다.
        top.Camera.NumericalInput = top.Camera.NumericalInput with { CameraOffsetX = 0, SampleAppearance = "carrier", FieldOfView = 120, FieldOfViewHeight = 90, ResolutionWidth = 640, ResolutionHeight = 480 };
        // 비전 설정의 "장착"은 Camera.Geometry.AxisId를 읽고, 실행 때 기하 정보가 수치 입력의 시야 · 해상도 · 오프셋을 덮어쓴다(MachineProjectRuntimeCameraCompiler).
        // 도착 센서에서 멈춘 제품 전체가 보이도록 검사 셀의 원래 시야를 유지한다.
        top.Camera.Geometry = new CameraGeometryDefinition(120, 90, 640, 480, axis, 0, 0);
        // 비전 설정 화면의 "장착"과 장면의 카메라 매달림은 부품의 MountedOnComponentId를 읽는다(기존 카메라 축 장착 기능과 같은 값). 비우면 "고정 (축에 붙이지 않음)"으로 보였다.
        topCamera.MountedOnComponentId = cameraStage.Id;

        var steps = new List<SequenceStepDefinition>();
        SequenceStepDefinition AddStep(string nameKey, SequenceStepAction action, string target, string parameter = "", int timeout = 0)
        {
            var step = new SequenceStepDefinition
            {
                Id = $"s{steps.Count + 1:00}",
                Name = OpenVisionLanguageService.T(nameKey),
                Action = action,
                TargetId = target,
                Parameter = parameter,
                TimeoutMs = timeout
            };
            steps.Add(step);
            return step;
        }

        AddStep("InspectionExample.Step.FeedProduct", SequenceStepAction.FeedUnitWorkpiece, unit.Id, timeout: 10000);
        AddStep("InspectionExample.Step.StartConveyor", SequenceStepAction.SetSignal, run, "true");
        AddStep("InspectionExample.Step.WaitForArrival", SequenceStepAction.WaitSignal, arrive, "true", 10000);
        AddStep("InspectionExample.Step.StopAtInspection", SequenceStepAction.SetSignal, run, "false");
        var inspectionMove = AddStep("InspectionExample.Step.CameraToInspection", SequenceStepAction.MoveAxis, axis, InspectionAxisPosition.ToString(System.Globalization.CultureInfo.InvariantCulture));
        AddStep("InspectionExample.Step.WaitForCameraMove", SequenceStepAction.WaitAxisDone, axis, timeout: 5000);
        AddStep("InspectionExample.Step.CaptureTop", SequenceStepAction.TriggerCamera, top.Id, top.Camera.NumericalInput.RecipeName);
        var standbyMove = AddStep("InspectionExample.Step.CameraToStandby", SequenceStepAction.MoveAxis, axis, "0");
        if (inspectionExample)
        {
            inspectionMove.TeachingPositionName = OpenVisionLanguageService.T("InspectionExample.InspectionPosition");
            standbyMove.TeachingPositionName = OpenVisionLanguageService.T("InspectionExample.StandbyPosition");
        }
        DeviceDefinition? height = null;
        if (heightCamera is not null)
        {
            // 시안 예제 순서: 상면 촬영 → 카메라 대기 위치로 → 높이 측정 → 외관 검사 → 높이 검사 → 판정 분기.
            height = Device(heightCamera);
            height.Camera!.NumericalInput ??= new NumericalCameraSettings { InputKind = NumericalCameraInputKind.HeightMap3D, RecipeName = "default", GenerationDelayMilliseconds = NumericalCameraSettings.DefaultGenerationDelayMilliseconds, ResponseDelayMilliseconds = NumericalCameraSettings.DefaultResponseDelayMilliseconds };
            height.Camera.NumericalInput = height.Camera.NumericalInput with { SampleAppearance = "carrier", FieldOfView = 100, FieldOfViewHeight = 75, ResolutionWidth = 320, ResolutionHeight = 240 };
            height.Camera.Geometry = new CameraGeometryDefinition(100, 75, 320, 240, null, 0, 0);
            AddStep("InspectionExample.Step.MeasureHeight", SequenceStepAction.TriggerCamera, height.Id, height.Camera.NumericalInput.RecipeName);
        }
        var appearanceCheck = AddStep("InspectionExample.Step.CheckAppearance", SequenceStepAction.WaitVisionResult, top.Id, timeout: 15000);
        var heightCheck = height is null ? null : AddStep("InspectionExample.Step.CheckHeight", SequenceStepAction.WaitVisionResult, height.Id, timeout: 15000);
        var branch = AddStep("InspectionExample.Step.BranchOnVerdict", SequenceStepAction.BranchInspection, unit.Id);
        AddStep("InspectionExample.Step.TowerLightOff", SequenceStepAction.SetSignal, lamp, "false");
        AddStep("InspectionExample.Step.TransferOk", SequenceStepAction.SetSignal, run, "true");
        AddStep("InspectionExample.Step.WaitForExit", SequenceStepAction.WaitSignal, exitSensor, "true", 10000);
        AddStep("InspectionExample.Step.StopAtExit", SequenceStepAction.SetSignal, run, "false");
        var okEject = AddStep("InspectionExample.Step.EjectOk", SequenceStepAction.EjectUnitWorkpiece, exit.Id, "OK");
        var ngPath = AddStep("InspectionExample.Step.TowerLightOn", SequenceStepAction.SetSignal, lamp, "true");
        AddStep("InspectionExample.Step.TransferNg", SequenceStepAction.SetSignal, run, "true");
        AddStep("InspectionExample.Step.WaitForNg", SequenceStepAction.WaitSignal, ngSensor, "true", 10000);
        AddStep("InspectionExample.Step.StopAtNg", SequenceStepAction.SetSignal, run, "false");
        AddStep("InspectionExample.Step.ExtendPusher", SequenceStepAction.SetSignal, cylinder.ExtendCommandChannelId!, "true");
        AddStep("InspectionExample.Step.WaitForExtension", SequenceStepAction.WaitSignal, cylinder.ExtendedSensorChannelId!, "true", 5000);
        AddStep("InspectionExample.Step.EjectNg", SequenceStepAction.EjectUnitWorkpiece, ngBox.Id, "NG");
        AddStep("InspectionExample.Step.RetractPusher", SequenceStepAction.SetSignal, cylinder.ExtendCommandChannelId!, "false");
        AddStep("InspectionExample.Step.WaitForRetraction", SequenceStepAction.WaitSignal, cylinder.RetractedSensorChannelId!, "true", 5000);

        // 끝 표식(Complete)은 카드가 아니다. 컴파일러가 Complete에 전이 · 대상 · 시간 제한을 허용하지 않는다.
        var end = AddStep("InspectionExample.Step.EndCycle", SequenceStepAction.Complete, "");
        for (int index = 0; index < steps.Count - 1; index++) steps[index].NextStepId = steps[index + 1].Id;
        // OK 배출은 NG 경로로 떨어지지 않고 끝 표식으로 이어지며, 판정 분기와 검사 스텝의 NG 대상은 NG 갈래 첫 스텝 "경광등 켜기"다(컴파일러가 WaitVisionResult에 FailureStepId를 요구).
        okEject.NextStepId = end.Id;
        branch.FailureStepId = ngPath.Id;
        appearanceCheck.FailureStepId = ngPath.Id;
        if (heightCheck is not null) heightCheck.FailureStepId = ngPath.Id;

        sequence.Steps = steps;
        // 생성기 결과를 시안 카드 + 끝 표식으로 덮어쓰므로 유닛의 자동 생성 상태를 비운다.
        unit.SequenceGeneration = null;
        project.Simulation.AutomaticRun = new AutomaticRunDefinition { SequenceId = sequence.Id };
    }
}
