using System.ComponentModel;
using System.Globalization;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.MachineStudio.Theme;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>레인 한 칸. Steps는 스텝 한 줄 표기("N. 이름 · 동작"), EndText는 그 경로가 끝난 이유(없으면 빈 문자열)다.</summary>
public sealed record SequenceLaneColumnItem(string Title, IReadOnlyList<string> Steps, string EndText, IReadOnlyList<SequenceLaneStepItem>? StepItems = null)
{
    public bool HasEnd => EndText.Length > 0;
}

/// <summary>
/// 카드에서 나가는 연결선 한 개(시안 r48Edges). Kind는 next(다음 스텝) · ok · ng(분기) · failure(판정 대기의 실패 경로) · alarm(ErrorStepId)이고,
/// TargetId는 도착 스텝 Id, "END"(끝 표식 · 더 이어지는 스텝 없음), "MISSING"(목록에 없는 알람 대상)이다.
/// 루프(반복) 간선은 모델에 해당 필드가 없어 만들지 않는다.
/// </summary>
public sealed record SequenceLaneEdge(string Kind, string TargetId)
{
    /// <summary>선이 나가는 출력 포트: 분기 OK/NG는 각자의 점, 나머지는 카드 오른쪽 점(out). 알람은 그리는 쪽이 카드 사각형에서 시작점을 따로 계산한다.</summary>
    public string Port => Kind is "ok" or "ng" ? Kind : "out";

    public bool ToEnd => TargetId == End;

    public bool IsMissing => TargetId == Missing;

    public const string End = "END";

    public const string Missing = "MISSING";
}

/// <summary>레인 안 스텝 한 줄. Line은 Steps와 같은 문구, CanEdit는 이동 스텝(MoveAxis)만 true라 ✎ 단추가 보인다. Progress · IsRunning · IsBudget은 진행 채움(시안 #41)용이고 값 동등성에 끼지 않는다.</summary>
public sealed record SequenceLaneStepItem(string Line, string StepId, bool CanEdit) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    // 단계 구획 보드의 카드 값(시안 r48-node). 값 동등성에 끼지 않는다.
    /// <summary>시퀀스 안 1부터 매긴 번호.</summary>
    public int Number { get; init; }
    public string NumberText => Number.ToString("00", CultureInfo.InvariantCulture);
    public string Name { get; init; } = string.Empty;
    /// <summary>카드 왼쪽 띠색 종류: move · vision · wait · branch.</summary>
    public string Kind { get; init; } = "move";
    public bool IsBranch => Kind == "branch";
    public string KindGlyph => Kind switch { "vision" => "◎", "wait" => "◷", "branch" => "⑃", _ => "→" };
    /// <summary>값 알약 글자(편집 항목의 파라미터 문구, 없으면 동작 문구).</summary>
    public string PillText { get; init; } = string.Empty;
    /// <summary>비숫자 값 알약(Border)을 보일지. 숫자 값(CanEdit)은 ✎ 단추가 대신한다.</summary>
    public bool ShowPlainPill => !CanEdit && PillText.Length > 0;
    /// <summary>이 카드에서 나가는 연결선(다음 · 분기 OK/NG · 실패 경로). 도착 카드가 보드에 없는 선은 만들지 않는다.</summary>
    public IReadOnlyList<SequenceLaneEdge> Edges { get; init; } = [];

    private double _progress;
    private bool _isRunning, _isBudget, _isSelected;

    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    /// <summary>진행 채움 비율(0~1). 시간 예산이 있는 실행 스텝만 0보다 크다.</summary>
    public double Progress { get => _progress; set => Set(ref _progress, value); }
    /// <summary>이 스텝이 지금 실행 중이면 true(실행 윤곽을 그린다).</summary>
    public bool IsRunning { get => _isRunning; set => Set(ref _isRunning, value); }
    /// <summary>진행 원천이 시간 예산이면 true(채움 색이 진행 종류와 다르다).</summary>
    public bool IsBudget { get => _isBudget; set => Set(ref _isBudget, value); }

    // 이벤트 필드가 값 동등성에 끼지 않도록 (Line, StepId, CanEdit)만 비교한다.
    public bool Equals(SequenceLaneStepItem? other) => other is not null
        && (Line, StepId, CanEdit) == (other.Line, other.StepId, other.CanEdit);

    public override int GetHashCode() => HashCode.Combine(Line, StepId, CanEdit);

    private void Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>✎ 단추의 접근성 이름: 어느 스텝의 값을 고치는지 알 수 있게 스텝 줄을 붙인다.</summary>
    public string EditName => OpenVisionLanguageService.T("R5G9b.EditTip") + " · " + Line;
}

