using System.Globalization;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// spec5:347-363 위치만 고르는 [스텝 삽입] 대화상자. 목록 · 기본 선택 · 삽입은 StepInsertPositionList가 계산하고 이 클래스는 고른 줄을 넘기기만 한다.
/// 넣은 뒤 첫 새 스텝을 현재 스텝으로 고른다. 실패하면 아무것도 넣지 않고 사유를 창 안에 둔다.
/// </summary>
public sealed class StepInsertPositionViewModel : ViewModelBase
{
    private readonly SequenceEditorViewModel _editor;
    private readonly MachineProjectDocument _project;
    private readonly LayoutComponentDefinition _part;
    private StepInsertPosition? _selectedPosition;
    private string _errorText = string.Empty;

    /// <param name="selectedStepId">창을 열 때 그 장치 유닛에서 고른 스텝 id(없으면 null). A2-5 기본 선택에 쓴다.</param>
    public StepInsertPositionViewModel(SequenceEditorViewModel editor, MachineProjectDocument project, LayoutComponentDefinition part, string? selectedStepId)
    {
        _editor = editor;
        _project = project;
        _part = part;
        var steps = editor.SelectedSequence?.Steps ?? [];
        Positions = StepInsertPositionList.Build(steps, editor.SelectedSequence?.Id, OpenVisionLab.Machine.Recipes.RecipeCopyService.ExampleSourceId(project));
        _selectedPosition = StepInsertPositionList.DefaultPosition(Positions, steps, selectedStepId);
        InsertCommand = new RelayCommand(_ => Insert(), _ => _selectedPosition is not null);
    }

    // 팝업 QA P2-04: 제목에는 장치 이름만 보인다(장치 ID는 내부 키라 쓰지 않는다). 낱말은 다른 곳과 같은 "넣기"다.
    public string Title => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("StepInsertPos.Title", "스텝 넣기 · {0}", "Add steps · {0}"),
        string.IsNullOrWhiteSpace(_part.Name) ? OpenVisionLanguageService.Tr("장치") : ScreenNames.ExampleLabel(_project, "Part", _part.Id, _part.Name));
    public string PositionHeading => OpenVisionLanguageService.T("StepInsertPos.Heading", "넣을 자리", "Where to add");
    public string CancelText => OpenVisionLanguageService.Tr("취소");
    public string InsertText => OpenVisionLanguageService.T("StepInsertPos.Insert", "넣기", "Add");
    public IReadOnlyList<StepInsertPosition> Positions { get; }
    public ICommand InsertCommand { get; }
    public bool Succeeded { get; private set; }
    public event EventHandler? Inserted;

    public StepInsertPosition? SelectedPosition
    {
        get => _selectedPosition;
        set { if (SetProperty(ref _selectedPosition, value)) ErrorText = string.Empty; }
    }

    public string ErrorText
    {
        get => _errorText;
        private set { if (SetProperty(ref _errorText, value)) OnPropertyChanged(nameof(HasError)); }
    }

    public bool HasError => _errorText.Length > 0;

    private void Insert()
    {
        if (_selectedPosition is not { } position) return;
        var firstId = StepInsertPositionList.Insert(_editor, _project, _part, position);
        if (firstId is null)
        {
            // 편집기가 사유를 남기지 않고 거절하는 경우(편집 잠금 · 만들 스텝 없음)에는 이 창이 안내한다.
            Succeeded = false;
            ErrorText = !_editor.IsEditable
                ? OpenVisionLanguageService.T("Shell.EditLockedToast")
                : _editor.StructuralEditStatus is { Length: > 0 } status && !status.StartsWith(OpenVisionLanguageService.T("Seq.StepAddedLinked"), StringComparison.Ordinal)
                    ? status
                    : OpenVisionLanguageService.T("StepInsertPos.NoSteps", "이 장치로 넣을 기본 스텝이 없습니다.", "이 장치로 넣을 기본 스텝이 없습니다.");
            return;
        }
        // 앵커 뒤 삽입은 마지막 새 스텝이 선택되므로(InsertStepsAt) 첫 새 스텝으로 다시 고른다. 편집 이력에는 들어가지 않는다.
        if (_editor.Steps.FirstOrDefault(step => step.Id == firstId) is { } first && !ReferenceEquals(_editor.SelectedStep, first)) _editor.SelectedStep = first;
        Succeeded = true;
        Inserted?.Invoke(this, EventArgs.Empty);
    }
}
