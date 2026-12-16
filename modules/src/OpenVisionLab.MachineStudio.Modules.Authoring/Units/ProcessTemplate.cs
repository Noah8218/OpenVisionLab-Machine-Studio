using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;
using static OpenVisionLab.OpenVisionLanguageService;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>내장 공정 한 개를 독립 문서에서 만든다. 생성기와 예제의 전역 설정은 현재 레시피로 옮기지 않는다.</summary>
internal enum ProcessTemplate { Inspection, Sorting, Transfer, Assembly, Semiconductor, Automotive, Electronics, Battery, Display, Food }

internal static class ProcessTemplates
{
    internal const string UnitId = "U-01";

    internal static bool IsEmpty(MachineProjectDocument project)
    {
        if (project.Layouts.Any(layout => layout.Components.Count > 0) || project.Sequences.Count > 0
            || project.Devices.Count > 0 || project.Axes.Count > 0 || project.Channels.Count > 0) return false;
        // 새 레시피는 SeedEmptyFirstUnit이 만든 기본 유닛 한 개로 시작한다. 기존 유닛을 덮어쓰지 않는다.
        var units = project.Stations.SelectMany(station => station.Units).Take(2).ToArray();
        if (units.Length == 0) return true;
        return units is [{ Id: "U-01", Goal: { Kind: "common", UserSet: false }, RepeatCount: 1, FixedJigEnabled: null,
                SequenceGeneration: null, CycleDraft: null, ReceiveFromUnitId: null } unit]
            && unit.Name == string.Format(T("Equipment.QuickUnitName"), 1)
            && unit.SlotName == string.Format(T("MaterialFlow.SlotDefaultFormat"), unit.Name);
    }

    internal static void PrepareEmpty(MachineProjectDocument project)
    {
        if (project.Stations.Count == 0)
            project.Stations.Add(new MachineStationDefinition { Id = QuickAddProcessUnit.DefaultStationId, Name = T("RecipeStart.BasicUnit.GroupName") });
        if (project.Layouts.Count == 0)
        {
            project.Layouts.Add(new MachineLayoutDefinition { Id = "main-cell", Name = T("ProcessTemplate.Layout"), GridSize = 10, SnapToGrid = true });
            project.Simulation.ActiveLayoutId = project.Layouts[0].Id;
        }
        project.MaterialFlow.Enabled = true;
    }

