using System.Globalization;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal enum TableNgSlotRole { Feed, Camera, Sensor, OkExit, NgExit }

/// <param name="Occupant">다른 장치가 차지한 역할. 없으면 null, 칸 0은 항상 Feed. NG 배출 위치만 있는 칸은 NgExit.</param>
/// <param name="IsCurrent">지금 NG 배출 위치가 있는 칸.</param>
/// <param name="IsFree">고를 수 있는 칸: 칸 0 제외, 카메라 · 센서 · OK 배출이 없는 칸(지금 NG 칸 포함).</param>
internal sealed record TableNgSlotView(int Index, TableNgSlotRole? Occupant, bool IsCurrent, bool IsFree, bool IsRecommended);

/// <param name="RecommendedIndex">고를 수 있는 칸 중 번호가 가장 큰 칸. 없으면 null.</param>
internal sealed record TableNgSlotInfo(string UnitId, string TableStageId, int StationCount, bool HasNgExit, int? CurrentIndex, int? RecommendedIndex, IReadOnlyList<TableNgSlotView> Slots, CameraSlotInfo Geometry);

internal enum TableNgSlotChoiceKind { Slot, NoNgPath, DoubleSlots, Closed }

internal readonly record struct TableNgSlotChoice(TableNgSlotChoiceKind Kind, int SlotIndex = -1);

internal enum TableNgSlotOutcomeKind { Unchanged, Placed, NoNgPath }

internal sealed record TableNgSlotOutcome(TableNgSlotOutcomeKind Kind, int SlotIndex, bool ProjectMutated);

/// <summary>회전 테이블 유닛의 NG 배출 칸 고르기(계산 + 프로젝트 반영). 칸 번호 · 자리는 IndexTableCameraSlots와 같은 규칙(투입 위치 각도 기준)이며, 카메라 기준은 그 유닛의 첫 Camera 부품이다.</summary>
internal static class TableNgSlots
{
    internal const int MaxStationCount = 32;

    public static TableNgSlotInfo? Describe(MachineProjectDocument project, string unitId)
    {
        var parts = PartsOf(project, unitId);
        var camera = parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.Camera);
        if (camera is null || parts.Any(part => part.Kind == LayoutComponentKind.Conveyor)) return null;
        var exits = parts.Where(part => part.Kind == LayoutComponentKind.ExitPosition).ToList();
        if (!exits.Any(part => part.MaterialRoute == "OK") && !exits.Any(part => part.MaterialRoute is null or "auto" or "COMMON")) return null;
        if (FindTable(project, parts) is not { } found || IndexTableCameraSlots.Describe(project, camera) is not { } geometry) return null;

        int count = geometry.Slots.Count;
        int StationAt(double x, double y)
        {
            double angle = Math.Atan2(y - geometry.CenterY, x - geometry.CenterX) * 180d / Math.PI;
            return ((int)Math.Round((angle - geometry.FeedAngle) / (360d / count), MidpointRounding.AwayFromZero) % count + count) % count;
        }
        int StationOf(LayoutComponentDefinition part) => StationAt(part.Transform.X, part.Transform.Y);

        var roles = new Dictionary<int, HashSet<TableNgSlotRole>>();
        void Mark(int slot, TableNgSlotRole role)
        {
            if (!roles.TryGetValue(slot, out var set)) roles[slot] = set = [];
            set.Add(role);
        }
        Mark(0, TableNgSlotRole.Feed);
        foreach (var part in parts)
        {
            switch (part.Kind)
            {
                case LayoutComponentKind.Camera: Mark(StationOf(part), TableNgSlotRole.Camera); break;
                case LayoutComponentKind.DigitalSensor:
                    var (zoneX, zoneY) = LibraryAutoPlacement.SensorZoneCenter(project, part); // R5K2: 센서는 감지 영역 가운데 기준
                    Mark(StationAt(zoneX, zoneY), TableNgSlotRole.Sensor);
                    break;
                case LayoutComponentKind.ExitPosition: Mark(StationOf(part), part.MaterialRoute == "NG" ? TableNgSlotRole.NgExit : TableNgSlotRole.OkExit); break;
            }
        }

