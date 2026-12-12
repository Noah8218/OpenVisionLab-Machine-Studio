namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>확장 도감 한 줄. LibraryName이 있으면 Machine Studio 장치 라이브러리에 같은 역할의 장치가 있다.</summary>
public sealed record DeviceExtensionCatalogItem(string Name, string? LibraryName)
{
    public string Text => LibraryName is null
        ? Name + " · " + OpenVisionLanguageService.Tr("미지원")
        : Name + " · " + string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("장치 라이브러리의 {0}(으)로 추가"), LibraryName);
}

public sealed record DeviceExtensionCatalogCategory(string Name, IReadOnlyList<DeviceExtensionCatalogItem> Items);

/// <summary>
/// 역할: "확장 도감 · 미지원 장치" 창(시안 r43Catalog)의 읽기 전용 목록. 분류와 항목 이름은 시안 R41_CATEGORIES의 catalog를 따른다.
/// 시안 목록 중 이 프로그램의 장치 라이브러리에 이미 있는 장치(회전 인덱스 테이블 · 그리퍼 · 라인스캔 카메라 · 조명 · 광파이버 센서)는
/// "미지원" 대신 라이브러리 이름을 보인다. 추가 · 연결 기능은 없다.
/// </summary>
public static class DeviceExtensionCatalog
{
    private static readonly (string Category, (string Name, string? LibraryPreset)[] Items)[] Definitions =
    [
        ("이송·물류", [("인덱스 턴테이블", "table"), ("리프트·셔틀", null), ("매거진 로더/언로더", null)]),
        ("모션·액추에이터", [("XY 직교 갠트리", null), ("θ 정렬 스테이지", null), ("공압·전동 그리퍼", "gripper")]),
        ("비전·3D 촬상", [("2D 라인스캔 카메라", "cam-line"), ("바코드·QR·OCR 리더", null), ("스마트 비전 센서", null)]),
        ("광학·조명", [("텔레센트릭·FA 렌즈", null), ("LED 검사 조명", "light"), ("스트로브 컨트롤러", null)]),
        ("감지·계측", [("로터리 엔코더", null), ("레이저 변위 센서", null), ("광파이버 센서", "sens-fiber")]),
        ("제어·안전·I/O", [("비전 트리거 보드", null), ("PLC 인터페이스", null), ("안전 인터록", null)])
    ];

    public static IReadOnlyList<DeviceExtensionCatalogCategory> Categories() => Definitions
        .Select(category => new DeviceExtensionCatalogCategory(OpenVisionLanguageService.Tr(category.Category),
            category.Items.Select(item => new DeviceExtensionCatalogItem(OpenVisionLanguageService.Tr(item.Name),
                item.LibraryPreset is null ? null : OpenVisionLanguageService.T($"Layout.Library.Preset.{item.LibraryPreset}.Name"))).ToList()))
        .ToList();
}
