using System.Windows.Input;
using OpenVisionLab.Machine.Simulation.Faults;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: 이상 조건 띠의 한 행(대상 하나). StuckDigitalInput은 정상/상시 ON/상시 OFF 세그먼트, 그 밖의 종류는 체크 하나로 표시한다.
/// 상태: Mode는 엔진 스냅숏의 활성 고장에서만 갱신된다(VM이 ApplySnapshot에서 넣음). 조작은 apply 대리자로 VM에 넘긴다.
/// </summary>
public sealed class FaultQuickToggleItem : ViewModelBase
{
    private readonly Func<FaultQuickToggleItem, FaultQuickMode, Task> _apply;
    private readonly AsyncRelayCommand _applyAnalogCommand;
    private string _label;
    private FaultQuickMode _mode;
    private ICommand? _setModeCommand;
    private string _analogText = string.Empty;
    private string _committedAnalogText = string.Empty;

    public FaultQuickToggleItem(
        SimulationFaultTarget target,
        string label,
        Func<FaultQuickToggleItem, FaultQuickMode, Task> apply,
        Func<bool> canOperate,
        bool isDetectionLoss = false,
        Func<FaultQuickToggleItem, string, Task>? applyAnalog = null)
    {
        Target = target ?? throw new ArgumentNullException(nameof(target));
        _label = label;
        _apply = apply ?? throw new ArgumentNullException(nameof(apply));
        CanOperate = canOperate ?? throw new ArgumentNullException(nameof(canOperate));
        IsDetectionLoss = isDetectionLoss;
        _applyAnalogCommand = new AsyncRelayCommand(_ => applyAnalog is null ? Task.CompletedTask : applyAnalog(this, AnalogText),
            _ => IsAnalog && CanOperate() && AnalogText != _committedAnalogText);
    }

    public SimulationFaultTarget Target { get; }
    public SimulationFaultKind Kind => Target.Kind;
    public bool IsDetectionLoss { get; }
    public bool IsSegment => Kind == SimulationFaultKind.StuckDigitalInput && !IsDetectionLoss;
    public bool IsAnalog => Kind == SimulationFaultKind.AnalogInputValue;
    public ICommand ApplyAnalogCommand => _applyAnalogCommand;
    public string AnalogText
    {
        get => _analogText;
        set
        {
            if (SetProperty(ref _analogText, value)) _applyAnalogCommand.RaiseCanExecuteChanged();
        }
    }
    internal Func<bool> CanOperate { get; }

    public string Label
    {
        get => _label;
        internal set => SetProperty(ref _label, value);
    }

    public FaultQuickMode Mode
    {
        get => _mode;
        internal set
        {
            if (SetProperty(ref _mode, value))
            {
                RaiseModeChanged();
            }
        }
    }

    public bool IsNormal => _mode == FaultQuickMode.Normal;
    public bool IsAlwaysOn => _mode == FaultQuickMode.AlwaysOn;
    public bool IsAlwaysOff => _mode == FaultQuickMode.AlwaysOff;

    /// <summary>체크 표시용. 조작이 거부돼도 화면이 엔진 상태로 돌아오도록 VM이 RaiseModeChanged를 부른다.</summary>
    public bool IsChecked
    {
        get => _mode != FaultQuickMode.Normal;
        set => SetModeCommand.Execute(value ? nameof(FaultQuickMode.AlwaysOn) : nameof(FaultQuickMode.Normal));
    }

    public ICommand SetModeCommand => _setModeCommand ??= new AsyncRelayCommand(
        parameter => _apply(this, Enum.Parse<FaultQuickMode>((string)parameter!)),
        _ => CanOperate());

    internal void RaiseModeChanged()
    {
        OnPropertyChanged(nameof(IsNormal));
        OnPropertyChanged(nameof(IsAlwaysOn));
        OnPropertyChanged(nameof(IsAlwaysOff));
        OnPropertyChanged(nameof(IsChecked));
        OnPropertyChanged(nameof(IsActiveCondition));
        OnPropertyChanged(nameof(IsShown));
    }

    private bool _isPinned;

    /// <summary>시안 v26 R13: [조건 추가 ▾]로 넣은 행. 아직 정상이어도 띠에 보인다. [모두 해제]하면 풀린다.</summary>
    public bool IsPinned
    {
        get => _isPinned;
        internal set
        {
            if (SetProperty(ref _isPinned, value)) OnPropertyChanged(nameof(IsShown));
        }
    }

    /// <summary>이 행이 지금 이상 조건으로 켜져 있는지(정상이 아닌 고착 · 체크, 값을 넣은 아날로그).</summary>
    public bool IsActiveCondition => !IsNormal || (IsAnalog && _committedAnalogText.Length > 0);

    /// <summary>시안 v26 R13: 띠에는 켠 조건과 방금 넣은 조건만 보인다. 나머지는 [조건 추가 ▾] 목록에 있다.</summary>
    public bool IsShown => IsPinned || IsActiveCondition;

    internal void SynchronizeAnalogText(string value, bool discardDraft = false)
    {
        if (!discardDraft && _committedAnalogText == value) return;
        _committedAnalogText = value;
        AnalogText = value;
        _applyAnalogCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(IsActiveCondition));
        OnPropertyChanged(nameof(IsShown));
    }
}

/// <summary>시안 v26 R13 [조건 추가 ▾] 메뉴 항목. Item이 null이면 비전 응답 줄(응답 · 연결 끊김 · 지연)이다.</summary>
public sealed record FaultConditionAddOption(string Label, FaultQuickToggleItem? Item);