public enum SequenceStageRole { Pre, Move, Branch, Ok, Ng, Tail, Other, Warning }

/// <summary>
/// 단계 구획 한 개(시안 r44-stage). Columns는 열 우선으로 미리 채운 카드 열(열마다 카드 1~2개), EndText는 이 단계 뒤에 붙는 경로 끝 이유(없으면 빈 문자열)다.
/// 열림(IsOpen, 시안 r47Expanded)은 실행 중 스텝이 있으면 강제로 true, 아니면 사용자 값(UserOpen, 없으면 null)이 자동 규칙(AutoOpen)보다 앞선다. UserOpen · AutoOpen은 값 동등성에 끼지 않는다.
/// </summary>
public sealed record SequenceDockStageItem(SequenceStageRole Role, string Title, string CountText, IReadOnlyList<IReadOnlyList<SequenceLaneStepItem>> Columns, string EndText) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private bool? _userOpen;
    private bool _shownOpen = true;

    public bool HasEnd => EndText.Length > 0;

    /// <summary>스텝이 없는 단계(분기 뒤 끝 문구만 남긴 OK/NG)는 접을 것이 없다.</summary>
    public bool HasSteps => Columns.Count > 0;

    /// <summary>사용자가 명시적으로 폈으면 true, 접었으면 false, 건드리지 않았으면 null.</summary>
    public bool? UserOpen
    {
        get => _userOpen;
        set { _userOpen = value; RefreshOpen(); }
    }

    /// <summary>자동 규칙(스텝 30개 초과 시 선택 스텝이 든 단계만 열림)의 결과. 호출한 쪽이 RefreshOpen으로 반영한다.</summary>
    public bool AutoOpen { get; set; } = true;

    public bool IsOpen => !HasSteps || Columns.SelectMany(column => column).Any(step => step.IsRunning) || (_userOpen ?? AutoOpen);

    public string ToggleName => OpenVisionLanguageService.Tr(IsOpen ? "단계 접기" : "단계 펴기");

    /// <summary>접힌 단계의 capsule 문구: "NN–MM · 첫 스텝 이름".</summary>
    public string CapsuleText
    {
        get
        {
            var steps = Columns.SelectMany(column => column).ToList();
            return steps.Count == 0 ? string.Empty : $"{steps[0].NumberText}–{steps[^1].NumberText} · {steps[0].Name}";
        }
    }

    /// <summary>실행 중 스텝이 바뀐 뒤 열림 상태를 다시 계산한다(값이 바뀐 때만 알린다).</summary>
    public void RefreshOpen()
    {
        var open = IsOpen;
        if (open == _shownOpen) return;
        _shownOpen = open;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsOpen)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ToggleName)));
    }

    // 이벤트 필드 · 열림 상태가 값 동등성에 끼지 않도록 생성자 값만 비교한다.
    public bool Equals(SequenceDockStageItem? other) => other is not null
        && (Role, Title, CountText, EndText) == (other.Role, other.Title, other.CountText, other.EndText)
        && ReferenceEquals(Columns, other.Columns);

    public override int GetHashCode() => HashCode.Combine(Role, Title, CountText, EndText);

    public string Glyph => Role switch
    {
        SequenceStageRole.Branch => "⑃",
        SequenceStageRole.Ok => "✓",
        SequenceStageRole.Ng => "!",
        SequenceStageRole.Tail => "↳",
        SequenceStageRole.Other => "?",
        SequenceStageRole.Warning => "△",
        _ => "↪"
    };
}

