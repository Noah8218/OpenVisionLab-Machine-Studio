using System.Globalization;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Readiness;

namespace OpenVisionLab.Machine.Modules.Analysis.Readiness;

/// <summary>
/// 역할: 점검 · 알람 항목의 SetValue 고칠 길 하나를 프로젝트 문서에 적용한다.
/// 흐름: 고칠 길 종류 확인 → 대상(스텝 · 부품) 찾기 → 값 해석 → 성공했을 때만 문서에 쓴다.
/// 상태: 없음. 코어 RunCheckFixApplier가 이 구현을 값 고치기 자리로 쓴다. 적용할 수 없으면 false를 돌려주고 문서를 바꾸지 않는다.
/// 연관 클래스: RunCheckFix(입력, RunCheckItemBuilder · RunAlarmItemBuilder가 만든다), MachineProjectDocument(수정 대상).
/// </summary>
public sealed class RunCheckFixes : IRunCheckFixProvider
{
    // GoToTarget · OpenSettings는 화면 이동, RegenerateSequence · AddComponent는 Studio UnitSequenceGenerationWorkflow(라인 C)가 맡는다.
    public bool TryApply(MachineProjectDocument project, RunCheckFix fix)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(fix);
        if (fix.Kind != RunCheckFixKind.SetValue || fix.Value is not { } value) return false;
        return fix.Target.Kind switch
        {
            RunCheckTargetKind.Step => ApplyToStep(project, fix.Target, value),
            RunCheckTargetKind.Component => ApplyToComponent(project, fix.Target, value),
            RunCheckTargetKind.Setting => ApplyToSetting(project, fix.Target, value),
            RunCheckTargetKind.Unit => ApplyToUnit(project, fix.Target, value),
            _ => false
        };
    }

    // SetValue 대상의 현재 값을 문자열(불변 문화권)로 읽는다. 알람 띠 토스트의 "앞 → 뒤"용이며 문서는 바꾸지 않는다.
    // 지원: Step의 Parameter · TimeoutMs(초로 환산, 소수 1자리), Component의 Transform.X. 나머지는 null.
    public string? TryReadCurrent(MachineProjectDocument project, RunCheckFix fix)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(fix);
        if (fix.Kind != RunCheckFixKind.SetValue) return null;
        var target = fix.Target;
        if (target.Kind == RunCheckTargetKind.Step)
        {
            var step = project.Sequences.FirstOrDefault(sequence => sequence is not null && sequence.Id == target.SequenceId)
                ?.Steps.FirstOrDefault(item => item is not null && item.Id == target.Id);
            return target.Field switch
            {
                "Parameter" => step?.Parameter,
                "TimeoutMs" when step is not null => (step.TimeoutMs / 1000d).ToString("0.#", CultureInfo.InvariantCulture),
                _ => null
            };
        }
        if (target.Kind == RunCheckTargetKind.Component && target.Field == "Transform.X")
            return project.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(item => item is not null && item.Id == target.Id)
                ?.Transform.X.ToString(CultureInfo.InvariantCulture);
        if (target.Kind == RunCheckTargetKind.Component && target.Field == "Camera.OffsetX")
        {
            var offsetPart = project.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(item => item is not null && item.Id == target.Id);
            var offsetCamera = project.Devices.FirstOrDefault(device => device is not null && device.Id == offsetPart?.BehaviorBindingId)?.Camera;
            return (offsetCamera?.Geometry?.OffsetX ?? offsetCamera?.NumericalInput?.CameraOffsetX)?.ToString(CultureInfo.InvariantCulture);
        }
        if (target.Kind == RunCheckTargetKind.Component && target.Field is "Geometry.FieldOfViewWidth" or "Geometry.FieldOfViewHeight" or "Geometry.CenterY" or "ScanLength")
        {
            var part = project.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(item => item is not null && item.Id == target.Id);
            var camera = project.Devices.FirstOrDefault(device => device is not null && device.Id == part?.BehaviorBindingId)?.Camera;
            double? current = target.Field switch
            {
                "Geometry.FieldOfViewWidth" => camera?.Geometry?.FieldOfViewWidth,
                "Geometry.FieldOfViewHeight" => camera?.Geometry?.FieldOfViewHeight,
                "Geometry.CenterY" => camera?.Geometry?.CenterY,
                _ => camera?.ScanLength
            };
            return current?.ToString(CultureInfo.InvariantCulture);
        }
        return null;
    }

    private static bool ApplyToStep(MachineProjectDocument project, RunCheckTarget target, string value)
    {
        var step = project.Sequences.FirstOrDefault(sequence => sequence is not null && sequence.Id == target.SequenceId)
            ?.Steps.FirstOrDefault(item => item is not null && item.Id == target.Id);
        if (step is null) return false;
        switch (target.Field)
        {
            case "TimeoutMs":
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int timeout) || timeout < 0) return false;
                step.TimeoutMs = timeout;
                return true;
            case "Parameter":
                step.Parameter = value;
                return true;
            case "TargetId":
                step.TargetId = value;
                return true;
            default:
                return false;
        }
    }

    private static bool ApplyToComponent(MachineProjectDocument project, RunCheckTarget target, string value)
    {
        var part = project.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(item => item is not null && item.Id == target.Id);
        if (part is null) return false;
        switch (target.Field)
        {
            case "MaterialConveyorId":
                part.MaterialConveyorId = value;
                if (part.Kind == LayoutComponentKind.FeedPosition) MoveFeedOntoCarrier(project, part);
                return true;
            case "Transform.X":
                if (!TryParseFinite(value, out double x)) return false;
                part.Transform.X = x;
                return true;
            case "Transform.Position":
                string[] pieces = value.Split(';');
                if (pieces.Length != 2 || !TryParseFinite(pieces[0], out double positionX) || !TryParseFinite(pieces[1], out double positionY)) return false;
                (part.Transform.X, part.Transform.Y) = (positionX, positionY);
                return true;
            case "RobotPoint.P3":
                string[] ngPieces = value.Split(';');
                if (ngPieces.Length != 2 || !TryParseFinite(ngPieces[0], out double ngX) || !TryParseFinite(ngPieces[1], out double ngY)) return false;
                var ngPoint = project.Devices.FirstOrDefault(device => device is not null && device.Id == part.BehaviorBindingId)?.Robot?.Points.FirstOrDefault(point => point.Id == "p3");
                if (ngPoint is null) return false;
                (ngPoint.X, ngPoint.Y) = (ngX, ngY);
                return true;
            case "Inspection.TimeoutSeconds":
                // R371: 그 카메라의 응답 제한(1~120 s). 검사 설정이 없거나 범위 밖이면 바꾸지 않는다.
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int limitSeconds) || limitSeconds is < 1 or > 120
                    || project.Devices.FirstOrDefault(device => device is not null && device.Id == part.BehaviorBindingId)?.Camera?.Inspection is not { } limitInspection) return false;
                limitInspection.TimeoutSeconds = limitSeconds;
                return true;
            case "Camera.InspectionMode":
                // R5Z73: 결과 연동을 참고용(record)으로만 바꾼다. 내장 판정이거나 검사 설정이 없으면 바꿀 것이 없다.
                if (value != "record" || project.Devices.FirstOrDefault(device => device is not null && device.Id == part.BehaviorBindingId)?.Camera?.Inspection is not { } inspection) return false;
                inspection.Mode = CameraInspectionResultMode.Record;
                return true;
            case "Robot.Tool":
                // R5R0: 집기 도구 값은 gripper | vacuum만 받는다.
                if (value is not ("gripper" or "vacuum") || project.Devices.FirstOrDefault(device => device is not null && device.Id == part.BehaviorBindingId)?.Robot is not { } robot) return false;
                robot.Tool = value;
                return true;
            case "Geometry.FieldOfViewWidth":
                if (!TryParseFinite(value, out double width) || width <= 0) return false;
                var camera = project.Devices.FirstOrDefault(device => device is not null && device.Id == part.BehaviorBindingId)?.Camera;
                if (camera?.Geometry is not { } geometry) return false;
                camera.Geometry = geometry with { FieldOfViewWidth = width };
                return true;
            case "Geometry.FieldOfViewHeight":
                if (!TryParseFinite(value, out double height) || height <= 0) return false;
                var heightCamera = project.Devices.FirstOrDefault(device => device is not null && device.Id == part.BehaviorBindingId)?.Camera;
                if (heightCamera?.Geometry is not { } heightGeometry) return false;
                heightCamera.Geometry = heightGeometry with { FieldOfViewHeight = height };
                return true;
            case "Geometry.CenterY":
                if (!TryParseFinite(value, out double centerY)) return false;
                var centerCamera = project.Devices.FirstOrDefault(device => device is not null && device.Id == part.BehaviorBindingId)?.Camera;
                if (centerCamera?.Geometry is not { } centerGeometry) return false;
                centerCamera.Geometry = centerGeometry with { CenterY = centerY };
                return true;
            case "Camera.OffsetX":
                // R5P1: 카메라 기하(Geometry)가 있으면 거기, 없으면 숫자 입력(NumericalInput)에 쓴다. FromCaptureMiss가 읽는 쪽과 같다.
                if (!TryParseFinite(value, out double offsetX)) return false;
                var offsetCamera = project.Devices.FirstOrDefault(device => device is not null && device.Id == part.BehaviorBindingId)?.Camera;
                if (offsetCamera?.Geometry is { } offsetGeometry) offsetCamera.Geometry = offsetGeometry with { OffsetX = offsetX };
                else if (offsetCamera?.NumericalInput is { } numerical) offsetCamera.NumericalInput = numerical with { CameraOffsetX = offsetX };
                else return false;
                return true;
            case "ScanLength":
                if (!TryParseFinite(value, out double scanLength)) return false;
                var scanCamera = project.Devices.FirstOrDefault(device => device is not null && device.Id == part.BehaviorBindingId)?.Camera;
                if (scanCamera is null) return false;
                scanCamera.ScanLength = scanLength;
                return true;
            default:
                return false;
        }
    }

    private static bool ApplyToUnit(MachineProjectDocument project, RunCheckTarget target, string value)
    {
        var units = project.Stations.SelectMany(station => station.Units).ToList();
        var unit = units.FirstOrDefault(item => item is not null && item.Id == target.Id);
        if (target.Field == "FixedJig")
        {
            // R5N1: 값은 "X;Y"(고정 지그 제품 자리). 이미 켜진 유닛은 바꾸지 않는다.
            string[] pieces = value.Split(';');
            if (unit is null || unit.FixedJigEnabled == true || pieces.Length != 2 || !TryParseFinite(pieces[0], out double jigX) || !TryParseFinite(pieces[1], out double jigY)) return false;
            (unit.FixedJigEnabled, unit.FixedProductX, unit.FixedProductY) = (true, jigX, jigY);
            return true;
        }
        if (target.Field == "MoveCaptureBeforeExit")
        {
            // R5ZR3: 값은 카메라 장치 id. 그 유닛 시퀀스(target.SequenceId가 있으면 그 시퀀스)에서 촬영 묶음을 첫 판정 분기 · 배출 앞으로 옮긴다.
            if (unit is null) return false;
            var sequences = project.Sequences.Where(item => item is not null && item.UnitId == unit.Id && (target.SequenceId is null || item.Id == target.SequenceId));
            return sequences.Any(sequence => CaptureStepMover.TryMove(sequence, value));
        }
        if (target.Field != "ReceiveFromUnitId") return false;
        if (unit is null || unit.Id == value || units.All(item => item.Id != value)) return false;
        unit.ReceiveFromUnitId = value;
        return true;
    }

    // 투입 위치를 이송 장치에 연결하면 이송 장치 밖에 있던 자리를 안쪽으로 옮긴다(컨베이어: 사각형 안, 회전 테이블: 반지름 위).
    // shortcut: 회전한 컨베이어는 옮기지 않는다, 회전 컨베이어 위 투입이 필요해지면 회전 좌표로 계산한다.
    private static void MoveFeedOntoCarrier(MachineProjectDocument project, LayoutComponentDefinition feed)
    {
        var carrier = project.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(item => item is not null && item.Id == feed.MaterialConveyorId);
        if (carrier is null) return;
        if (carrier.Kind == LayoutComponentKind.Conveyor)
        {
            if (carrier.Transform.RotationDegrees != 0 || carrier.Size.Width <= 0 || carrier.Size.Height <= 0) return;
            feed.Transform.X = Math.Clamp(feed.Transform.X, carrier.Transform.X - carrier.Size.Width / 2, carrier.Transform.X + carrier.Size.Width / 2);
            feed.Transform.Y = Math.Clamp(feed.Transform.Y, carrier.Transform.Y - carrier.Size.Height / 2, carrier.Transform.Y + carrier.Size.Height / 2);
        }
        else if (carrier.Kind == LayoutComponentKind.RotaryStage
            && project.Devices.FirstOrDefault(device => device is not null && device.IndexTable?.RotaryStageComponentId == carrier.Id)?.IndexTable is { Radius: > 0 } table)
        {
            double dx = feed.Transform.X - carrier.Transform.X, dy = feed.Transform.Y - carrier.Transform.Y, distance = Math.Sqrt(dx * dx + dy * dy);
            if (table.IsFeedDistanceAllowed(distance)) return;
            (double ux, double uy) = distance > 0 ? (dx / distance, dy / distance) : (1d, 0d);
            (feed.Transform.X, feed.Transform.Y) = (carrier.Transform.X + ux * table.Radius, carrier.Transform.Y + uy * table.Radius);
        }
    }

    private static bool ApplyToSetting(MachineProjectDocument project, RunCheckTarget target, string value)
    {
        if (target.Field != "Channel.InitialValue" || !TryParseFinite(value, out double initial)) return false;
        var channel = project.Channels.FirstOrDefault(item => item is not null && item.Id == target.Id);
        if (channel is null) return false;
        channel.InitialValue = initial;
        return true;
    }

    private static bool TryParseFinite(string value, out double number) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);
}
