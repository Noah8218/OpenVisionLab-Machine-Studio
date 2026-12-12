using System.Windows;
using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.Extensibility;

/// <summary>
/// 모듈이 더하는 도킹 칸 하나. 셸은 작업 영역을 처음 열 때 그 영역에 놓일 칸을 모아 도킹 배치에 더한다(0-f).
/// Id는 배치 저장에 쓰는 고유 값(다른 모듈과 겹치지 않게 모듈 ID로 시작). TitleKey는 모듈 문구의 카탈로그 키.
/// DefaultPlacement는 "작업 영역.쪽"이다. 작업 영역: simulation · sequence · inspection · experiment · results, 쪽: left · right · bottom.
/// 모르는 작업 영역이나 쪽이면 셸은 그 칸을 만들지 않는다. CreateView는 UI 스레드에서 작업 영역마다 한 번 부른다.
/// </summary>
public interface IStudioPaneContribution
{
    string Id { get; }
    string TitleKey { get; }
    string DefaultPlacement { get; }
    FrameworkElement CreateView(IStudioHost host);
}

/// <summary>
/// 모듈이 더하는 메뉴 항목 · 단추 · 단축키 하나. PlacementId는 <see cref="StudioMenuPlacements"/>의 값이다.
/// 셸은 그 자리의 기여가 있을 때만 단추 · 메뉴 항목 · 단축키를 만든다(없으면 회색 단추도 두지 않는다).
/// 같은 자리에 여럿이면 먼저 올라온 모듈의 것을 쓴다. CreateCommand는 UI 스레드에서 자리마다 한 번 부른다.
/// 모르는 자리 ID면 셸은 그 기여를 쓰지 않는다.
/// </summary>
public interface IStudioMenuContribution
{
    string PlacementId { get; }

    /// <summary>메뉴 글의 카탈로그 키. 셸이 자리마다 고정 글을 쓰는 곳(도움말 메뉴 등)에서는 쓰지 않는다.</summary>
    string TitleKey { get; }

    ICommand CreateCommand(IStudioHost host);
}

/// <summary>셸이 읽는 메뉴 자리 ID.</summary>
public static class StudioMenuPlacements
{
    /// <summary>도움말 창 열기: 제목 줄 단추와 상태 줄 [?] 메뉴의 [도움말 · 용어집].</summary>
    public const string Help = "shell.help";

    /// <summary>도움말 창의 용어집 탭으로 바로 열기: 입력란 밖에서 [?](Shift+/) 키.</summary>
    public const string HelpGlossary = "shell.help.glossary";
}

/// <summary>설정 창에 더하는 구획 하나. 계약만 있고 셸은 아직 읽지 않는다(첫 사용 모듈과 함께 연결).</summary>
public interface IStudioSettingsContribution
{
    string TitleKey { get; }
    FrameworkElement CreateView();
}

/// <summary>
/// 모듈 문구 표(TSV: Key · Korean · English 머리 줄 포함). 앱이 시작 때 언어 서비스에 더한다.
/// 코어 카탈로그와 키가 겹치면 코어 문구를 쓴다. 코어 카탈로그에는 모듈 문구를 넣지 않는다.
/// 코드 없는 모듈은 module.json의 localization으로 같은 일을 한다.
/// </summary>
public interface IModuleLocalization
{
    string CatalogTsv { get; }
}
