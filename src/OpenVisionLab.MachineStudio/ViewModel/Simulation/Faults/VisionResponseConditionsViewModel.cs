using OpenVisionLab.Machine.Extensibility;
using System.Globalization;
using OpenVisionLab.Machine.Simulation.Camera;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record VisionResponseModeOption(InspectionResponseMode Mode, string Name);

/// <summary>실행 시작 때의 비전 응답 조건 값 복사본. 알람 띠가 "그때 이상 조건이 켜져 있었는지"를 판정하는 데 쓴다.</summary>
public sealed record VisionConditionsSnapshot(InspectionResponseMode Mode, double DelaySeconds, bool RejectRequest, bool NeverConnected)
{
    public bool IsDefault =>
        Mode == InspectionResponseMode.FollowRecipe && DelaySeconds <= VisionResponseConditionsViewModel.DefaultDelaySeconds && !RejectRequest && !NeverConnected;
}

/// <summary>기본값 복원 때 항목 하나의 이름 · 복원 전 문구 · 복원 후 문구 · 바뀜 여부.</summary>
public sealed record VisionConditionChange(string Name, string Before, string After, bool Changed);

/// <summary>
/// 역할: 4단계 빠른 패널의 비전 응답 조건(응답 방식 · 처음부터 연결 끊김 · 응답 지연 · 요청 거부)을 보관한다.
/// 상태: 이 VM이 값을 가진다. 응답기(MachineInspectionBridgeTestResponder)·마법사와 공유하는 연결은 아직 없다.
/// 개수: ActiveCount는 기본값과 다른 조건 하나가 한 개다(R5E9). 검사 실행 방식(ConsumerAuto)은 이상 조건이 아니라 개수에서 뺀다(R5E9o).
/// </summary>
public sealed class VisionResponseConditionsViewModel : ViewModelBase, OpenVisionLab.MachineStudio.Extensibility.IStudioResponseConditions
{
    internal static readonly double DefaultDelaySeconds = InspectionResponseDelay.Default.TotalSeconds;
    private static readonly double MaxDelaySeconds = InspectionResponseDelay.Maximum.TotalSeconds;

    private InspectionResponseMode _responseMode = InspectionResponseMode.FollowRecipe;
    private bool _neverConnected;
    private bool _rejectRequest;
    private bool _consumerAuto;
    private double _delaySeconds = DefaultDelaySeconds;

    /// <summary>값이 바뀐 뒤 발생한다. FaultManagerViewModel이 개수 표시를 갱신하는 데 쓴다.</summary>
    public event EventHandler? Changed;

    public IReadOnlyList<VisionResponseModeOption> ResponseModes =>
    [
        new(InspectionResponseMode.FollowRecipe, OpenVisionLanguageService.T("Verify.VisionRecipe")),
        new(InspectionResponseMode.AlwaysOk, OpenVisionLanguageService.T("Verify.VisionModeAlwaysOk")),
        new(InspectionResponseMode.AlwaysNg, OpenVisionLanguageService.T("Verify.VisionModeAlwaysNg")),
        new(InspectionResponseMode.ProcessingError, OpenVisionLanguageService.T("Verify.VisionModeProcessingError")),
        new(InspectionResponseMode.NoResponse, OpenVisionLanguageService.T("Verify.VisionModeNoResponse")),
        new(InspectionResponseMode.DisconnectDuringInspection, OpenVisionLanguageService.T("Verify.VisionModeDisconnectDuring")),
        new(InspectionResponseMode.FormatError, OpenVisionLanguageService.T("Verify.VisionModeFormatError")),
        new(InspectionResponseMode.OtherRequest, OpenVisionLanguageService.T("Verify.VisionModeOtherRequest")),
        new(InspectionResponseMode.Duplicate, OpenVisionLanguageService.T("Verify.VisionModeDuplicate")),
    ];

    public InspectionResponseMode ResponseMode
    {
        get => _responseMode;
        set { if (SetProperty(ref _responseMode, value)) RaiseChanged(); }
    }