    internal static MachineProjectDocument Build(ProcessTemplate template, string name, int fixedStep)
    {
        var example = template switch
        {
            ProcessTemplate.Semiconductor => "chip",
            ProcessTemplate.Automotive => "bearing",
            ProcessTemplate.Electronics => "pcb",
            ProcessTemplate.Battery => "battery",
            _ => null
        };
        if (example is not null) return Lesson(example, name, fixedStep);
        var unit = new MachineUnitDefinition
        {
            Id = UnitId, Name = name, BaseOrigin = LayoutComponentPlacementService.CreateUnitBaseOrigin(0),
            Goal = new UnitProcessGoalDefinition { Kind = template is ProcessTemplate.Inspection or ProcessTemplate.Display ? "common" : "transfer" }
        };
        var project = new MachineProjectDocument { Name = name };
        project.Simulation.FixedStepMilliseconds = fixedStep;
        PrepareEmpty(project);
        project.Stations[0].Units.Add(unit);
        if (template == ProcessTemplate.Sorting)
        {
            if (Standard2DInspectionTemplate.Build(project, unit) is { } error) throw new InvalidOperationException(error);
            project.Devices.Single(device => device.Camera is not null).Camera!.Inspection = new CameraInspectionDefinition { Provider = CameraInspectionProvider.BuiltIn };
            return project;
        }

        var service = new LayoutComponentAuthoringService();
        LayoutComponentDefinition Add(string preset, double x, double y, string nameKey)
        {
            var kind = LayoutComponentPresetCatalog.Find(preset)!.Kind;
            var added = service.TryAdd(project, kind, worldX: x, worldY: y, unitId: unit.Id, presetId: preset,
                cameraInputKind: preset == "camera3d" ? NumericalCameraInputKind.HeightMap3D : null);
            if (!added.IsSuccess) throw new InvalidOperationException(added.Failure?.ValidationError?.Message ?? added.Failure?.Kind.ToString());
            var part = added.Component!;
            new LayoutComponentPlacementService().Place(project, added.Layout!, part, x, y, snapToGrid: false);
            part.Name = T(nameKey);
            if (project.Devices.FirstOrDefault(item => item.Id == part.BehaviorBindingId) is { } device) device.Name = part.Name;
            return part;
        }
        DeviceDefinition Device(LayoutComponentDefinition part) => project.Devices.Single(item => item.Id == part.BehaviorBindingId);

        if (template is ProcessTemplate.Display or ProcessTemplate.Food)
        {
            BuildConveyorProcess(project, unit, template == ProcessTemplate.Display, Add);
            return project;
        }
        if (template == ProcessTemplate.Assembly)
        {
            unit.FixedJigEnabled = true;
            unit.FixedProductX = unit.FixedProductY = 0;
            var clamp = Add("clamp", -100, 0, "ProcessTemplate.Clamp");
            var press = Add("cyl-electric", 0, -100, "ProcessTemplate.Press");
            press.Transform.RotationDegrees = 90;
            project.Sequences.Add(AssemblySequence(unit, Device(clamp), Device(press)));
            return project;
        }

        var conveyor = Add("conveyor", 450, 0, "RecipeStart.BasicUnit.Conveyor");
        conveyor.Size = new Size2D { Width = 900, Height = 120 };
        Device(conveyor).Conveyor!.SpeedUnitsPerSecond = 200;
        Add("feeder", 50, 0, "InspectionExample.FeedPosition").MaterialConveyorId = conveyor.Id;
        var sensor = Add("sensor", template == ProcessTemplate.Inspection ? 420 : 850, 72, "InspectionExample.ArrivalSensor");
        sensor.Size = new Size2D { Width = 20, Height = 120 };
        Device(sensor).Sensor!.DetectionCenterY = 0;
        if (template == ProcessTemplate.Inspection)
        {
            var camera = Device(Add("camera2d", 390, 0, "InspectionExample.TopCamera")).Camera!;
            camera.Geometry = new CameraGeometryDefinition(120, 90, 640, 480, null, 0, 0);
            camera.NumericalInput = camera.NumericalInput! with { FieldOfView = 120, FieldOfViewHeight = 90, ResolutionWidth = 640, ResolutionHeight = 480 };
            camera.Inspection = new CameraInspectionDefinition { Provider = CameraInspectionProvider.BuiltIn };
        }
        var exit = Add("exit", 850, 0, "RecipeStart.BasicUnit.Exit");
        exit.Size.Width = 100;
        (exit.MaterialRoute, exit.MaterialConveyorId) = ("auto", conveyor.Id);
        UnitSequenceGenerationWorkflow.Apply(project, unit.Id);
        // 배치한 뒤 사용자가 편집하는 스텝이다. 다른 유닛 변경으로 재생성하지 않는다.
        unit.SequenceGeneration = null;
        return project;
    }

    // Community에도 포함된 교육 예제 네 개를 빌드 때 넣는다. 실행 중 다른 모듈이나 파일 경로를 조회하지 않는다.
    private static MachineProjectDocument Lesson(string key, string name, int fixedStep)
    {
        using var stream = typeof(ProcessTemplates).Assembly.GetManifestResourceStream($"ProcessTemplate.{key}.ovmachine")
            ?? throw new InvalidOperationException("Missing built-in process.");
        using var reader = new System.IO.StreamReader(stream);
        var project = new ProjectDocumentStore().Load(reader.ReadToEnd());
        project.Name = name;
        project.Simulation.FixedStepMilliseconds = fixedStep;
        var unit = project.Stations.Single().Units.Single();
        unit.Name = name;
        unit.BaseOrigin ??= LayoutComponentPlacementService.CreateUnitBaseOrigin(0);
        unit.Goal = new UnitProcessGoalDefinition { Kind = key == "bearing" ? "common" : "sort" };
        unit.SequenceGeneration = null;

        // 번역은 이 메서드에서 불러온 원본 이름에만 적용한다. 장치 및 신호 참조는 원래 ID를 유지한다.
        static string Label(string original) => T("ProcessTemplate.Lesson." + string.Concat(original.Where(char.IsAsciiLetterOrDigit)), original, original);
        foreach (var part in project.Layouts.Single().Components) part.Name = Label(part.Name);
        foreach (var channel in project.Channels) channel.Name = Label(channel.Name);
        foreach (var axis in project.Axes) axis.Name = Label(axis.Name);
        foreach (var device in project.Devices)
        {
            device.Name = Label(device.Name);
            if (device.Camera is not { } camera) continue;
            camera.Inspection = new CameraInspectionDefinition { Provider = CameraInspectionProvider.BuiltIn };
            // 120 mm 정사각 시야에서 9픽셀이 1.27 mm²가 되도록, 해상도가 없는 교육용 2D 카메라의 배치 사본만 보정한다.
            if (camera.Geometry is null && camera.NumericalInput is
                { InputKind: NumericalCameraInputKind.Image2D, ResolutionWidth: null, ResolutionHeight: null } input)
            {
                const int resolution = 320;
                camera.Geometry = new CameraGeometryDefinition(input.FieldOfView, input.FieldOfViewHeight ?? input.FieldOfView,
                    resolution, resolution, input.AxisId, input.CameraOffsetX, input.CameraCenterY);
                camera.NumericalInput = input with { ResolutionWidth = resolution, ResolutionHeight = resolution };
            }
        }
        foreach (var step in project.Sequences.Single().Steps) step.Name = Label(step.Name);
        return project;
    }