/// <summary>
/// 역할: 하단 도크 "시퀀스" 탭의 레인 뷰/런타임 타임라인 전환 상태와, 현재 시퀀스의 레인 표시 모델을 가진다(시안 R44.dockView).
/// 흐름: MainViewModel이 선택 시퀀스 · 정의 변경 · 언어 변경 때 Refresh를 부른다 → SequenceLaneModelBuilder.Build → 레인 칸 목록(Lanes)과 경고(Warnings)로 나눈다. ToggleCommand가 IsLaneView를 뒤집는다.
/// 상태: IsLaneView 기본값은 true(lanes). Model · Lanes · Warnings는 Refresh 때마다 새로 만든다. 저장 데이터가 아니다.
/// 연관 클래스: SequenceLaneModelBuilder, SequenceLaneBoardView(DataContext), EventJournalView(탭 안 전환 단추).
/// </summary>
public sealed class DockSequenceLaneViewModel : ViewModelBase
{
    private bool _isLaneView = true;
    private SequenceDefinition? _sequence;
    private SequenceLaneModel? _model;
    private IReadOnlyList<SequenceLaneColumnItem> _lanes = [];

    public DockSequenceLaneViewModel()
    {
        ToggleCommand = new RelayCommand(_ => IsLaneView = !IsLaneView);
        EditStepCommand = new RelayCommand(stepId => { if (stepId is string id) QuickEdit?.Open(id); });
        ToggleStageCommand = new RelayCommand(stage => { if (stage is SequenceDockStageItem item) ToggleStage(item); });
    }

    public RelayCommand ToggleCommand { get; }

    /// <summary>단계 헤더 · chevron의 접기/펴기. 매개변수는 단계 항목이다.</summary>
    public RelayCommand ToggleStageCommand { get; }

    // 사용자가 명시적으로 접거나 편 단계(true=열림). Refresh가 단계 항목을 새로 만들어도 (역할, 제목)으로 되살린다. 제목은 언어가 바뀌면 달라져 그때는 사용자 값이 풀린다.
    private readonly Dictionary<(SequenceStageRole Role, string Title), bool> _userStageOpen = [];

    private void ToggleStage(SequenceDockStageItem stage)
    {
        if (!stage.HasSteps) return;
        var open = !stage.IsOpen;
        stage.UserOpen = open;
        _userStageOpen[(stage.Role, stage.Title)] = open;
    }

    private string? _selectedStepId;

    /// <summary>선택된 스텝 Id(없으면 null). 스텝이 30개를 넘는 시퀀스는 이 스텝이 든 단계만 자동으로 열린다. 연결은 바깥(MainViewModel)이 한다.</summary>
    public string? SelectedStepId
    {
        get => _selectedStepId;
        set { if (SetProperty(ref _selectedStepId, value)) ApplyAutoOpen(); }
    }

    // 시안 r47Expanded의 자동 단계 모드(항상 켬): 정의 스텝 수(Complete/None 포함) > 30이면 선택 스텝이 든 단계만 연다. 선택이 없거나 현재 시퀀스에 없는 스텝이면(시퀀스를 바꾼 직후) 전부 연다.
    private void ApplyAutoOpen()
    {
        foreach (var item in Lanes.SelectMany(lane => lane.StepItems ?? [])) item.IsSelected = item.StepId == _selectedStepId;
        bool Holds(SequenceDockStageItem stage) => stage.Columns.SelectMany(column => column).Any(step => step.StepId == _selectedStepId);
        var crowded = (_sequence?.Steps.Count ?? 0) > 30 && _selectedStepId is not null && AllStages.Any(Holds);
        foreach (var stage in AllStages)
        {
            stage.AutoOpen = !crowded || Holds(stage);
            stage.RefreshOpen();
        }
    }

    private IEnumerable<SequenceDockStageItem> AllStages => PreStages.Concat(ForkStages).Concat(OkStages).Concat(NgStages).Concat(OtherStages);

    /// <summary>✎ 단추. 매개변수는 스텝 Id이고, 팝업 뷰 모델(QuickEdit)이 연결되기 전에는 아무 일도 하지 않는다.</summary>
    public RelayCommand EditStepCommand { get; }

    public string EditStepTip => OpenVisionLanguageService.T("R5G9b.EditTip");

    private StepQuickEditViewModel? _quickEdit;