    /// <summary>처음부터 연결 안 됨(요청을 못 보냄). env.test.ext.2d.disconnected와 같은 뜻이다.</summary>
    public bool NeverConnected
    {
        get => _neverConnected;
        set { if (SetProperty(ref _neverConnected, value)) RaiseChanged(); }
    }

    /// <summary>요청 거부(ACK 거부). 실험 작업 공간의 "비전 통신 이상" 탭에서 켠다.</summary>
    public bool RejectRequest
    {
        get => _rejectRequest;
        set { if (SetProperty(ref _rejectRequest, value)) RaiseChanged(); }
    }

    /// <summary>
    /// 검사 실행 방식: 목 외부 프로그램(env.test.ext 2d · 3d consumer)이 자동으로 응답하면 true, 요청마다 수동 실행이면 false(기본).
    /// 메모리에만 두며 응답기와 연결은 아직 없다. 이상 조건이 아니라서 ActiveCount에 넣지 않는다.
    /// </summary>
    public bool ConsumerAuto
    {
        get => _consumerAuto;
        set { if (SetProperty(ref _consumerAuto, value)) { OnPropertyChanged(nameof(ConsumerIndex)); RaiseChanged(); } }
    }

    /// <summary>검사 실행 방식 선택 상자의 위치(0 = 요청마다 수동 실행, 1 = 자동 검사 모드).</summary>
    public int ConsumerIndex
    {
        get => _consumerAuto ? 1 : 0;
        set => ConsumerAuto = value == 1;
    }

    /// <summary>[기본값으로 되돌리기]가 실행될 값이 있는지. 이상 조건이 없어도 자동 응답이면 수동으로 되돌릴 수 있다.</summary>
    public bool CanReset => ActiveCount > 0 || _consumerAuto || _hasRunInRecipe;

    private bool _hasRunInRecipe;

    // shortcut: 시안은 실행 시 검사 실행 방식을 자동으로 바꿈, 내부 개발 단계에서 응답기 정책과 함께 결정
    /// <summary>이 레시피로 한 번이라도 실행했는지. 시안은 실행하면 이 단추가 켜지므로 표시 상태만 둔다(응답기는 건드리지 않는다). 새 레시피를 열거나 레시피가 바뀌면 지운다.</summary>
    public void SetRunInRecipe(bool value)
    {
        if (_hasRunInRecipe == value) return;
        _hasRunInRecipe = value;
        RaiseChanged();
    }

    public double DelaySeconds => _delaySeconds;

    /// <summary>응답 지연(초) 입력. 0~30 범위로 보정하고, 숫자가 아니면 이전 값을 유지한다.</summary>
    public string DelayText
    {
        get => _delaySeconds.ToString("0.#", CultureInfo.InvariantCulture);
        set
        {
            if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed))
            {
                var clamped = Math.Round(Math.Clamp(parsed, 0, MaxDelaySeconds), 1);
                if (clamped != _delaySeconds)
                {
                    _delaySeconds = clamped;
                    OnPropertyChanged(nameof(DelaySeconds));
                    RaiseChanged();
                }
            }