        var ngExit = exits.FirstOrDefault(part => part.MaterialRoute == "NG");
        int? current = ngExit is null ? null : StationOf(ngExit);
        TableNgSlotRole? OccupantOf(int slot) =>
            !roles.TryGetValue(slot, out var set) ? null
            : new[] { TableNgSlotRole.Feed, TableNgSlotRole.Camera, TableNgSlotRole.OkExit, TableNgSlotRole.Sensor, TableNgSlotRole.NgExit }.Cast<TableNgSlotRole?>().FirstOrDefault(role => set.Contains(role!.Value));
        bool IsFree(int slot) => slot != 0 && OccupantOf(slot) is null or TableNgSlotRole.NgExit;
        int? recommended = Enumerable.Range(0, count).Where(IsFree).Select(slot => (int?)slot).LastOrDefault();
        var slots = Enumerable.Range(0, count).Select(slot => new TableNgSlotView(slot, OccupantOf(slot), slot == current, IsFree(slot), slot == recommended)).ToArray();
        return new TableNgSlotInfo(unitId, found.Stage.Id, count, ngExit is not null, current, recommended, slots, geometry);
    }

    /// <summary>R225d 조건: 칸을 고를 수 있는 유닛에 NG 배출 위치가 없고 아직 한 번도 안 골랐을 때(tblNg가 null).</summary>
    public static bool NeedsFirstPick(MachineProjectDocument project, string unitId) =>
        Describe(project, unitId) is { HasNgExit: false } && UnitOf(project, unitId) is { TableNgSlot: null };

    /// <summary>NG 배출 칸 고르기가 켜져 있으면 null, 꺼져 있으면 이유 문구.</summary>
    public static string? DisabledReason(MachineProjectDocument project, string unitId)
    {
        if (PartsOf(project, unitId).Any(part => part.Kind == LayoutComponentKind.Conveyor)) return OpenVisionLanguageService.T("S1K.Ng.DisabledConveyor");
        return Describe(project, unitId) is null ? OpenVisionLanguageService.T("S1K.Ng.DisabledNeeds") : null;
    }

    /// <summary>ask가 정한 대로 프로젝트를 고친다. 칸 수 2배는 다시 조사해 ask를 다시 부른다. ProjectMutated는 프로젝트 값이 실제로 바뀐 때만 true.</summary>
    public static TableNgSlotOutcome Resolve(MachineProjectDocument project, string unitId, bool isRepick, Func<TableNgSlotInfo, TableNgSlotChoice> ask)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(ask);
        var unit = UnitOf(project, unitId);
        bool mutated = false;
        TableNgSlotOutcome Unchanged() => new(TableNgSlotOutcomeKind.Unchanged, -1, mutated);
        while (true)
        {
            if (unit is null || Describe(project, unitId) is not { } info) return Unchanged();
            var choice = ask(info);
            if (choice.Kind == TableNgSlotChoiceKind.Closed && !isRepick && info.RecommendedIndex is { } recommended)
                choice = new(TableNgSlotChoiceKind.Slot, recommended);
            // 시안 명세에 없는 경우: 고를 칸도 늘릴 수도 없으면 NG 경로 없음(-1)으로 두어 재생성마다 다시 묻지 않는다.
            else if (choice.Kind == TableNgSlotChoiceKind.Closed && !isRepick && !info.HasNgExit && info.StationCount * 2 > MaxStationCount)
                choice = new(TableNgSlotChoiceKind.NoNgPath);
            switch (choice.Kind)
            {
                case TableNgSlotChoiceKind.Slot:
                    if (!info.Slots.Any(slot => slot.Index == choice.SlotIndex && slot.IsFree) || PlaceNgExit(project, info, choice.SlotIndex) is not { } moved) return Unchanged();
                    mutated |= moved | unit.TableNgSlot != choice.SlotIndex;
                    unit.TableNgSlot = choice.SlotIndex;
                    return new(TableNgSlotOutcomeKind.Placed, choice.SlotIndex, mutated);
                case TableNgSlotChoiceKind.NoNgPath:
                    if (info.HasNgExit) return Unchanged();
                    mutated |= unit.TableNgSlot != -1;
                    unit.TableNgSlot = -1;
                    return new(TableNgSlotOutcomeKind.NoNgPath, -1, mutated);
                case TableNgSlotChoiceKind.DoubleSlots:
                    var table = FindTable(project, PartsOf(project, unitId))?.Table;
                    if (table is null || table.StationCount * 2 > MaxStationCount) return Unchanged();
                    table.StationCount *= 2;
                    mutated = true;
                    break;
                default:
                    return Unchanged();
            }
        }
    }

    // 지금 NG 배출 위치가 있으면 X/Y만 옮기고(같은 칸이면 그대로), 없으면 NG 경로 배출 위치를 새로 만든다. 만들지 못하면 null.
    private static bool? PlaceNgExit(MachineProjectDocument project, TableNgSlotInfo info, int slot)
    {
        var (x, y) = info.Geometry.SpotOf(slot);
        var existing = PartsOf(project, info.UnitId).FirstOrDefault(part => part.Kind == LayoutComponentKind.ExitPosition && part.MaterialRoute == "NG");
        if (existing is not null)
        {
            if (info.CurrentIndex == slot) return false;
            existing.Transform.X = x;
            existing.Transform.Y = y;
            return true;
        }

        var added = new LayoutComponentAuthoringService().TryAdd(project, LayoutComponentKind.ExitPosition, worldX: x, worldY: y, unitId: info.UnitId);
        if (!added.IsSuccess || added.Component is not { } component) return null;
        component.MaterialRoute = "NG";
        // 역할 검증 3회차: 생성기 기본 이름("Exit position 1")이 목록에 영어로 남지 않게 라이브러리 NG 배출구와 같은 저장 이름을 쓴다(LibraryAutoPlacement.ExitNameAndRoute).
        component.Name = LibraryAutoPlacement.NgExitName;
        new LayoutComponentPlacementService().Place(project, added.Layout!, component, x, y, snapToGrid: false);
        return true;
    }

    /// <summary>차지한 칸 목록(번호순). 예: "칸 0 투입", "칸 1 카메라". NG 배출 위치만 있는 칸은 뺀다(지금 칸으로 따로 표시).</summary>
    public static IEnumerable<string> OccupiedSummary(TableNgSlotInfo info) =>
        info.Slots.Where(slot => slot.Occupant is { } role && role != TableNgSlotRole.NgExit)
            .Select(slot => StationLabel(slot.Index) + " " + RoleText(slot.Occupant!.Value));

    internal static string StationLabel(int index) => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Scene.View3DIndexStation"), index);

    internal static string RoleText(TableNgSlotRole role) => OpenVisionLanguageService.T(role switch
    {
        TableNgSlotRole.Feed => "S1K.Ng.RoleFeed",
        TableNgSlotRole.Camera => "S1K.Ng.RoleCamera",
        TableNgSlotRole.Sensor => "S1K.Ng.RoleSensor",
        TableNgSlotRole.OkExit => "S1K.Ng.RoleOkExit",
        _ => "S1K.Ng.RoleNgExit"
    });

    /// <summary>칸 단추 글자: "칸 3 · 추천 (지금 칸)".</summary>
    internal static string SlotButtonText(TableNgSlotView slot) =>
        StationLabel(slot.Index)
        + (slot.IsRecommended ? " · " + OpenVisionLanguageService.T("S1K.Ng.Recommended") : string.Empty)
        + (slot.IsCurrent ? " (" + OpenVisionLanguageService.T("S1K.Ng.Current") + ")" : string.Empty);

    private static List<LayoutComponentDefinition> PartsOf(MachineProjectDocument project, string unitId) =>
        project.Layouts.SelectMany(layout => layout.Components).Where(part => part.UnitId == unitId).ToList();

    private static MachineUnitDefinition? UnitOf(MachineProjectDocument project, string unitId) =>
        project.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == unitId);

    private static (LayoutComponentDefinition Stage, IndexTableDefinition Table)? FindTable(MachineProjectDocument project, List<LayoutComponentDefinition> parts)
    {
        foreach (var stage in parts.Where(part => part.Kind == LayoutComponentKind.RotaryStage))
        {
            var table = project.Devices.FirstOrDefault(device => device.Kind == DeviceKind.IndexTable && device.IndexTable?.RotaryStageComponentId == stage.Id)?.IndexTable;
            if (table is not null && table.StationCount >= 1) return (stage, table);
        }

        return null;
    }
}