    public StepQuickEditViewModel? QuickEdit
    {
        get => _quickEdit;
        set => SetProperty(ref _quickEdit, value);
    }

    public bool IsLaneView
    {
        get => _isLaneView;
        private set
        {
            if (!SetProperty(ref _isLaneView, value)) return;
            OnPropertyChanged(nameof(ButtonText));
            OnPropertyChanged(nameof(IsTwoRowView));
            OnPropertyChanged(nameof(ButtonToolTip));
        }
    }

    // 시안: 2줄 보기 탭은 레인 뷰(기본)가 아닐 때만 선택된 모양이다.
    public bool IsTwoRowView => !IsLaneView;

    // 시안: 지금 lanes면 "2줄 보기"(grid로), 지금 grid면 "레인 뷰"(lanes로).
    public string ButtonText => OpenVisionLanguageService.Tr(IsLaneView ? "2줄 보기" : "레인 뷰");

    public string ButtonToolTip => OpenVisionLanguageService.T(IsLaneView ? "R44.TwoRowViewTip" : "R44.LaneViewTip");

    public SequenceLaneModel? Model { get => _model; private set => SetProperty(ref _model, value); }

    public IReadOnlyList<SequenceLaneColumnItem> Lanes { get => _lanes; private set => SetProperty(ref _lanes, value); }

    private IReadOnlyList<SequenceLaneStepItem[]> _twoRowColumns = [];

    public IReadOnlyList<SequenceLaneStepItem[]> TwoRowColumns
    {
        get => _twoRowColumns;
        private set => SetProperty(ref _twoRowColumns, value);
    }

    // 단계 구획 보드(시안 r47StageModel): 앞 경로(투입·준비 / 이동·촬영) · 분기 · OK · NG · 합류 뒤와 기타. 카드는 Lanes의 StepItems와 같은 객체라 진행 갱신이 그대로 반영된다.
    private IReadOnlyList<SequenceDockStageItem> _preStages = [], _forkStages = [], _okStages = [], _ngStages = [], _otherStages = [];
    private int _stepCount;

    public IReadOnlyList<SequenceDockStageItem> PreStages { get => _preStages; private set => SetProperty(ref _preStages, value); }
    public IReadOnlyList<SequenceDockStageItem> ForkStages { get => _forkStages; private set { if (SetProperty(ref _forkStages, value)) OnPropertyChanged(nameof(HasFork)); } }
    public IReadOnlyList<SequenceDockStageItem> OkStages { get => _okStages; private set => SetProperty(ref _okStages, value); }
    public IReadOnlyList<SequenceDockStageItem> NgStages { get => _ngStages; private set => SetProperty(ref _ngStages, value); }
    /// <summary>합류 뒤(Tail)와 시작에서 이어지지 않은 스텝(Other) 단계.</summary>
    public IReadOnlyList<SequenceDockStageItem> OtherStages { get => _otherStages; private set => SetProperty(ref _otherStages, value); }

    public bool HasFork => ForkStages.Count > 0;

    /// <summary>탭 배지 개수(시안 26): 시퀀스 스텝 중 끝 표식(Complete/None)이 아닌 것의 수.</summary>
    public int StepCount { get => _stepCount; private set => SetProperty(ref _stepCount, value); }

    // 시퀀스가 없거나 스텝이 하나도 없으면 안내 문구만 보인다.
    public bool IsEmpty => _sequence is null || _sequence.Steps.Count == 0;

    public string EmptyText => OpenVisionLanguageService.T("R44.EmptySteps");

    // 시안 r47LaneHtml .r47-warning · act r47LaneReasons: 중첩 분기 · 대체 연결 · 끊긴 연결처럼 레인으로 다 그리지 못한 이유. 있으면 보드 위에 한 줄과 [이유 n개 보기]를 보인다.
    public IReadOnlyList<string> Warnings => Model?.Warnings ?? [];

    public bool HasWarnings => Warnings.Count > 0;

