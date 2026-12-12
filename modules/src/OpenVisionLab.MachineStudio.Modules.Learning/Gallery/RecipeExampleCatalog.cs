using System.IO;
using System.Text.Json;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Persistence.Projects;

namespace OpenVisionLab.MachineStudio.Modules.Learning.Gallery;

/// <summary>레시피 예제 카드 한 장의 부품 한 줄("컨베이어 1")이다.</summary>
public sealed record RecipeExamplePart(string Name, int Count);

/// <summary>카드 부품 줄의 항목 하나. 시안은 이름만 span이고 뒤의 " 1 ·"는 글 마디라 둘을 따로 그린다.</summary>
public sealed record RecipeExamplePartItem(string Name, string Tail);

/// <summary>
/// 역할: 예제 카드 한 장의 표시 자료. 팩의 문구 키가 없으면 레시피에서 읽은 사용자 이름을 그대로 보인다.
/// 상태: 불변. FileName으로 원본 예제와 연결하며, 옛 호출자는 제목 기반 연결을 유지한다.
/// </summary>
public sealed record RecipeExampleCard(
    string Title,
    string Description,
    string Scale,
    string Kind,
    string Link,
    int UnitCount,
    int DeviceCount,
    int StepCount,
    IReadOnlyList<RecipeExamplePart> Parts)
{
    public string? TitleKey { get; init; }
    public string? DescriptionKey { get; init; }
    public string? FileName { get; init; }
    public bool IsTutorialStarter { get; init; }
    public string DisplayTitle => TitleKey is { } key ? OpenVisionLanguageService.T(key, Title, Title) : Title;
    public string DisplayDescription => DescriptionKey is { } key ? OpenVisionLanguageService.T(key, Description, Description) : Description;

    /// <summary>시안 s6-parts 줄: "컨베이어 1 · 투입 위치 1 · …".</summary>
    public string PartsText => string.Join(" · ", Parts.Select(part => $"{part.Name} {part.Count}"));

    public IReadOnlyList<RecipeExamplePartItem> PartItems => Parts
        .Select((part, index) => new RecipeExamplePartItem(part.Name, index < Parts.Count - 1 ? $" {part.Count} · " : $" {part.Count}"))
        .ToArray();

    /// <summary>시안 small 줄: "1개 유닛 · 4개 장치 · 4개 스텝".</summary>
    public string SummaryText => $"{UnitCount}개 유닛 · {DeviceCount}개 장치 · {StepCount}개 스텝";
}

/// <summary>예제 카드 자료를 폴더에서 읽고 규모 · 분야 · 연동 · 장치 필터를 적용한다.</summary>
public static class RecipeExampleCatalog
{
    public const string All = "전체";
    internal const string CardsFileName = "example-cards.json";

    public static IReadOnlyList<string> ScaleOptions { get; } = new[] { All, "소", "중", "대" };
    public static IReadOnlyList<string> KindOptions { get; } = new[] { All, "제어만", "2D", "3D" };
    public static IReadOnlyList<string> LinkOptions { get; } = new[] { All, "내장", "외부" };
    public static IReadOnlyList<string> DeviceOptions { get; } = new[]
    {
        All, "컨베이어", "센서", "리니어 축", "실린더", "2D 카메라", "3D 프로파일 센서",
        "디지털 I/O", "회전 인덱스 테이블", "I/O 점 블록", "픽 앤 플레이스 로봇"
    };