            // 입력창이 보정 · 거부된 값으로 돌아오도록 항상 알린다.
            OnPropertyChanged(nameof(DelayText));
        }
    }

    public int ActiveCount =>
        (ResponseMode != InspectionResponseMode.FollowRecipe ? 1 : 0)
        + (NeverConnected ? 1 : 0)
        + (RejectRequest ? 1 : 0)
        + (_delaySeconds > DefaultDelaySeconds ? 1 : 0);

    public void RefreshLocalization() => OnPropertyChanged(nameof(ResponseModes));

    /// <summary>지금 값의 복사본. 자동 실행 시작 직전에 저장해 알람 뒤에 시작 때 조건이 켜져 있었는지 비교하는 데 쓴다.</summary>
    public VisionConditionsSnapshot Snapshot() => new(_responseMode, _delaySeconds, _rejectRequest, _neverConnected);

    /// <summary>
    /// 내장 카메라에 보낼 조건으로 바꾼다. FormatError · OtherRequest · Duplicate · DisconnectDuringInspection은 외부 응답기 전용이라 내장 카메라에는 FollowRecipe로 두고,
    /// NeverConnected도 내장 카메라에는 적용하지 않으므로 넣지 않는다. 지연은 기본값과 같을 때만 null(레시피 값 유지)이다.
    /// </summary>
    public VirtualCameraResponseConditions ToCameraConditions()
    {
        var mode = _responseMode switch
        {
            InspectionResponseMode.AlwaysOk => VirtualCameraResponseMode.AlwaysOk,
            InspectionResponseMode.AlwaysNg => VirtualCameraResponseMode.AlwaysNg,
            InspectionResponseMode.ProcessingError => VirtualCameraResponseMode.ProcessingError,
            InspectionResponseMode.NoResponse => VirtualCameraResponseMode.NoResponse,
            _ => VirtualCameraResponseMode.FollowRecipe,
        };
        return new VirtualCameraResponseConditions(mode, _delaySeconds == DefaultDelaySeconds ? null : _delaySeconds, _rejectRequest);
    }

    /// <summary>
    /// 5개 값(응답 방식 · 지연 · 처음부터 연결 끊김 · 요청 거부 · 검사 실행 방식)을 기본값으로 돌린다.
    /// 개별 setter를 거치지 않으므로 바뀐 값이 있으면 마지막에 PropertyChanged와 Changed를 한 번만 낸다.
    /// </summary>
    public IReadOnlyList<VisionConditionChange> ResetToDefaults()
    {
        string ModeName(InspectionResponseMode mode) => ResponseModes.First(option => option.Mode == mode).Name;
        string Delay(double seconds) => string.Format(CultureInfo.CurrentCulture, "{0:0.#} s", seconds);
        string ConsumerName(bool auto) => OpenVisionLanguageService.Tr(auto ? "자동 응답" : "요청마다 수동 실행");
        string OnOff(bool value) => OpenVisionLanguageService.T(value ? "Verify.VisionStateOn" : "Verify.VisionStateOff");

        var changes = new List<VisionConditionChange>
        {
            new(OpenVisionLanguageService.T("Verify.VisionResetNameMode"),
                ModeName(_responseMode), ModeName(InspectionResponseMode.FollowRecipe),
                _responseMode != InspectionResponseMode.FollowRecipe),
            new(OpenVisionLanguageService.T("Verify.VisionResetNameDelay"),
                Delay(_delaySeconds), Delay(DefaultDelaySeconds), _delaySeconds != DefaultDelaySeconds),
            new(OpenVisionLanguageService.T("Verify.VisionResetNameReject"),
                OnOff(_rejectRequest), OnOff(false), _rejectRequest),
            new(OpenVisionLanguageService.T("Verify.VisionResetNameDisconnect"),
                OnOff(_neverConnected), OnOff(false), _neverConnected),
            new(OpenVisionLanguageService.Tr("검사 실행 방식"),
                ConsumerName(_consumerAuto), ConsumerName(false), _consumerAuto),
        };

        SetRunInRecipe(false);
        if (changes.Any(change => change.Changed))
        {
            _responseMode = InspectionResponseMode.FollowRecipe;
            _delaySeconds = DefaultDelaySeconds;
            _neverConnected = false;
            _rejectRequest = false;
            _consumerAuto = false;
            OnPropertyChanged(nameof(ConsumerAuto));
            OnPropertyChanged(nameof(ResponseMode));
            OnPropertyChanged(nameof(DelaySeconds));
            OnPropertyChanged(nameof(DelayText));
            OnPropertyChanged(nameof(NeverConnected));
            OnPropertyChanged(nameof(RejectRequest));
            RaiseChanged();
        }

        return changes;
    }

    private void RaiseChanged()
    {
        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(CanReset));
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