    public string WarningReasonsText => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("이유 {0}개 보기"), Warnings.Count);

    public string WarningReasonsTip => string.Join(" · ", Warnings);

    /// <summary>현재 시퀀스로 레인 표시 모델을 다시 만든다. 언어가 바뀌었을 때도 같은 시퀀스로 다시 부른다.</summary>
    public void Refresh(SequenceDefinition? sequence, IReadOnlyList<SequenceStepEditorItem>? editorSteps = null)
    {
        _sequence = sequence;
        var model = sequence is null || sequence.Steps.Count == 0 ? null : SequenceLaneModelBuilder.Build(sequence);
        Model = model;
        // 같은 스텝은 레인 목록과 카드가 한 객체를 공유한다(진행 갱신을 한 번만 하면 둘 다 반영).
        var cards = new Dictionary<string, SequenceLaneStepItem>();
        SequenceLaneStepItem Card(SequenceStepDefinition step) =>
            cards.TryGetValue(step.Id, out var card) ? card : cards[step.Id] = MakeItem(sequence!, step, editorSteps);
        Lanes = sequence is null || model is null ? [] : BuildLanes(sequence, model, Card);
        BuildStageBoard(model, Card);
        TwoRowColumns = sequence is null ? [] : sequence.Steps
            .Where(step => step.Action is not (SequenceStepAction.Complete or SequenceStepAction.None))
            .Select(Card).Chunk(2).ToArray();
        StepCount = sequence?.Steps.Count(step => step.Action is not (SequenceStepAction.Complete or SequenceStepAction.None)) ?? 0;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(Warnings));
        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(WarningReasonsText));
        OnPropertyChanged(nameof(WarningReasonsTip));
        OnPropertyChanged(nameof(ButtonText));
        OnPropertyChanged(nameof(ButtonToolTip));
        OnPropertyChanged(nameof(EditStepTip));
    }

    /// <summary>
    /// 관찰 행으로 스텝 줄의 진행 채움을 갱신한다. 현재 시퀀스의 스텝을 실행 중인 첫 행을 찾아 IsRunning을 켜고, 시간 예산(한도 &gt; 0)이 있으면 경과/한도를 Progress로 둔다.
    /// 한도 없는 실행 스텝은 채움 없이 실행 윤곽만 보인다(진행 원천 없음). Refresh가 줄을 새로 만들면 다음 호출 때까지 0이다.
    /// </summary>
    public void UpdateProgress(IReadOnlyList<SimulationSequenceObservation> rows)
    {
        foreach (var item in Lanes.SelectMany(lane => lane.StepItems ?? []))
        {
            var row = _sequence is null ? null
                : rows.FirstOrDefault(r => r.SequenceId == _sequence.Id && r.StepId == item.StepId && r.IsRunning);
            bool budget = row is { BudgetLimitSeconds: > 0 };
            item.IsRunning = row is not null;
            item.IsBudget = budget;
            item.Progress = budget ? OvlProgressFill.Clamp(row!.BudgetElapsedSeconds / row.BudgetLimitSeconds) : 0;
        }

        foreach (var stage in AllStages) stage.RefreshOpen(); // 실행 중 스텝이 있는 접힌 단계는 강제로 열린다.
    }

    // 순서는 시안 r44LaneModel과 같다: 앞 경로 · 분기 · OK · NG · 꼬리 · 기타. 스텝이 없는 레인은 건너뛴다(분기가 있을 때의 OK/NG만 끝 문구를 보여 주려고 남긴다).
    private static IReadOnlyList<SequenceLaneColumnItem> BuildLanes(SequenceDefinition sequence, SequenceLaneModel model, Func<SequenceStepDefinition, SequenceLaneStepItem> card)
    {
        var lanes = new List<SequenceLaneColumnItem>();
        var hasBranch = model.Branch is not null;

        void Add(string titleKey, IReadOnlyList<SequenceStepDefinition> steps, string endText, bool keepWhenEmpty = false)
        {
            if (steps.Count == 0 && !(keepWhenEmpty && endText.Length > 0)) return;
            lanes.Add(new SequenceLaneColumnItem(
                OpenVisionLanguageService.T(titleKey),
                steps.Select(step => StepLine(sequence, step)).ToList(),
                endText,
                steps.Select(card).ToList()));
        }

        // 분기가 있으면 Pre의 EndText는 "중첩 분기" 안내라 앞 경로 칸에는 쓰지 않는다(분기 칸이 그 자리를 보여 준다).
        Add("R44.LanePre", model.Pre, hasBranch ? string.Empty : model.PreEnd);
        if (model.Branch is { } branch)
        {
            Add("R44.LaneBranch", [branch], string.Empty);
        }

        bool analog = model.Branch?.Action == SequenceStepAction.BranchAnalogRange;
        Add(analog ? "Sequence.AnalogInRange" : "SequenceGeneration.Summary.WarnOk", model.Ok, model.OkEnd, hasBranch);
        Add(analog ? "Sequence.AnalogOutsideRange" : "SequenceGeneration.Summary.WarnNg", model.Ng, model.NgEnd, hasBranch);
        Add("SequenceGeneration.Summary.WarnJoin", model.Tail, model.TailEnd);
        Add("R44.LaneOther", model.Other, string.Empty);
        return lanes;
    }

    // "N. 이름 · 동작". 동작 문구는 SequenceStepEditorItem.StepListActionText와 같은 키 규칙이다(출력 ON/OFF 구분과 파라미터는 한 줄에 넣지 않는다).
    private static string StepLine(SequenceDefinition sequence, SequenceStepDefinition step) =>
        string.Format(CultureInfo.CurrentCulture, "{0} · {1}", SequenceLaneModelBuilder.StepLabel(sequence, step.Id), ActionText(step));

    private static string ActionText(SequenceStepDefinition step)
    {
        var action = step.Action;
        var actionKey = action is SequenceStepAction.MoveAxis or SequenceStepAction.TriggerCamera or SequenceStepAction.BranchInspection
            ? $"Seq.Kind.{action}"
            : $"Sequence.Action.{action}";
        return OpenVisionLanguageService.T(actionKey, action.ToString(), action.ToString());
    }

    // 시안 31·35 카드 둘째 줄: "대상 이름 · 태그 · 동작 · 값"(축 이동은 동작 생략). 대상이 없는 스텝(분기·대기·완료)은 기존 문구(파라미터, 없으면 동작)를 쓴다.
    private static string PillOf(SequenceStepEditorItem editor)
    {
        var value = !string.IsNullOrEmpty(editor.StepListParameterText) ? editor.StepListParameterText : editor.StepListActionText;
        if (editor.Action is SequenceStepAction.FeedUnitWorkpiece or SequenceStepAction.Wait ||
            editor.Action == SequenceStepAction.WaitAxisDone && editor.StepListParameterText == editor.Parameter)
            value = string.Format(CultureInfo.InvariantCulture, OpenVisionLanguageService.T("R24.StepTimeout"),
                SequenceEditorViewModel.FormatStepTimeout(editor.TimeoutMs));
        if (editor.TargetDisplayName == "—" || string.IsNullOrEmpty(editor.TargetIdentityText)) return value;
        var parts = new List<string> { editor.StepListTargetText }; // 시안 v26 R04: 내부 ID(TargetIdentityText) 대신 이름 · 화면 태그
        if (editor.Action != SequenceStepAction.MoveAxis && value != editor.StepListActionText) parts.Add(editor.StepListActionText);
        parts.Add(value);
        return string.Join(" · ", parts);
    }

    // 카드 값 알약: 편집 항목(같은 Id)의 파라미터 문구가 있으면 그것, 없으면 편집 항목의 동작 문구, 편집 항목이 없으면 스텝 동작 문구.
    private static SequenceLaneStepItem MakeItem(SequenceDefinition sequence, SequenceStepDefinition step, IReadOnlyList<SequenceStepEditorItem>? editorSteps)
    {
        var editor = editorSteps?.FirstOrDefault(item => item.Id == step.Id);
        var pill = editor is null ? ActionText(step) : PillOf(editor);
        return new SequenceLaneStepItem(StepLine(sequence, step), step.Id, StepQuickEditViewModel.SupportsAction(step.Action))
        {
            Number = sequence.Steps.IndexOf(step) + 1,
            Name = step.Name,
            Kind = KindOf(step.Action),
            PillText = pill,
            Edges = EdgesOf(sequence, step)
        };
    }

    // 간선(시안 r48Edges): 분기는 OK=다음 연결 · NG=failureStepId, 그 밖은 다음 연결 하나이고 판정 대기는 다음과 다른 실패 연결이 있으면 한 개 더. 빈 다음 연결은 목록상 다음 스텝(없으면 끝).
    // 도착이 끝 표식(Complete/None)이면 "END"이고, 목록에 없는 Id나 빈 연결은 선을 만들지 않는다. 단 알람(ErrorStepId)은 비어 있지 않으면 항상 간선 1개이고, 목록에 없는 Id는 "MISSING"이다.
    // 같은 (종류, 도착)은 한 번만 만든다.
    private static IReadOnlyList<SequenceLaneEdge> EdgesOf(SequenceDefinition sequence, SequenceStepDefinition step)
    {
        var index = sequence.Steps.IndexOf(step);
        var next = !string.IsNullOrEmpty(step.NextStepId) ? step.NextStepId
            : index >= 0 && index + 1 < sequence.Steps.Count ? sequence.Steps[index + 1].Id : SequenceLaneEdge.End;
        var edges = new List<SequenceLaneEdge>();

        void Add(string kind, string? id)
        {
            if (string.IsNullOrEmpty(id)) return;
            if (id != SequenceLaneEdge.End)
            {
                var target = sequence.Steps.FirstOrDefault(s => s.Id == id);
                if (target is null)
                {
                    if (kind != "alarm") return;
                    id = SequenceLaneEdge.Missing;
                }
                else if (target.Action is SequenceStepAction.Complete or SequenceStepAction.None) id = SequenceLaneEdge.End;
            }

            if (edges.Any(e => e.Kind == kind && e.TargetId == id)) return;
            edges.Add(new SequenceLaneEdge(kind, id));
        }

        if (step.Action is SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange)
        {
            Add("ok", next);
            Add("ng", step.FailureStepId);
        }
        else
        {
            Add("next", next);
            if (step.Action == SequenceStepAction.WaitVisionResult && !string.IsNullOrEmpty(step.FailureStepId) && step.FailureStepId != next) Add("failure", step.FailureStepId);
        }

        Add("alarm", step.ErrorStepId);
        return edges;
    }

    private static string KindOf(SequenceStepAction action) => action switch
    {
        SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange => "branch",
        SequenceStepAction.TriggerCamera or SequenceStepAction.WaitVisionResult => "vision",
        SequenceStepAction.Wait or SequenceStepAction.WaitSignal or SequenceStepAction.WaitAxisDone or SequenceStepAction.Delay => "wait",
        _ => "move"
    };

    private static bool IsMoveKind(SequenceStepAction action) =>
        action is SequenceStepAction.MoveAxis or SequenceStepAction.WaitAxisDone or SequenceStepAction.TriggerCamera or SequenceStepAction.WaitVisionResult;

    // 시안 r47StageModel: 분기 앞에서 index > 2이고 이동/촬영/검사 종류인 첫 위치부터 '이동·촬영', 그 앞은 '투입·준비'. 분기 있을 때의 Pre 끝 문구는 "중첩 분기" 안내라 쓰지 않는다.
    private void BuildStageBoard(SequenceLaneModel? model, Func<SequenceStepDefinition, SequenceLaneStepItem> card)
    {
        if (model is null)
        {
            PreStages = ForkStages = OkStages = NgStages = OtherStages = [];
            return;
        }

        // 시안 r47StageModel: 레인으로 다 그리지 못하면 경로로 나누지 않고 작성한 스텝 전체를 순서대로 "스텝 목록" 단계에 보인다(실행 순서가 아님, 이유는 Warnings).
        if (model.Warnings.Count > 0)
        {
            PreStages = Stages(SequenceStageRole.Warning, "Seq.Flow.FallbackList",
                _sequence!.Steps.Where(step => step.Action is not (SequenceStepAction.Complete or SequenceStepAction.None)).ToList(), 2, string.Empty, card);
            ForkStages = OkStages = NgStages = OtherStages = [];
            foreach (var stage in AllStages) stage.UserOpen = _userStageOpen.TryGetValue((stage.Role, stage.Title), out var open) ? open : null;
            ApplyAutoOpen();
            return;
        }

        var hasBranch = model.Branch is not null;
        var preEnd = hasBranch ? string.Empty : model.PreEnd;
        var split = -1;
        for (var i = 3; i < model.Pre.Count && split < 0; i++)
        {
            if (IsMoveKind(model.Pre[i].Action)) split = i;
        }

        var pre = Stages(SequenceStageRole.Pre, "Seq.Flow.Prepare", split < 0 ? model.Pre : model.Pre.Take(split).ToList(), 2, split < 0 ? preEnd : string.Empty, card);
        if (split >= 0) pre.AddRange(Stages(SequenceStageRole.Move, "Seq.Flow.MoveCapture", model.Pre.Skip(split).ToList(), 2, preEnd, card));
        PreStages = pre;
        ForkStages = model.Branch is { } branch ? Stages(SequenceStageRole.Branch, "Seq.Flow.Branch", [branch], 1, string.Empty, card) : [];
        bool analog = model.Branch?.Action == SequenceStepAction.BranchAnalogRange;
        OkStages = Stages(SequenceStageRole.Ok, analog ? "Sequence.AnalogInRange" : "Seq.Flow.Ok", model.Ok, 1, model.OkEnd, card, hasBranch);
        NgStages = Stages(SequenceStageRole.Ng, analog ? "Sequence.AnalogOutsideRange" : "Seq.Flow.Ng", model.Ng, 1, model.NgEnd, card, hasBranch);
        var other = Stages(SequenceStageRole.Tail, "SequenceGeneration.Summary.WarnJoin", model.Tail, 2, model.TailEnd, card);
        other.AddRange(Stages(SequenceStageRole.Other, "R44.LaneOther", model.Other, 2, string.Empty, card));
        OtherStages = other;
        foreach (var stage in AllStages) stage.UserOpen = _userStageOpen.TryGetValue((stage.Role, stage.Title), out var open) ? open : null;
        ApplyAutoOpen();
    }

    // 한 단계는 최대 SequenceFlowColumnBuilder.MaxNodes개이고 넘으면 "(계속)" 단계로 잇는다. rows=2는 열 우선(열 수 ceil(n/2)), rows=1은 카드마다 한 열.
    // 끝 문구는 마지막 단계에만 붙는다. 분기가 있을 때 스텝 없이 끝 문구만 있는 OK/NG는 빈 단계로 남긴다(레인 칸과 같은 규칙).
    private static List<SequenceDockStageItem> Stages(SequenceStageRole role, string titleKey, IReadOnlyList<SequenceStepDefinition> steps, int rows, string endText,
        Func<SequenceStepDefinition, SequenceLaneStepItem> card, bool keepWhenEmpty = false)
    {
        var stages = new List<SequenceDockStageItem>();
        if (steps.Count == 0)
        {
            if (keepWhenEmpty && endText.Length > 0) stages.Add(new(role, StageTitle(titleKey, false), CountText(0), [], endText));
            return stages;
        }

        for (var start = 0; start < steps.Count; start += SequenceFlowColumnBuilder.MaxNodes)
        {
            var items = steps.Skip(start).Take(SequenceFlowColumnBuilder.MaxNodes).Select(card).ToList();
            IReadOnlyList<IReadOnlyList<SequenceLaneStepItem>> columns = Enumerable.Range(0, (items.Count + rows - 1) / rows)
                .Select(column => (IReadOnlyList<SequenceLaneStepItem>)items.Skip(column * rows).Take(rows).ToList())
                .ToList();
            var last = start + SequenceFlowColumnBuilder.MaxNodes >= steps.Count;
            stages.Add(new(role, StageTitle(titleKey, start > 0), CountText(items.Count), columns, last ? endText : string.Empty));
        }

        return stages;
    }

    private static string CountText(int count) => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.Flow.StepCount"), count);

    // 제목 키 값은 "↪ 투입·준비"처럼 글리프가 앞에 붙어 있다. 글리프는 역할 표식이 따로 그리므로 뗀다.
    private static string StageTitle(string key, bool continued)
    {
        var text = OpenVisionLanguageService.T(key);
        if (text.Length > 2 && text[1] == ' ' && !char.IsLetterOrDigit(text[0])) text = text[2..];
        return continued ? text + " " + OpenVisionLanguageService.T("Seq.Flow.Continued") : text;
    }
}
