using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Sequence.Runtime;

namespace OpenVisionLab.MachineStudio.Extensibility;

// 1-d 예제 고르기 화면 계약. 셸은 예제 폴더 찾기와 복사본 열기만 맡고, 카드 · 거르기 · 일괄 검증 화면은 모듈이 맡는다.

/// <summary>예제를 그림 카드로 고르는 화면. 없으면 셸은 시작 화면 카드와 [파일] 메뉴 항목을 만들지 않는다. 여럿이면 먼저 올라온 것을 쓴다.</summary>
public interface IStudioRecipeGalleryContribution
{
    /// <summary>셸마다 한 번 부른다. 이때 화면 요소를 만들지 않는다(UI 스레드가 아닐 수 있다).</summary>
    IStudioRecipeGallery Create(IStudioHost host, IStudioExampleContext examples);
}

/// <summary>셸이 여닫는 예제 고르기 화면. 모든 속성 변경은 PropertyChanged로 알린다. 셸이 닫힐 때 Dispose한다.</summary>
public interface IStudioRecipeGallery : INotifyPropertyChanged, IDisposable
{
    /// <summary>화면이 셸을 덮고 있으면 참. 셸은 이 동안 다른 단축키를 막는다.</summary>
    bool IsOpen { get; }

    /// <summary>예제를 여는 중이거나 검증 중이면 참. 이 동안에는 닫지 못한다.</summary>
    bool IsBusy { get; }

    int ExampleCount { get; }

    /// <summary>[파일] 메뉴 항목의 글.</summary>
    string MenuHeader { get; }

    /// <summary>[예제·템플릿 열기] 메뉴 항목 오른쪽에 보이는 예제 수 글.</summary>
    string MenuSummary { get; }

    /// <summary>처음 쓰는 사용자에게 권하는 예제가 있으면 참.</summary>
    bool HasStarterExample { get; }

    ICommand OpenCommand { get; }

    ICommand CloseCommand { get; }

    /// <summary>셸 전체를 덮는 화면. UI 스레드에서 셸 창마다 한 번 부른다. IsOpen이 거짓이면 스스로 숨는다.</summary>
    FrameworkElement CreateView();

    /// <summary>시작 화면 카드에 넣을 작은 예제 그림. 예제가 적으면 count보다 적게 돌려준다.</summary>
    IReadOnlyList<UIElement> CreatePreviews(int count);

    void RefreshLocalization();
}

/// <summary>예제를 검증한 앱 빌드. 호환성 보고서에 적는다.</summary>
public sealed record StudioBuildInfo(string Identity, string CompactIdentity, string SourceCommit, string SourceState, bool IsExactCommit);

/// <summary>예제 고르기 화면이 셸에서 쓰는 것.</summary>
public interface IStudioExampleContext
{
    /// <summary>예제 파일이 있는 폴더: 앱에 든 예제 폴더, 그 뒤에 예제 팩 폴더. 없는 폴더도 들어 있을 수 있다.</summary>
    IReadOnlyList<string> Folders { get; }

    /// <summary>카드 제목에 예제 목록이 정한 파일 이름이 있으면 그 이름, 없으면 null.</summary>
    string? FileForCard(string cardTitle);

    /// <summary>
    /// 예제의 복사본을 만들어 연다. destinationPath가 null이면 저장할 곳을 묻는다. 원본은 바꾸지 않는다.
    /// 사용자가 취소했거나 저장하지 않은 변경 때문에 멈추면 거짓, 파일을 만들지 못하면 예외가 난다.
    /// fromCard는 사용자가 예제 카드를 눌렀을 때 참이다(따라 하기의 첫 과제를 판정한다).
    /// </summary>
    Task<bool> OpenCopyAsync(string sourcePath, string displayName, string? destinationPath, bool fromCard);

    StudioBuildInfo Build { get; }

    /// <summary>레시피 하나를 끝까지 시험 실행할 때 허용하는 시뮬레이션 시간.</summary>
    TimeSpan ValidationTimeBudget { get; }

    /// <summary>시퀀스 편집기와 같은 스텝 글("#26 스텝 이름").</summary>
    string StepName(MachineProjectDocument project, string sequenceId, string stepId);

    string SequenceName(MachineProjectDocument project, string sequenceId);

    /// <summary>실행이 멈춘 원인을 화면 알람과 같은 글로 만든다.</summary>
    string AlarmMessage(MachineProjectDocument project, SequenceExecutionError error);

    /// <summary>레시피 파일 옆에 둔 높이 기준 파일을 읽는 함수(상대 경로, 길이). 폴더 밖을 가리키거나 길이가 다르면 IOException이 난다.</summary>
    Func<string, int, byte[]> HeightAssetReader(string projectPath);

    /// <summary>따라 하기가 예제를 고르는 과제이면 참. 바뀌면 GuideChanged가 난다.</summary>
    bool IsGuideChoosingExample { get; }

    event EventHandler? GuideChanged;

    /// <summary>예제 고르기 화면 안에 놓는 따라 하기 안내. 없으면 null. UI 스레드에서 부른다.</summary>
    FrameworkElement? CreateGuidePanel();
}
