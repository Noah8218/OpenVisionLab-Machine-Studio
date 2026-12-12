using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>레이어 창의 한 줄: 장치 종류 키(MachineLayoutViewModel.SceneLayerKey), 표시 이름, 보조 설명, 장면 표시 여부.</summary>
public sealed class SceneLayerOption(string key, string name, string? description, bool isVisible) : ViewModelBase
{
    private bool _isVisible = isVisible;

    public string Key { get; } = key;
    public string Name { get; } = name;
    public string? Description { get; } = description;
    public bool HasDescription => !string.IsNullOrEmpty(Description);

    public bool IsVisible
    {
        get => _isVisible;
        set => SetProperty(ref _isVisible, value);
    }
}

/// <summary>
/// 역할: "레이어 · 시뮬레이션 장면 표시" 창(시안 r43Layers). 장치 종류별 표시 칸과 [현재 범위만 격리]를 열 때의 값으로 채우고,
/// [표시 적용]을 누를 때만 MachineLayoutViewModel.ApplySceneLayers로 넘긴다. 장치 · 레시피 · 실행은 바꾸지 않는다.
/// 줄 순서와 이름은 시안 PART_ORDER(런타임 확장 포함)를 따른다.
/// </summary>
public sealed class SceneLayerDialogViewModel
{
    private static readonly (string Key, string Name, string? Description)[] Definitions =
    [
        ("conveyor", "컨베이어", null),
        ("feeder", "투입 위치", null),
        ("exit", "배출 위치", null),
        ("sensor", "센서", null),
        ("axis", "리니어 축", null),
        ("cylinder", "실린더", null),
        ("camera2d", "2D 카메라", null),
        ("camera3d", "3D 프로파일 센서", null),
        ("io", "디지털 I/O", null),
        ("indexTable", "회전 인덱스 테이블", null),
        ("ioBlock", "I/O 점 블록", "입출력 신호 점(조명 · 트리거 · 타워램프 등)을 묶은 장치"),
        ("robot", "픽 앤 플레이스 로봇", null)
    ];

    private readonly MachineLayoutViewModel _layout;

    public SceneLayerDialogViewModel(MachineLayoutViewModel layout)
    {
        _layout = layout;
        var hidden = layout.HiddenSceneLayers;
        Layers = Definitions.Select(item => new SceneLayerOption(item.Key, OpenVisionLanguageService.Tr(item.Name),
            item.Description is null ? null : OpenVisionLanguageService.Tr(item.Description), !hidden.Contains(item.Key))).ToList();
        IsIsolated = layout.IsSceneIsolated;
        ApplyCommand = new RelayCommand(_ =>
        {
            Apply();
            CloseRequested?.Invoke();
        });
    }

    public IReadOnlyList<SceneLayerOption> Layers { get; }
    public ICommand ApplyCommand { get; }
    internal event Action? CloseRequested;

    public bool IsIsolated { get; set; }

    public void Apply() => _layout.ApplySceneLayers(Layers.Where(layer => !layer.IsVisible).Select(layer => layer.Key), IsIsolated);
}
