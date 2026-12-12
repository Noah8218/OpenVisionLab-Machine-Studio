using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.MachineStudio.Modules.Learning.Lessons;

/// <summary>예제 사본은 새 레시피 ID를 받는다. 실습 대상은 사본에 남아 있는 장비와 유닛으로 구분한다.</summary>
internal sealed record IndustryLesson(string UnitId, string Key, int CameraCount)
{
    internal const int Level = 5;
    internal bool Troubleshooting => CameraCount == 0;
    internal int TaskCount => Troubleshooting ? 5 : UnitId == "bearing" ? 1 : 2;

    internal static IndustryLesson? For(MachineProjectDocument document)
    {
        if (document.Stations is not [{ Id: "training-line", Units: [var unit] }]) return null;
        return unit.Id switch
        {
            "parcel" => new(unit.Id, "Parcel", 0),
            "pcb" => new(unit.Id, "Board", 1),
            "chip" => new(unit.Id, "Chip", 2),
            "battery" => new(unit.Id, "Battery", 1),
            "bearing" => new(unit.Id, "Bearing", 1),
            _ => null
        };
    }

    // 실행 접수와 세대는 호출자가 확인한다. 같은 제품의 카메라별 판정과 실제 배출 위치를 함께 채점한다.
    internal string? CheckResult(MachineProjectDocument document, MachineRunRecord record, bool reject, SimulationSnapshot? snapshot)
    {
        if (record.Outcome != "Completed" || record.Faults.Count != 0) return "IndustryRunFailed";
        if (record.Products is not [{ State: "Exited" } product] || product.UnitId != UnitId)
            return "IndustryNoExit";
        if (product.NgSample != reject) return reject ? "IndustryNeedSample" : "IndustryNeedNormal";

        string verdict = reject ? "NG" : "OK";
        string route = Troubleshooting || UnitId == "bearing" ? "COMMON" : verdict;
        var layout = document.Layouts.FirstOrDefault(item => item.Id == document.Simulation.ActiveLayoutId);
        var exit = layout?.Components.FirstOrDefault(part => part.UnitId == UnitId && part.Kind == LayoutComponentKind.ExitPosition &&
            part.Id == product.ExitPositionId && part.MaterialRoute == route);
        if (layout is null || exit is null) return "IndustryWrongExit";
        if (Troubleshooting) return null;

        if (UnitId == "bearing")
        {
            var table = layout.Components.FirstOrDefault(part => part.UnitId == UnitId && part.Kind == LayoutComponentKind.RotaryStage &&
                part.Id == exit.MaterialConveyorId);
            if (table is null || !document.Devices.Any(device => device.IndexTable is { StationCount: 4 } index &&
                    index.RotaryStageComponentId == table.Id))
                return "IndustryTableExit";
            var axis = snapshot?.Axes.FirstOrDefault(item => item.Id == table.BehaviorBindingId);
            if (snapshot?.ProjectId != document.Id || axis is not { Position: 360, Velocity: 0 } || axis.DriveAlarmActive)
                return "IndustryTablePosition";
        }

        var cameras = layout.Components.Where(part => part.UnitId == UnitId && part.Kind == LayoutComponentKind.Camera)
            .OrderBy(part => part.Transform.X).Select(part => part.BehaviorBindingId).ToArray();
        if (cameras.Length != CameraCount || record.Captures.Count != CameraCount) return "IndustryMissingCapture";
        for (var i = 0; i < CameraCount; i++)
        {
            var capture = record.Captures[i];
            if (capture.ProductId != product.Id || capture.CameraId != cameras[i] || capture.ImageError is not null)
                return "IndustryMissingCapture";
            if (UnitId == "battery" && (capture.PixelFormat != "HeightMapFloat32LE" ||
                capture.HeightMapMeasurement is not { ValidSampleCount: > 0, PeakMillimeters: not null, NotMeasurableReason: null }))
                return "IndustryHeightMissing";
            string expected = reject && i == CameraCount - 1 ? "NG" : "OK";
            if (capture.Verdict != expected) return reject && CameraCount == 2 ? "IndustryLeadOnly" : "IndustryVerdict";
        }
        return product.Verdict == verdict ? null : "IndustryVerdict";
    }
}