    private static void BuildConveyorProcess(MachineProjectDocument project, MachineUnitDefinition unit, bool panel,
        Func<string, double, double, string, LayoutComponentDefinition> add)
    {
        DeviceDefinition Device(LayoutComponentDefinition part) => project.Devices.Single(item => item.Id == part.BehaviorBindingId);
        var conveyor = add("conveyor", 450, 0, panel ? "ProcessTemplate.PanelBelt" : "ProcessTemplate.PackBelt");
        conveyor.Size = new Size2D { Width = 900, Height = 120 };
        var drive = Device(conveyor).Conveyor!;
        drive.SpeedUnitsPerSecond = 200;
        foreach (var channel in project.Channels)
        {
            if (channel.Id == drive.RunCommandChannelId) channel.Name = string.Format(T("ProcessTemplate.Forward"), conveyor.Name);
            if (channel.Id == drive.ReverseCommandChannelId) channel.Name = string.Format(T("ProcessTemplate.Reverse"), conveyor.Name);
        }
        add("feeder", 50, 0, panel ? "ProcessTemplate.PanelInlet" : "ProcessTemplate.PackInlet").MaterialConveyorId = conveyor.Id;
        var steps = new List<SequenceStepDefinition>();
        void Step(string role, string label, SequenceStepAction action, string target, string parameter = "", int timeout = 0)
        {
            var id = $"s{steps.Count + 1:00}";
            if (steps.Count > 0) steps[^1].NextStepId = id;
            steps.Add(new()
            {
                Id = id, Name = UnitSequenceGenerationWorkflow.StepName(role, label), Action = action,
                TargetId = target, Parameter = parameter, TimeoutMs = timeout
            });
        }
        void StopAt(double x, string labelKey)
        {
            var sensor = add("sensor", x, 72, labelKey);
            var detection = Device(sensor).Sensor!;
            detection.DetectionCenterY = 0;
            project.Channels.Single(channel => channel.Id == detection.OutputChannelId).Name = sensor.Name;
            Step("conveyor-run", conveyor.Name, SequenceStepAction.SetSignal, drive.RunCommandChannelId, "true");
            Step("detect", sensor.Name, SequenceStepAction.WaitSignal, detection.OutputChannelId, "true", UnitSequenceGenerator.FeedTimeoutMs);
            Step("conveyor-stop", conveyor.Name, SequenceStepAction.SetSignal, drive.RunCommandChannelId, "false");
        }
        void Inspect(double x, bool height)
        {
            var part = add(height ? "camera3d" : "camera2d", x, 0, height ? "ProcessTemplate.PanelHeight" : "ProcessTemplate.PanelCamera");
            var device = Device(part);
            var camera = device.Camera!;
            camera.Geometry = new CameraGeometryDefinition(120, 90, 320, 240, null, 0, 0);
            camera.NumericalInput = camera.NumericalInput! with
            {
                InputKind = height ? NumericalCameraInputKind.HeightMap3D : NumericalCameraInputKind.Image2D,
                FieldOfView = 120, FieldOfViewHeight = 90, ResolutionWidth = 320, ResolutionHeight = 240
            };
            camera.Inspection = new CameraInspectionDefinition { Provider = CameraInspectionProvider.BuiltIn };
            Step("capture", part.Name, SequenceStepAction.TriggerCamera, device.Id, camera.NumericalInput.RecipeName);
            Step("result", part.Name, SequenceStepAction.WaitVisionResult, device.Id, timeout: 15000);
        }

        Step("feed", unit.Name, SequenceStepAction.FeedUnitWorkpiece, unit.Id, timeout: UnitSequenceGenerator.FeedTimeoutMs);
        if (panel)
        {
            StopAt(280, "ProcessTemplate.PanelArrival");
            Inspect(250, height: false);
            StopAt(630, "ProcessTemplate.PanelHeightArrival");
            Inspect(600, height: true);
        }
        else StopAt(260, "ProcessTemplate.PackArrival");
        StopAt(850, panel ? "ProcessTemplate.PanelDispatch" : "ProcessTemplate.PackDispatch");
        var exit = add("exit", 850, 0, panel ? "ProcessTemplate.PanelExit" : "ProcessTemplate.PackExit");
        exit.Size.Width = 100;
        (exit.MaterialRoute, exit.MaterialConveyorId) = ("auto", conveyor.Id);
        Step("eject", exit.Name, SequenceStepAction.EjectUnitWorkpiece, exit.Id, "auto");
        Step("complete", unit.Name, SequenceStepAction.Complete, "");
        foreach (var step in steps.Where(step => step.Action == SequenceStepAction.WaitVisionResult)) step.FailureStepId = step.NextStepId;
        project.Sequences.Add(new() { Id = "sequence." + unit.Id, UnitId = unit.Id, Name = string.Format(T("Sequence.UnitSequenceName"), unit.Name), Steps = steps });
    }