    internal static IReadOnlyList<RecipeExampleCard> Load(IEnumerable<string> folders)
    {
        var roots = folders.Where(Directory.Exists).ToArray();
        var cards = new List<RecipeExampleCard>();
        var hasCardList = false;
        foreach (var folder in roots)
        {
            var path = Path.Combine(folder, CardsFileName);
            if (!File.Exists(path)) continue;
            hasCardList = true;
            try
            {
                foreach (var card in JsonSerializer.Deserialize<RecipeExampleCard[]>(File.ReadAllText(path)) ?? [])
                {
                    if (card is null || card.FileName is not { Length: > 0 } fileName
                        || fileName != Path.GetFileName(fileName) || !fileName.EndsWith(".ovmachine", StringComparison.OrdinalIgnoreCase)
                        || !File.Exists(Path.Combine(folder, fileName)) || card.Parts is null
                        || card.Parts.Any(part => part is null || part.Name is null)
                        || card.Title is null || card.Description is null || card.Scale is null || card.Kind is null || card.Link is null) continue;
                    // 둘 이상의 팩을 설치해도 첫 과제에서 가리키는 카드는 한 장이다.
                    cards.Add(card.IsTutorialStarter && cards.Any(item => item.IsTutorialStarter) ? card with { IsTutorialStarter = false } : card);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { }
        }

        // 팩은 자기 카드와 순서를 소유한다. 팩이 없는 코어는 실제 배포된 레시피만 표시한다.
        if (hasCardList) return cards;
        foreach (var folder in roots)
        {
            try
            {
                foreach (var entry in new ProjectDocumentFileCatalog().Enumerate(folder))
                {
                    var project = entry.Document;
                    var parts = project.Layouts.SelectMany(layout => layout.Components)
                        .Where(component => component.Kind is not (LayoutComponentKind.MachineFrame or LayoutComponentKind.Workpiece))
                        .GroupBy(component => PartName(component.Kind))
                        .Select(group => new RecipeExamplePart(group.Key, group.Count())).ToArray();
                    var units = project.Stations.Sum(station => station.Units.Count);
                    var cameras = project.Devices.Where(device => device.Camera is not null).ToArray();
                    var has3d = cameras.Any(device => device.Camera!.NumericalInput?.InputKind == NumericalCameraInputKind.HeightMap3D);
                    var has2d = cameras.Any(device => device.Camera!.NumericalInput?.InputKind != NumericalCameraInputKind.HeightMap3D);
                    cards.Add(new(project.Name, project.Sequences.FirstOrDefault()?.Name ?? string.Empty,
                        units > 2 ? "대" : units > 1 ? "중" : "소", has2d && has3d ? "2D·3D" : has3d ? "3D" : has2d ? "2D" : "제어만",
                        "내장 판정", units, parts.Sum(part => part.Count), project.Sequences.Sum(sequence => sequence.Steps.Count), parts)
                        { FileName = entry.FileName });
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or NotSupportedException) { }
        }
        return cards;
    }

    private static string PartName(LayoutComponentKind kind) => kind switch
    {
        LayoutComponentKind.LinearStage => "리니어 축",
        LayoutComponentKind.RotaryStage => "회전 인덱스 테이블",
        LayoutComponentKind.DigitalSensor => "센서",
        LayoutComponentKind.PneumaticCylinder => "실린더",
        LayoutComponentKind.Conveyor => "컨베이어",
        LayoutComponentKind.Camera => "2D 카메라",
        LayoutComponentKind.DigitalIo => "디지털 I/O",
        LayoutComponentKind.FeedPosition => "투입 위치",
        LayoutComponentKind.ExitPosition => "배출 위치",
        LayoutComponentKind.Robot => "픽 앤 플레이스 로봇",
        _ => kind.ToString()
    };

    /// <summary>
    /// 필터 규칙(시안 JS는 옮기지 않은 표시용 규칙): 네 줄을 모두 만족하는 카드만 남긴다.
    /// 분야는 카드 칩이 "2D·3D"면 2D와 3D 양쪽에 걸리고, 연동은 칩 글의 앞부분("내장 판정" · "외부 검사 프로그램")으로 맞추며, 장치는 부품 이름이 같은 카드를 남긴다.
    /// </summary>
    public static bool Matches(RecipeExampleCard card, string scale = All, string kind = All, string link = All, IReadOnlyCollection<string>? devices = null) =>
        (scale == All || card.Scale == scale)
        && (kind == All || card.Kind.Split('·').Contains(kind))
        && (link == All || card.Link.StartsWith(link, StringComparison.Ordinal))
        && (devices is null || devices.All(device => card.Parts.Any(part => part.Name == device)));

}
