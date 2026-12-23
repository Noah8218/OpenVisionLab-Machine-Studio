using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: 빈 레시피에서 고르는 라인 형태 표(SK_FORMS). 이름 · 바탕 장치를 한 곳에 둔다.
/// 흐름: MainViewModel.PickLineFormCommand가 BaseDeviceNames를 적힌 순서대로 장치 라이브러리 추가 경로에 넘긴다.
/// 상태: 상태 없는 불변 표. 장치 이름은 DeviceCardCatalog의 한국어 원문이다(화면에서는 Tr로 옮긴다).
/// 로봇 픽 앤 플레이스(넷째 형태)는 장치 표가 아니라 예제 29 복사라 이 표에 없고, MainViewModel이 따로 처리한다. 카드 글의 개수는 RobotExampleCounts가 실제로 만들어 센다.
/// </summary>
internal sealed record LineForm(string Key, string NameLocKey, IReadOnlyList<string> BaseDeviceNames, IReadOnlyList<string> FirstDeviceNames);

internal static class LineFormCatalog
{
    public const string InspectionKey = "inspection-conveyor";
    public const string SortKey = "inspection-sort";
    private static readonly string[] ConveyorBase = ["벨트 컨베이어", "투입 위치", "배출 위치"];
    public static readonly LineForm Inspection = new(InspectionKey, "LineForm.Inspection",
        [.. ConveyorBase, "광전 센서", "2D 에어리어 카메라"], []);

    public static IReadOnlyList<LineForm> All { get; } = new LineForm[]
    {
        new("conveyor", "LineForm.Conveyor", ConveyorBase,
            new[] { "광전 센서", "2D 에어리어 카메라", "공압 실린더", "3D 프로파일 센서", "디지털 I/O", "서보 축", "타워램프", "압력 센서(아날로그)", "조명", "라인스캔 카메라" }),
        new("rotary", "LineForm.Rotary", new[] { "회전 인덱스 테이블", "투입 위치", "배출 위치" },
            new[] { "2D 에어리어 카메라" }),
        new("axis", "LineForm.Axis", new[] { "서보 축" },
            new[] { "공압 실린더", "디지털 I/O" }),
    }.Where(form => form.Key != "rotary" || DeviceRuntimes.HasEquipment).ToArray();
}

/// <summary>카드의 형태 버튼 한 개(형태 이름 + 바탕 장치 이름).</summary>
public sealed record LineFormButtonItem(string Key, string Name, string Devices);

internal static class RobotPickPlaceCard
{
    public const string Key = "robot";
    public static bool IsAvailable => DeviceRuntimes.HasEquipment;
    public static string? TryAddParts(MachineProjectDocument project, string unitId, bool cameraAtPickPoint) =>
        DeviceRuntimes.AddPickPlaceParts(project, unitId, cameraAtPickPoint);


    private static readonly Lazy<(int Devices, int Steps)> Counts = new(Count);

    /// <summary>빈 레시피 하나에 예제 부품을 놓고 시퀀스 자동 생성을 돌려 센 장치 · 스텝 개수(생성이 놓는 NG 놓기 자리 포함, 종료 스텝 제외). 카드 글과 클릭 결과가 같은 경로라 같은 수가 된다.</summary>
    public static (int Devices, int Steps) RobotExampleCounts => Counts.Value;

    private static (int Devices, int Steps) Count()
    {
        var project = new MachineProjectDocument
        {
            MaterialFlow = { Enabled = true },
            Stations = [new() { Id = "s", Name = "Station", Units = [new() { Id = "u", Name = "Unit" }] }]
        };
        if (TryAddParts(project, "u", cameraAtPickPoint: true) is not null) return (0, 0);
        UnitSequenceGenerationWorkflow.Apply(project, "u");
        return (project.Layouts.Sum(layout => layout.Components.Count),
            project.Sequences.Sum(sequence => sequence.Steps.Count(step => step.Action != SequenceStepAction.Complete)));
    }
}