    /// <summary>복제 접미사 대신 내장 문서의 표시 이름을 쓴다. 사용자 문서나 보관 청사진의 이름은 다루지 않는다.</summary>
    internal static void NamePlacement(UnitClonePlan plan, MachineProjectDocument source, string name)
    {
        plan.Unit.Name = name;
        plan.Unit.SlotName = string.Format(T("MaterialFlow.SlotDefaultFormat"), name);
        foreach (var (part, original) in plan.Components.Zip(source.Layouts.Single().Components)) part.Name = original.Name;
        foreach (var (device, original) in plan.Devices.Zip(source.Devices)) device.Name = original.Name;
        foreach (var (axis, original) in plan.Axes.Zip(source.Axes)) axis.Name = original.Name;
        foreach (var (channel, original) in plan.Channels.Zip(source.Channels)) channel.Name = original.Name;
        var sequence = plan.Sequences.Single();
        sequence.Name = string.Format(T("Sequence.UnitSequenceName"), name);
        foreach (var step in sequence.Steps) step.Name = step.Name.Replace(source.Name, name, StringComparison.Ordinal);
    }

    private static SequenceDefinition AssemblySequence(MachineUnitDefinition unit, DeviceDefinition clamp, DeviceDefinition press)
    {
        var sequence = new SequenceDefinition { Id = "sequence." + unit.Id, UnitId = unit.Id, Name = string.Format(T("Sequence.UnitSequenceName"), unit.Name) };
        void Add(string role, string name, SequenceStepAction action, string target, string parameter = "", int timeout = 0)
        {
            var id = $"s{sequence.Steps.Count + 1:00}";
            if (sequence.Steps.Count > 0) sequence.Steps[^1].NextStepId = id;
            sequence.Steps.Add(new SequenceStepDefinition
            {
                Id = id, Name = UnitSequenceGenerationWorkflow.StepName(role, name), Action = action,
                TargetId = target, Parameter = parameter, TimeoutMs = timeout
            });
        }
        void Move(DeviceDefinition device, bool extend)
        {
            var cylinder = device.Cylinder!;
            Add(extend ? "extend" : "retract", device.Name, SequenceStepAction.SetSignal, cylinder.ExtendCommandChannelId!, extend ? "true" : "false");
            Add(extend ? "extended" : "retracted", device.Name, SequenceStepAction.WaitSignal,
                extend ? cylinder.ExtendedSensorChannelId! : cylinder.RetractedSensorChannelId!, "true", UnitSequenceGenerator.MotionTimeoutMs);
        }
        Add("feed", unit.Name, SequenceStepAction.FeedUnitWorkpiece, unit.Id, timeout: UnitSequenceGenerator.FeedTimeoutMs);
        Move(clamp, true);
        Move(press, true);
        Move(press, false);
        Move(clamp, false);
        Add("eject", unit.Name, SequenceStepAction.EjectUnitWorkpiece, unit.Id, "auto");
        Add("complete", unit.Name, SequenceStepAction.Complete, "");
        return sequence;
    }
}
